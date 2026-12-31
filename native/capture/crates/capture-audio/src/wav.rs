use super::resampler::Resampler;
use super::stream::Packet;
use capture_core::recording::Timeline;
use capture_protocol::{Result, V, json};
use std::{fs::File, io::BufWriter};
pub(super) const RATE: u32 = 48000;
pub(super) struct Recording {
    wav: hound::WavWriter<BufWriter<File>>,
    timeline: Timeline,
    count: u64,
    resampler: Resampler,
}
impl Recording {
    pub fn new(path: &str) -> Result<Self> {
        let wav = hound::WavWriter::create(
            path,
            hound::WavSpec {
                channels: 1,
                sample_rate: RATE,
                bits_per_sample: 16,
                sample_format: hound::SampleFormat::Int,
            },
        )?;
        Ok(Self {
            wav,
            timeline: Timeline::default(),
            count: 0,
            resampler: Resampler::default(),
        })
    }
    pub fn append(&mut self, p: &Packet) -> Result<()> {
        if p.samples.is_empty() {
            return Ok(());
        }
        let target = self.timeline.slot(p.time, RATE);
        // Keep the original anchor through reconnects. Correct discontinuities, not callback jitter.
        let reset = self.resampler.rate != p.rate || target.abs_diff(self.count) > RATE as u64 / 50;
        let mut samples = &p.samples[..];
        if reset {
            if target > self.count + RATE as u64 * 3600 {
                return Err("Implausible capture clock jump".into());
            }
            while self.count < target {
                self.wav.write_sample(0i16)?;
                self.count += 1
            }
            let skip = (self.count - target) * p.rate as u64 / RATE as u64;
            if skip >= samples.len() as u64 {
                return Ok(());
            }
            samples = &samples[skip as usize..];
            self.resampler.reset(p.rate, samples[0]);
        }
        self.resampler.convert(samples, |s| {
            self.wav.write_sample(s)?;
            self.count += 1;
            Ok(())
        })?;
        Ok(())
    }
    pub fn finish(self, id: &str) -> Result<V> {
        self.wav.finalize()?;
        Ok(
            json!({"deviceId":id,"firstSampleHostTimeNs":self.timeline.first,"sampleRate":RATE,"channels":1,"frameCount":self.count}),
        )
    }
}

#[cfg(test)]
use std::time::Instant;
#[test]
fn disconnected_prefix_and_gap() -> Result<()> {
    let path = std::env::temp_dir().join(format!("tuf-{}-gap.wav", std::process::id()));
    let mut wav = Recording::new(path.to_str().unwrap())?;
    wav.append(&Packet {
        time: 1000000000,
        rate: 48000,
        samples: vec![0.5; 480],
    })?;
    wav.append(&Packet {
        time: 2010000000,
        rate: 44100,
        samples: vec![-0.5; 441],
    })?;
    let info = wav.finish("device")?;
    let pcm = hound::WavReader::open(&path)?
        .into_samples::<i16>()
        .collect::<std::result::Result<Vec<_>, _>>()?;
    std::fs::remove_file(path)?;
    assert_eq!(info["firstSampleHostTimeNs"], 1000000000);
    assert_eq!(pcm.len(), 48960);
    assert!(pcm[479] > 0 && pcm[480..48480].iter().all(|&s| s == 0) && pcm[48480] < 0);
    Ok(())
}

#[test]
fn timestamped_audio_benchmark() -> Result<()> {
    let path = std::env::temp_dir().join(format!("tuf-{}-bench.wav", std::process::id()));
    let mut wav = Recording::new(path.to_str().unwrap())?;
    let mut packet = Packet {
        time: 1_000_000_000,
        rate: 44100,
        samples: vec![0.25; 882],
    };
    let start = Instant::now();
    // Sixty seconds, including a one-second disconnect.
    for n in 0..3000u64 {
        if (1000..1050).contains(&n) {
            continue;
        }
        packet.time = 1_000_000_000 + n * 20_000_000;
        wav.append(&packet)?;
    }
    let info = wav.finish("fixture")?;
    let elapsed = start.elapsed();
    let frames = info["frameCount"].as_u64().unwrap();
    let mut file = hound::WavReader::open(&path)?;
    assert_eq!(file.duration() as u64, frames);
    for (i, sound) in [
        (959999, true),
        (960001, false),
        (1007999, false),
        (1008001, true),
    ] {
        file.seek(i)?;
        assert_eq!(file.samples::<i16>().next().unwrap()? != 0, sound);
    }
    drop(file);
    std::fs::remove_file(path)?;
    eprintln!(
        "60s audio resample + WAV: {elapsed:?}, frames={frames}, drift={} samples",
        frames.abs_diff(2_880_000)
    );
    assert_eq!(frames, 2_880_000);
    Ok(())
}
