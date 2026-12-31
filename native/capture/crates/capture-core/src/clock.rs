pub use capture_platform::now;
pub fn index(ns: u64, rate: u32) -> u64 {
    ((ns as u128 * rate as u128 + 500000000) / 1000000000) as u64
}
#[test]
fn common_clock() {
    for t in 0..36000 {
        let ns = t * 100000000;
        assert_eq!(index(ns, 48000), index(ns, 30) * 1600);
    }
}
