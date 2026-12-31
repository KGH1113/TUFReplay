#[cfg(windows)]
pub fn now() -> u64 {
    #[link(name = "kernel32")]
    unsafe extern "system" {
        fn QueryPerformanceCounter(v: *mut i64) -> i32;
        fn QueryPerformanceFrequency(v: *mut i64) -> i32;
    }
    let (mut n, mut f) = (0, 0);
    unsafe {
        QueryPerformanceCounter(&mut n);
        QueryPerformanceFrequency(&mut f);
    }
    (n as u128 * 1000000000 / f as u128) as u64
}
