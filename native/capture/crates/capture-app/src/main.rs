use capture_audio as audio;
use capture_platform::permission;
use capture_protocol::{Result, V, field, json};
use capture_video as video;
use std::{
    io::{BufRead, BufReader, Write},
    net::TcpStream,
};
fn main() -> Result<()> {
    let args: Vec<_> = std::env::args().collect();
    if args.get(1).map(String::as_str) == Some("--devices") {
        println!(
            "audio: {:?}, cameras: {:?}",
            audio::devices().map(|v| v["devices"].as_array().unwrap().len()),
            video::devices().map(|v| v["devices"].as_array().unwrap().len())
        );
        return Ok(());
    }
    let arg = |key: &str| {
        args.windows(2)
            .find(|a| a[0] == key)
            .map(|a| a[1].as_str())
            .ok_or("missing launch argument")
    };
    let mut socket = TcpStream::connect(("127.0.0.1", arg("--connect-port")?.parse::<u16>()?))?;
    socket.set_nodelay(true)?;
    writeln!(
        socket,
        "{}",
        json!({"protocolVersion":capture_protocol::VERSION,"token":arg("--token")?})
    )?;
    let mut mic = None;
    let mut cam = None;
    for line in BufReader::new(socket.try_clone()?).lines() {
        let msg: V = capture_protocol::from_str(line?.trim_start_matches('\u{feff}'))?;
        let cmd = field(&msg, "command")?;
        let result: Result<V> = (|| match cmd {
            "authorizationStatus" | "authorize" => {
                Ok(json!({"authorizationStatus":permission::status(false,cmd=="authorize")?}))
            }
            "devices" => audio::devices(),
            "arm" => {
                mic.take();
                mic = Some(audio::Audio::open(&msg)?);
                Ok(json!({}))
            }
            "begin" | "end" | "status" => mic
                .as_ref()
                .ok_or("microphone not armed")?
                .send(msg.clone()),
            "disarm" => {
                mic.take();
                Ok(json!({}))
            }
            "cameraDevices" => video::devices(),
            "cameraArm" => {
                cam.take();
                cam = Some(video::Video::open(&msg)?);
                Ok(json!({}))
            }
            "cameraPrepare" | "cameraRelease" | "cameraBegin" | "cameraEnd" => {
                cam.as_ref().ok_or("camera not armed")?.send(msg.clone())
            }
            "cameraDisarm" => {
                cam.take();
                Ok(json!({}))
            }
            "shutdown" => Ok(json!({})),
            _ => Err("unknown command".into()),
        })();
        let response = capture_protocol::response(result);
        writeln!(socket, "{response}")?;
        if cmd == "shutdown" {
            break;
        }
    }
    Ok(())
}
