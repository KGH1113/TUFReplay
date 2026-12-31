use super::{device::find, wav::Recording};
use capture_core::{clock, recovery, session::Worker};
use capture_platform::permission;
use capture_protocol::{Result, V, field, json};
use cpal::{
    Device, SampleFormat, Stream, StreamConfig,
    traits::{DeviceTrait, StreamTrait},
};
use std::{
    sync::{
        Arc,
        atomic::{AtomicBool, Ordering},
        mpsc::*,
    },
    time::{Duration, Instant},
};

pub(super) struct Packet {
    pub time: u64,
    pub rate: u32,
    pub samples: Vec<f32>,
}
struct Input {
    _stream: Stream,
    rx: Receiver<Packet>,
    pool: SyncSender<Packet>,
    failed: Arc<AtomicBool>,
    last: Instant,
    received: bool,
}
fn start<T: cpal::SizedSample + Copy>(device: &Device, cfg: StreamConfig) -> Result<Input>
where
    f32: cpal::FromSample<T>,
{
    let (tx, rx) = sync_channel(64);
    let (pool, free) = sync_channel::<Packet>(64);
    for _ in 0..64 {
        pool.send(Packet {
            time: 0,
            rate: cfg.sample_rate,
            samples: Vec::with_capacity(4096),
        })?;
    }
    let failed = Arc::new(AtomicBool::new(false));
    let error = failed.clone();
    let channels = cfg.channels as usize;
    let stream = device.build_input_stream(
        cfg,
        move |data: &[T], info| {
            let stamp = info.timestamp();
            let now = clock::now();
            // CPAL's WASAPI packet timestamp is already a QPC reading. A delayed
            // callback must not shift the recorded track by its scheduling delay.
            let packet_time = stamp.capture.as_nanos() as u64;
            let timestamp = if cfg!(windows) && packet_time.abs_diff(now) < 2_000_000_000 {
                packet_time
            } else {
                now.saturating_sub(stamp.callback.duration_since(stamp.capture).as_nanos() as u64)
            };
            for (i, part) in data.chunks(4096 * channels).enumerate() {
                let Ok(mut p) = free.try_recv() else { return };
                p.time = timestamp + i as u64 * 4096 * 1000000000 / p.rate as u64;
                p.samples.clear();
                for frame in part.chunks_exact(channels) {
                    p.samples.push(
                        frame
                            .iter()
                            .map(|v| <f32 as cpal::FromSample<T>>::from_sample_(*v))
                            .sum::<f32>()
                            / channels as f32,
                    );
                }
                if tx.try_send(p).is_err() {
                    return;
                }
            }
        },
        move |e| {
            // A Windows DATA_DISCONTINUITY (Xrun) is followed by valid samples
            // in the same callback. Reopening here can cause a restart loop.
            if !matches!(
                e.kind(),
                cpal::ErrorKind::Xrun | cpal::ErrorKind::DeviceChanged
            ) {
                error.store(true, Ordering::Release);
            }
        },
        None,
    )?;
    stream.play()?;
    Ok(Input {
        _stream: stream,
        rx,
        pool,
        failed,
        last: Instant::now(),
        received: false,
    })
}
fn open_input(device: &Device) -> Result<Input> {
    let cfg = device.default_input_config()?;
    match cfg.sample_format() {
        SampleFormat::F32 => start::<f32>(device, cfg.into()),
        SampleFormat::I24 => start::<cpal::I24>(device, cfg.into()),
        SampleFormat::I16 => start::<i16>(device, cfg.into()),
        SampleFormat::I32 => start::<i32>(device, cfg.into()),
        SampleFormat::U16 => start::<u16>(device, cfg.into()),
        _ => Err("Unsupported microphone sample format".into()),
    }
}
pub struct Audio(Worker);
impl Audio {
    pub fn send(&self, v: V) -> Result<V> {
        self.0.send(v)
    }
    pub fn open(v: &V) -> Result<Self> {
        if permission::status(false, true)? != "authorized" {
            return Err("Microphone permission denied".into());
        }
        let device = find(v["deviceId"].as_str().unwrap_or(""))?;
        let id = device.id()?.to_string();
        let mut input = Some(open_input(&device)?);
        Ok(Self(Worker::start(move |commands| {
            let mut run: Option<Recording> = None;
            let mut retry = Instant::now();
            let mut dropped = false;
            let mut restarts = 0u32;
            let mut error = None;
            loop {
                if let Some(source) = input.as_mut() {
                    for _ in 0..64 {
                        let Ok(p) = source.rx.try_recv() else { break };
                        source.received = true;
                        source.last = Instant::now();
                        if let Some(rec) = run.as_mut()
                            && let Err(e) = rec.append(&p)
                        {
                            error = Some(e);
                            run.take();
                        }
                        let _ = source.pool.try_send(p);
                    }
                    if source.failed.load(Ordering::Acquire)
                        || source.last.elapsed()
                            > if source.received {
                                recovery::INPUT_IDLE
                            } else {
                                recovery::INPUT_STARTUP
                            }
                    {
                        input.take();
                        restarts += 1;
                        dropped = true;
                        retry = Instant::now() + recovery::REOPEN_DELAY;
                    }
                } else if Instant::now() >= retry {
                    input = find(&id).and_then(|d| open_input(&d)).ok();
                    retry = Instant::now() + recovery::RETRY;
                }
                let (cmd, response) = match commands.recv_timeout(Duration::from_millis(4)) {
                    Ok(c) => c,
                    Err(RecvTimeoutError::Timeout) => continue,
                    Err(_) => break,
                };
                let result = (|| match field(&cmd, "command")? {
                    "begin" => {
                        if run.is_some() {
                            return Err("microphone already recording".into());
                        }
                        error = None;
                        dropped = false;
                        run = Some(Recording::new(field(&cmd, "path")?)?);
                        Ok(json!({}))
                    }
                    "end" => {
                        if let Some(e) = error.take() {
                            return Err(e);
                        }
                        let mut result = run
                            .take()
                            .ok_or("no active microphone recording")?
                            .finish(&id)?;
                        result["restarts"] = json!(restarts);
                        Ok(result)
                    }
                    _ => {
                        let was_dropped = std::mem::take(&mut dropped);
                        Ok(
                            json!({"connected":!was_dropped&&input.as_ref().is_some_and(|v|v.received)&&error.is_none()}),
                        )
                    }
                })();
                let _ = response.send(result);
            }
            if let Some(rec) = run {
                let _ = rec.finish(&id);
            }
        })))
    }
}
