use super::wav::RATE;
#[derive(Default)]
pub(super) struct Resampler {
    pub rate: u32,
    phase: u32,
    previous: f32,
}
impl Resampler {
    pub fn reset(&mut self, rate: u32, first: f32) {
        self.rate = rate;
        self.phase = 0;
        self.previous = first;
    }
    pub fn convert(
        &mut self,
        samples: &[f32],
        mut write: impl FnMut(i16) -> hound::Result<()>,
    ) -> hound::Result<()> {
        for &s in samples {
            while self.phase < RATE {
                let value = if self.rate == RATE {
                    s
                } else {
                    self.previous + (s - self.previous) * (self.phase as f32 / RATE as f32)
                };
                write((value.clamp(-1., 1.) * 32767.).round() as i16)?;

                self.phase += self.rate;
            }
            self.phase -= RATE;
            self.previous = s;
        }
        Ok(())
    }
}
