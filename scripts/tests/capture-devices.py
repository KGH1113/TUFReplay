"""Opt-in hardware smoke test. All media is local and deleted on exit."""
from contextlib import ExitStack, contextmanager
from concurrent.futures import ThreadPoolExecutor
import json
import os
from pathlib import Path
import secrets
import shutil
import socket
import subprocess
import sys
import tempfile
import time
import wave


@contextmanager
def helper(exe):
    token = secrets.token_hex(16)
    process = None
    try:
        with socket.socket() as listener:
            listener.bind(("127.0.0.1", 0))
            listener.listen(1)
            listener.settimeout(15)
            args = ["--connect-port", str(listener.getsockname()[1]), "--token", token]
            if sys.platform == "darwin":
                subprocess.run(["/usr/bin/open", "-n", exe, "--args", *args], check=True)
            else:
                process = subprocess.Popen([exe, *args], stderr=subprocess.DEVNULL)
            client, _ = listener.accept()
        with client, client.makefile("rb") as stream:
            client.settimeout(100)
            hello = json.loads(stream.readline())
            assert hello["token"] == token and hello["protocolVersion"] == 4

            def send(command, **params):
                client.sendall((json.dumps(dict(command=command, **params)) + "\n").encode())
                result = json.loads(stream.readline())
                if not result["ok"]:
                    raise RuntimeError(f"{command}: {result.get('error', 'unknown')}")
                return result

            yield send
            send("shutdown")
    finally:
        if process:
            try:
                process.wait(timeout=5)
            except subprocess.TimeoutExpired:
                process.kill()
                process.wait()


def smoke(exe, folder):
    video, preview, wav = folder/"test.mp4", folder/"view", folder/"test.wav"
    raw = bytearray(64+960*720*4)
    raw[16] = 1
    preview.write_bytes(raw)
    audio = cam = None
    failed = False
    ffmpeg = shutil.which("ffmpeg")
    with ExitStack() as stack:
        if "--audio-only" not in sys.argv:
            try:
                c = stack.enter_context(helper(exe))
                cameras = c("cameraDevices")["devices"]
                print("cameras",len(cameras),flush=True)
                if cameras:
                    assert ffmpeg
                    c("cameraArm", deviceId=None, width=640,height=480,frameRate=30,bitRate=2500000,
                      ffmpeg=ffmpeg,previewPath=str(preview),recordingDirectory=str(folder))
                    for _ in range(100):
                        with preview.open("rb") as f:
                            if int.from_bytes(f.read(8),"little") >= 2:
                                break
                        time.sleep(.05)
                    else:
                        c("cameraDisarm")
                        raise RuntimeError("No preview after 5s")
                    c("cameraPrepare",path=str(folder/"standby.mp4.partial"),maxBytes=100000000)
                    cam = c
            except Exception as e:
                print("camera failed",str(e)[:220],flush=True)
                failed=True
        if "--camera-only" not in sys.argv:
            try:
                a = stack.enter_context(helper(exe))
                devices = a("devices")["devices"]
                print("inputs",len(devices),flush=True)
                print("permission",a("authorize")["authorizationStatus"],flush=True)
                name = os.environ.get("CAPTURE_INPUT")
                a("arm",deviceId=name)
                print("device_count",len(devices),"selected_default",sum(d.get("isDefault",False) for d in devices))
                audio = a
            except Exception as e:
                print("audio failed",str(e)[:220],flush=True)
                failed=True
        if not (cam or audio):
            raise RuntimeError("no armed device")
        time.sleep(1)
        with ThreadPoolExecutor(max_workers=2) as pool:
            # Windows perf_counter uses QPC, even on Python versions whose monotonic uses GetTickCount.
            start = time.perf_counter_ns()
            commands = []
            if cam:
                commands.append(pool.submit(cam, "cameraBegin",path=str(video),runId="local-test",maxBytes=100000000))
            if audio:
                commands.append(pool.submit(audio, "begin",path=str(wav),runId="local-test"))
            for work in commands:
                work.result()
            print("begin_ack_ms", round((time.perf_counter_ns()-start)/1e6,2))
            if os.environ.get("TUF_FIXTURE_PULSE_PID"):
                # The Linux fixture owns this private audio server.
                import signal
                pid = int(os.environ["TUF_FIXTURE_PULSE_PID"])
                time.sleep(1)
                os.kill(pid,signal.SIGSTOP)
                try:
                    time.sleep(1.6)
                finally:
                    os.kill(pid,signal.SIGCONT)
                time.sleep(3)
            else:
                time.sleep(5)
            end = time.perf_counter_ns()
            if cam:
                video_result = pool.submit(cam,"cameraEnd")
            if audio:
                audio_result = pool.submit(audio,"end")
        if audio:
            result=audio_result.result()
            audio("disarm")
            print("mic restarts",result.get("restarts"))
            with wave.open(str(wav)) as reader:
                frames=reader.getnframes()
                assert frames==result["frameCount"] and frames>0
                sound=any(reader.readframes(frames))
                if os.environ.get("TUF_FIXTURE_PULSE_PID"):
                    reader.rewind()
                    windows = [any(reader.readframes(4800)) for _ in range(frames // 4800)]
                    print("100ms bins", "".join("+" if x else "." for x in windows))
                    assert any(windows[:9]) and any(windows[-9:]) and not all(windows)
                a0=result["firstSampleHostTimeNs"]
                a1=a0+frames*1000000000//reader.getframerate()
                print(f"audio frames={frames} nonzero={sound} first_ms={(a0-start)/1e6:.2f} tail_ms={(a1-end)/1e6:.2f}")
        if cam:
            result=video_result.result()
            cam("cameraDisarm")
            v0=result["firstFrameHostTimeNs"]
            v1=v0+result["durationUs"]*1000
            print(f"video bytes={video.stat().st_size} first_ms={(v0-start)/1e6:.2f} tail_ms={(v1-end)/1e6:.2f}")
            if audio:
                print(f"media tail delta_ms={(v1-a1)/1e6:.2f}")
            subprocess.run([ffmpeg,"-v","error","-xerror","-i",str(video),"-f","null","-"],check=True,timeout=10)
    return int(failed)


if __name__=="__main__":
    if "--use-devices" not in sys.argv:
        raise SystemExit("Pass the helper path and --use-devices to open the microphone and camera.")
    with tempfile.TemporaryDirectory(prefix="tuf-capture-test-") as tmp:
        status=smoke(str(Path(sys.argv[1]).resolve()),Path(tmp))
    print("temporary files removed", not Path(tmp).exists())
    sys.exit(status)
