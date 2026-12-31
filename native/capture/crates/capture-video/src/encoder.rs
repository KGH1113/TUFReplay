use super::device::Profile;
use capture_core::recording::Timeline;
use capture_protocol::{Result, V, field, json};
use std::{
    io::Write,
    process::{Child, Command, Stdio},
};
pub(super) struct Encoder {
    child: Child,
    timeline: Timeline,
    frames: u64,
    previous: Vec<u8>,
    pub start: u64,
    limited: bool,
}
impl Encoder {
    pub fn start(p: &Profile, msg: &V) -> Result<Self> {
        let mut c = Command::new(&p.ffmpeg);
        #[cfg(windows)]
        {
            use std::os::windows::process::CommandExt;
            c.creation_flags(0x08000000);
        }
        c.args([
            "-hide_banner",
            "-loglevel",
            "error",
            "-nostdin",
            "-f",
            "rawvideo",
            "-pix_fmt",
            "rgb24",
            "-video_size",
            &format!("{}x{}", p.width, p.height),
            "-framerate",
            &p.fps.to_string(),
            "-i",
            "pipe:0",
            "-an",
            "-pix_fmt",
            "yuv420p",
        ]);
        if cfg!(target_os = "macos") {
            c.args(["-c:v", "h264_videotoolbox", "-allow_sw", "1"]);
        } else {
            c.args(["-c:v", "libx264", "-preset", "ultrafast", "-threads", "2"]);
        }
        c.args(["-b:v", &p.bitrate.to_string()]);
        if let Some(limit) = msg["maxBytes"].as_u64().filter(|v| *v > 0) {
            c.args(["-fs", &limit.to_string()]);
        }
        let child = c
            .args(["-f", "mp4", "-y", field(msg, "path")?])
            .stdin(Stdio::piped())
            .stdout(Stdio::null())
            .spawn()?;
        Ok(Self {
            child,
            timeline: Timeline::default(),
            frames: 0,
            previous: vec![],
            start: msg["startHostTimeNs"].as_u64().unwrap_or(0),
            limited: false,
        })
    }
    pub fn push(&mut self, time: u64, rgb: &[u8], fps: u32) -> Result<()> {
        if self.limited || time < self.start {
            return Ok(());
        }
        let slot = self.timeline.slot(time, fps);
        if slot < self.frames {
            return Ok(());
        }
        if slot - self.frames > fps as u64 * 10 {
            // Do not block the command worker replaying an unbounded gap.
            self.limited = true;
            return Ok(());
        }
        let pipe = self.child.stdin.as_mut().ok_or("Encoder closed")?;
        // Fill missed slots with the previous image so dropped frames cannot speed up playback.
        while self.frames <= slot {
            let pixels = if self.frames == slot {
                rgb
            } else {
                &self.previous
            };
            if let Err(e) = pipe.write_all(pixels) {
                if e.kind() == std::io::ErrorKind::BrokenPipe {
                    self.limited = true;
                    return Ok(());
                }
                return Err(e.into());
            }
            self.frames += 1;
        }
        self.previous.resize(rgb.len(), 0);
        self.previous.copy_from_slice(rgb);
        Ok(())
    }
    pub fn finish(mut self, p: &Profile) -> Result<V> {
        self.child.stdin.take();
        if !self.child.wait()?.success() {
            return Err("FFmpeg failed to finalize camera recording".into());
        }
        Ok(
            json!({"firstFrameHostTimeNs":self.timeline.first,"durationUs":self.frames*1000000/p.fps as u64,"width":p.width,"height":p.height,"deviceId":p.id,"sizeLimited":self.limited}),
        )
    }
}
impl Drop for Encoder {
    fn drop(&mut self) {
        self.child.stdin.take();
        let _ = self.child.wait();
    }
}
// A waiting encoder receives no idle frames. Close it before moving its output
// on Windows, where an open MP4 cannot be renamed.
pub(super) struct Standby {
    pub encoder: Option<Encoder>,
    pub path: String,
    pub destination: Option<String>,
}
impl Standby {
    pub fn commit(mut self) -> Result<()> {
        std::fs::rename(&self.path, self.destination.as_ref().unwrap())?;
        self.path.clear();
        Ok(())
    }
}
impl Drop for Standby {
    fn drop(&mut self) {
        self.encoder.take();
        if !self.path.is_empty() {
            let _ = std::fs::remove_file(&self.path);
        }
    }
}
