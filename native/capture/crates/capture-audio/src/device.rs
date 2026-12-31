use capture_protocol::{Result, V, json};
use cpal::{
    Device,
    traits::{DeviceTrait, HostTrait},
};
pub fn devices() -> Result<V> {
    let host = cpal::default_host();
    let default = host.default_input_device().and_then(|d| d.id().ok());
    let mut items = vec![];
    for device in host.input_devices()? {
        if let (Ok(id), Ok(desc)) = (device.id(), device.description()) {
            items.push(json!({"id":id.to_string(),"name":desc.name(),"bluetooth":desc.interface_type()==cpal::InterfaceType::Bluetooth,"isDefault":Some(&id)==default.as_ref()}));
        }
    }
    Ok(json!({"devices":items}))
}
pub(super) fn find(id: &str) -> Result<Device> {
    let host = cpal::default_host();
    if id.is_empty() {
        return host
            .default_input_device()
            .ok_or_else(|| "No default microphone".into());
    }
    let mut named = None;
    for d in host.input_devices()? {
        if d.id().is_ok_and(|x| x.to_string() == id || x.id() == id) {
            return Ok(d);
        }
        if d.description().is_ok_and(|x| x.name() == id) {
            named = Some(d)
        }
    }
    named.ok_or_else(|| "Selected microphone unavailable".into())
}
