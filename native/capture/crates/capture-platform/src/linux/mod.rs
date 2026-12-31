#[cfg(target_os = "linux")]
pub fn now() -> u64 {
    unsafe {
        let mut ts = std::mem::zeroed();
        libc::clock_gettime(libc::CLOCK_MONOTONIC, &mut ts);
        ts.tv_sec as u64 * 1000000000 + ts.tv_nsec as u64
    }
}
