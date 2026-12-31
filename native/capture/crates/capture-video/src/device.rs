use camera::{
    CameraErrorKind, CaptureFormat, CaptureRequest, DeviceId, DeviceSelector, FrameRate,
    ReconnectPolicy,
    blocking::{CameraSystem, Device},
};
use capture_protocol::{Result, V, field, json};
use std::time::Duration;
pub fn devices() -> Result<V> {
    let items = CameraSystem::new()
        .devices()?
        .into_iter()
        .map(|d| json!({"name":d.name,"id":d.id.to_persistent_string()}))
        .collect::<Vec<_>>();
    Ok(json!({"devices":items}))
}
pub(super) struct Profile {
    pub width: u32,
    pub height: u32,
    pub fps: u32,
    pub bitrate: u64,
    pub ffmpeg: String,
    pub id: String,
}

// Device discovery can lag permission grants and USB reconnection. Only the
// camera helper waits here. A missing selection must never open the default.
fn open_camera(system: &CameraSystem, desired: &str, wait: impl FnMut(Duration)) -> Result<Device> {
    let mut selection = if desired.is_empty() {
        Some(DeviceSelector::Default)
    } else {
        DeviceId::parse(desired).ok().map(DeviceSelector::Id)
    };
    retry_unavailable(
        || {
            // Pin the ID once a legacy identifier or device name resolves.
            let selector = if let Some(selector) = &selection {
                selector
            } else {
                let mut matches = system
                    .devices()?
                    .into_iter()
                    .filter(|d| d.id.native_id() == desired || d.name == desired);
                let Some(device) = matches.next() else {
                    return Ok(None);
                };
                if matches.next().is_some() {
                    return Err("Multiple cameras match. Select the camera again.".into());
                }
                selection.insert(DeviceSelector::Id(device.id))
            };
            match system.open(selector.clone()) {
                Ok(device) => Ok(Some(device)),
                Err(error)
                    if matches!(
                        error.kind(),
                        CameraErrorKind::DeviceNotFound | CameraErrorKind::DeviceDisconnected
                    ) =>
                {
                    Ok(None)
                }
                Err(error) => Err(error.into()),
            }
        },
        wait,
    )
}

fn retry_unavailable<T>(
    mut attempt: impl FnMut() -> Result<Option<T>>,
    mut wait: impl FnMut(Duration),
) -> Result<T> {
    for delay in [0, 250, 500, 1000] {
        if delay != 0 {
            wait(Duration::from_millis(delay));
        }
        if let Some(device) = attempt()? {
            return Ok(device);
        }
    }
    Err("Selected camera unavailable".into())
}

pub(super) fn prepare(system: CameraSystem, v: &V) -> Result<(Device, Profile, CaptureRequest)> {
    let device = open_camera(
        &system,
        v["deviceId"].as_str().unwrap_or(""),
        std::thread::sleep,
    )?;
    let p = Profile {
        width: v["width"].as_u64().unwrap_or(640) as u32,
        height: v["height"].as_u64().unwrap_or(480) as u32,
        fps: v["frameRate"].as_u64().unwrap_or(30) as u32,
        bitrate: v["bitRate"].as_u64().unwrap_or(3000000),
        ffmpeg: field(v, "ffmpeg")?.into(),
        id: device.info().id.to_persistent_string(),
    };
    if !(2..=4096).contains(&p.width)
        || !(2..=4096).contains(&p.height)
        || !(1..=240).contains(&p.fps)
    {
        return Err("Invalid video settings".into());
    }
    let request = CaptureRequest::builder()
        .preferred_resolution(p.width, p.height)
        .preferred_frame_rate(FrameRate::new(p.fps, 1)?)
        .preferred_formats(if p.id.starts_with("synthetic|") {
            vec![CaptureFormat::Rgb8]
        } else {
            vec![
                CaptureFormat::Nv12,
                CaptureFormat::Yuyv,
                CaptureFormat::Uyvy,
                CaptureFormat::Rgb8,
                CaptureFormat::Mjpeg,
            ]
        })
        .reconnect(ReconnectPolicy {
            stall_timeout: capture_core::recovery::VIDEO_IDLE,
            ..Default::default()
        })
        .build()?;
    Ok((device, p, request))
}

#[test]
fn selected_camera_never_falls_back_to_another_device() -> Result<()> {
    let system = CameraSystem::synthetic();
    let available = system.devices()?.remove(0);
    let mut delays = Vec::new();
    let missing_id =
        DeviceId::new(available.id.backend().clone(), "missing")?.to_persistent_string();
    let err =
        open_camera(&system, &missing_id, |delay| delays.push(delay.as_millis())).unwrap_err();
    assert_eq!(err.to_string(), "Selected camera unavailable");
    assert_eq!(delays, [250, 500, 1000]);
    for id in [
        available.id.native_id(),
        &available.id.to_persistent_string(),
    ] {
        let device = open_camera(&system, id, |_| panic!("available camera was retried"))?;
        assert_eq!(device.info().id, available.id);
    }
    Ok(())
}

#[test]
fn stops_retrying_when_camera_returns_or_open_fails() -> Result<()> {
    let mut results = [None, None, Some(42)].into_iter();
    let id = retry_unavailable(|| Ok(results.next().unwrap()), |_| {})?;
    assert_eq!(id, 42);
    let err = retry_unavailable::<()>(
        || Err("permission denied".into()),
        |_| panic!("unexpected retry"),
    )
    .unwrap_err();
    assert_eq!(err.to_string(), "permission denied");
    Ok(())
}
