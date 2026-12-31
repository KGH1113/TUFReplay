use super::{
    device,
    encoder::{Encoder, Standby},
    preview::Preview,
};
use camera::{
    ColorMatrix, ColorRange, ConversionRequest, RgbConverter, SubscriptionOptions,
    blocking::CameraSystem,
};
use capture_core::{clock, session::Worker};
use capture_platform::permission;
use capture_protocol::{Result, V, field, json};
#[cfg(test)]
use std::process::Command;
use std::{
    sync::{
        atomic::{AtomicU64, Ordering},
        mpsc::TryRecvError,
    },
    time::Duration,
};
pub struct Video(Worker, std::sync::Arc<AtomicU64>);
impl Video {
    pub fn send(&self, v: V) -> Result<V> {
        if v["command"] == "cameraEnd" {
            self.1.store(clock::now(), Ordering::Release);
        }
        self.0.send(v)
    }
    pub fn open(v: &V) -> Result<Self> {
        if permission::status(true, true)? != "authorized" {
            return Err("Camera permission denied".into());
        }
        Self::start(v, CameraSystem::new())
    }
    fn start(v: &V, system: CameraSystem) -> Result<Self> {
        let (mut device, p, request) = device::prepare(system, v)?;
        let mut preview = Preview::new(field(v, "previewPath")?)?;
        let session = device.start(request)?;
        let mut frames = session.subscribe(SubscriptionOptions::latest())?;
        let conversion = ConversionRequest::new(p.width, p.height)?;
        let mut rgb = vec![0; conversion.output_len()?];
        // End requests can arrive while the worker waits for a camera frame.
        // Stop admitting new timestamps immediately, independently of encoder latency.
        let cutoff = std::sync::Arc::new(AtomicU64::new(u64::MAX));
        let end = cutoff.clone();
        Ok(Self(
            Worker::start(move |commands| {
                let _device = device;
                let mut converter = RgbConverter::new();
                let mut encoder: Option<Encoder> = None;
                let mut prepared: Option<Standby> = None;
                let mut pending: Option<Standby> = None;
                let mut failure = None;
                let mut first_preview = true;
                loop {
                    match commands.try_recv() {
                        Ok((msg, reply)) => {
                            let result: Result<V> = (|| {
                                match field(&msg, "command")? {
                                    "cameraPrepare" => {
                                        prepared.take();
                                        let path = field(&msg, "path")?.to_owned();
                                        prepared = Some(Standby {
                                            encoder: Some(Encoder::start(&p, &msg)?),
                                            path,
                                            destination: None,
                                        });
                                    }
                                    "cameraRelease" => {
                                        prepared.take();
                                    }
                                    "cameraBegin" => {
                                        if encoder.is_some() {
                                            return Err("Camera already recording".into());
                                        }
                                        failure = None;
                                        end.store(u64::MAX, Ordering::Release);
                                        encoder = Some(if let Some(mut ready) = prepared.take() {
                                            ready.destination =
                                                Some(field(&msg, "path")?.to_owned());
                                            let mut enc = ready.encoder.take().unwrap();
                                            enc.start =
                                                msg["startHostTimeNs"].as_u64().unwrap_or(0);
                                            pending = Some(ready);
                                            enc
                                        } else {
                                            Encoder::start(&p, &msg)?
                                        });
                                    }
                                    _ => {
                                        let dest = pending.take();
                                        let result = encoder
                                            .take()
                                            .ok_or("No camera recording")?
                                            .finish(&p)?;
                                        if let Some(error) = failure.take() {
                                            return Err(error);
                                        }
                                        if let Some(file) = dest {
                                            file.commit()?
                                        }
                                        return Ok(result);
                                    }
                                }
                                Ok(json!({}))
                            })();
                            let _ = reply.send(result);
                            continue;
                        }
                        Err(TryRecvError::Disconnected) => break,
                        Err(TryRecvError::Empty) => {}
                    }
                    let Ok(frame) = frames.next_timeout(Duration::from_millis(20)) else {
                        std::thread::sleep(Duration::from_millis(1));
                        continue;
                    };
                    let time = clock::now().saturating_sub(frame.age().as_nanos() as u64);
                    // Unity waits for a complete frame before enabling recording,
                    // even when the preview is hidden during camera startup.
                    let publish_preview = first_preview || preview.requested();
                    if !publish_preview && encoder.is_none() {
                        continue;
                    }
                    let mut color = frame.layout().color;
                    if color.range == ColorRange::Unknown {
                        color.range = ColorRange::Limited
                    }
                    if color.matrix == ColorMatrix::Unknown {
                        color.matrix = if frame.layout().height >= 720 {
                            ColorMatrix::Bt709
                        } else {
                            ColorMatrix::Bt601
                        }
                    }
                    if frame.layout().format == camera::PixelFormat::Mjpeg {
                        let mut decoder = jpeg_decoder::Decoder::new(frame.bytes());
                        decoder.set_max_decoding_buffer_size(4096 * 4096 * 3);
                        match decoder.decode() {
                            Ok(bytes)
                                if bytes.len() == rgb.len() && frame.layout().width == p.width =>
                            {
                                rgb = bytes
                            }
                            _ => {
                                failure = Some("Unsupported MJPEG dimensions".into());
                                continue;
                            }
                        }
                    } else if let Err(e) =
                        converter.convert_into(&frame, conversion.with_color(color), &mut rgb)
                    {
                        failure = Some(e.into());
                        continue;
                    }
                    if publish_preview {
                        preview.publish(&rgb, p.width as usize, p.height as usize);
                        first_preview = false;
                    }
                    if let Some(enc) = encoder.as_mut()
                        && time < end.load(Ordering::Acquire)
                        && failure.is_none()
                        && let Err(e) = enc.push(time, &rgb, p.fps)
                    {
                        failure = Some(e)
                    }
                }
                drop(encoder);
                let _ = session.close();
            }),
            cutoff,
        ))
    }
}
#[test]
fn hidden_preview_reports_ready_before_recording() -> Result<()> {
    use std::io::Read;
    let path = std::env::temp_dir().join(format!("tuf-hidden-camera-{}", std::process::id()));
    std::fs::File::create(&path)?.set_len(64 + 960 * 720 * 4)?;
    let cam = Video::start(
        &json!({"previewPath":path,"ffmpeg":"ffmpeg","width":320,"height":240}),
        CameraSystem::synthetic(),
    )?;
    let sequence = || -> std::io::Result<u64> {
        let mut bytes = [0; 8];
        std::fs::File::open(&path)?.read_exact(&mut bytes)?;
        Ok(u64::from_le_bytes(bytes))
    };
    let start = std::time::Instant::now();
    while sequence()? != 2 && start.elapsed() < Duration::from_secs(2) {
        std::thread::sleep(Duration::from_millis(10));
    }
    std::thread::sleep(Duration::from_millis(120));
    drop(cam);
    let published = sequence()?;
    std::fs::remove_file(path)?;
    assert_eq!(
        published, 2,
        "a hidden preview must publish exactly one frame"
    );
    Ok(())
}

