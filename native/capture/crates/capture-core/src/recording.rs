//! Anchor every run at its first accepted sample, even after a stream restart.
#[derive(Default)]
pub struct Timeline {
    pub first: Option<u64>,
}
impl Timeline {
    pub fn slot(&mut self, time: u64, rate: u32) -> u64 {
        let first = *self.first.get_or_insert(time);
        crate::clock::index(time.saturating_sub(first), rate)
    }
}
