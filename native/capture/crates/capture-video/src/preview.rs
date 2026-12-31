use capture_protocol::Result;
use std::{
    fs::OpenOptions,
    sync::atomic::{AtomicU64, Ordering},
};
pub(super) struct Preview(memmap2::MmapMut);
impl Preview {
    pub fn new(path: &str) -> Result<Self> {
        let f = OpenOptions::new().read(true).write(true).open(path)?;
        if f.metadata()?.len() < 64 + 960 * 720 * 4 {
            return Err("Incomplete preview mapping".into());
        }
        Ok(Self(unsafe { memmap2::MmapMut::map_mut(&f)? }))
    }
    pub fn requested(&self) -> bool {
        unsafe { std::ptr::read_volatile(self.0.as_ptr().add(16)) != 0 }
    }
    pub fn publish(&mut self, rgb: &[u8], w: usize, h: usize) {
        let scale = (w as f64 / 960.).max(h as f64 / 720.).max(1.);
        let (tw, th) = ((w as f64 / scale) as usize, (h as f64 / scale) as usize);
        let (header, body) = self.0.split_at_mut(64);
        let (seq, meta) = header.split_at_mut(8);
        // Same aligned even/odd publication protocol as CameraPreviewBuffer.
        let counter = unsafe { AtomicU64::from_ptr(seq.as_mut_ptr().cast()) };
        counter.fetch_add(1, Ordering::AcqRel);
        meta[..4].copy_from_slice(&(tw as u32).to_le_bytes());
        meta[4..8].copy_from_slice(&(th as u32).to_le_bytes());
        for y in 0..th {
            for x in 0..tw {
                let i = (y * h / th * w + x * w / tw) * 3;
                let j = ((th - 1 - y) * tw + x) * 4;
                body[j..j + 3].copy_from_slice(&rgb[i..i + 3]);
                body[j + 3] = 255;
            }
        }
        counter.fetch_add(1, Ordering::Release);
    }
}
