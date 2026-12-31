#[cfg(target_os = "macos")]
pub fn status(camera: bool, request: bool) -> capture_protocol::Result<&'static str> {
    use objc2_av_foundation::{AVCaptureDevice, AVMediaTypeAudio, AVMediaTypeVideo};
    let media = unsafe {
        if camera {
            AVMediaTypeVideo
        } else {
            AVMediaTypeAudio
        }
    }
    .ok_or("AVFoundation unavailable")?;
    let read = || unsafe { AVCaptureDevice::authorizationStatusForMediaType(media) }.0;
    if request && read() == 0 {
        let (tx, rx) = std::sync::mpsc::sync_channel(1);
        let handler = block2::RcBlock::new(move |_: objc2::runtime::Bool| {
            let _ = tx.try_send(());
        });
        unsafe { AVCaptureDevice::requestAccessForMediaType_completionHandler(media, &handler) };
        rx.recv_timeout(std::time::Duration::from_secs(90))?;
    }
    Ok(match read() {
        3 => "authorized",
        2 => "denied",
        1 => "restricted",
        _ => "notDetermined",
    })
}
