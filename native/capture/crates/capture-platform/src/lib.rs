#[cfg(target_os = "linux")]
mod linux;
#[cfg(target_os = "macos")]
mod macos;
#[cfg(windows)]
mod windows;
#[cfg(target_os = "linux")]
pub use linux::now;
#[cfg(target_os = "macos")]
pub use macos::{now, permission};
#[cfg(windows)]
pub use windows::now;
#[cfg(not(target_os = "macos"))]
pub mod permission {
    pub fn status(_: bool, _: bool) -> capture_protocol::Result<&'static str> {
        Ok("authorized")
    }
}
