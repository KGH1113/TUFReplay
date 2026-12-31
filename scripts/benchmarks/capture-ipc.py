"""Time LaunchServices and protocol v4 without starting any capture."""
import json
import pathlib
import secrets
import socket
import statistics
import subprocess
import sys
import time


def measure(app):
    token = secrets.token_hex(16)
    with socket.socket() as listener:
        listener.bind(("127.0.0.1", 0))
        listener.listen(1)
        listener.settimeout(12)
        start = time.perf_counter_ns()
        subprocess.run(["/usr/bin/open", "-n", str(app), "--args", "--connect-port",
                        str(listener.getsockname()[1]), "--token", token], check=True)
        client, _ = listener.accept()
    with client, client.makefile("rb") as reader:
        client.settimeout(10)
        hello = json.loads(reader.readline())
        assert hello["protocolVersion"] == 4 and hello["token"] == token
        elapsed = (time.perf_counter_ns() - start) / 1e6
        rtts = []
        for _ in range(101):
            start = time.perf_counter_ns()
            client.sendall(b'{"command":"authorizationStatus"}\n')
            response = json.loads(reader.readline())
            assert response["ok"] and response["authorizationStatus"]
            rtts.append((time.perf_counter_ns() - start) / 1e3)
        return elapsed, statistics.median(rtts[1:])


apps = [pathlib.Path(p).resolve() for p in sys.argv[1:]]
samples = {app: [] for app in apps}
for iteration in range(6):
    for app in (apps if iteration % 2 == 0 else reversed(apps)):
        result = measure(app)
        if iteration:
            samples[app].append(result)
for app, values in samples.items():
    startup, roundtrip = map(statistics.median, zip(*values))
    print(f"{app}: launch {startup:.2f} ms, status {roundtrip:.2f} us")