#[test]
fn camera_clock_and_preview() -> Result<()> {
    let dir = std::env::temp_dir().join(format!("tuf-camera-{}", std::process::id()));
    std::fs::create_dir_all(&dir)?;
    let preview = dir.join("frame");
    let path = dir.join("out.mp4");
    let mut view = vec![0u8; 64 + 960 * 720 * 4];
    view[16] = 1;
    std::fs::write(&preview, view)?;
    let cam = Video::start(
        &json!({"previewPath":preview,"ffmpeg":"ffmpeg","width":320,"height":240}),
        CameraSystem::synthetic(),
    )?;
    let standby = dir.join("ready.mp4.partial");
    cam.send(json!({"command":"cameraPrepare","path":standby}))?;
    std::thread::sleep(Duration::from_millis(200));
    let begin = clock::now();
    cam.send(json!({"command":"cameraBegin","path":path,"startHostTimeNs":begin}))?;
    std::thread::sleep(Duration::from_millis(1100));
    let end = clock::now();
    let res = cam.send(json!({"command":"cameraEnd"}))?;
    drop(cam);
    assert!(!standby.exists());
    let first = res["firstFrameHostTimeNs"].as_u64().unwrap();
    let last = first + res["durationUs"].as_u64().unwrap() * 1000;
    assert!(first >= begin);
    let output = Command::new("ffmpeg")
        .args(["-v", "error", "-i"])
        .arg(&path)
        .args(["-f", "rawvideo", "-pix_fmt", "gray", "pipe:1"])
        .output()?;
    assert!(output.status.success());
    let frames = output.stdout.len() / (320 * 240);
    assert_eq!(
        frames as u64 * 1_000_000 / 30,
        res["durationUs"].as_u64().unwrap()
    );
    eprintln!(
        "camera: {frames} decoded, first={} us, end difference={} us",
        (first - begin) / 1000,
        end.abs_diff(last) / 1000
    );
    assert!(end.abs_diff(last) < 50_000_000);
    assert!(res["durationUs"].as_u64().unwrap() > 500000);
    assert!(std::fs::metadata(&path)?.len() > 256);
    assert!(std::fs::read(&preview)?[..8].iter().any(|n| *n != 0));
    std::fs::remove_dir_all(dir)?;
    Ok(())
}
