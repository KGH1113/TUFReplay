pub mod permission;
pub fn now() -> u64 {
    unsafe extern "C" {
        fn clock_gettime_nsec_np(id: u32) -> u64;
    }
    unsafe { clock_gettime_nsec_np(8) }
}
