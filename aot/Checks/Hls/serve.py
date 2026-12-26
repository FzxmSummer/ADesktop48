"""Serve the generated HLS sample on loopback, optionally running Desktop48's seek check."""

import argparse
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from pathlib import Path
import re
import subprocess
import sys
import tempfile
import time
from threading import Thread


ROOT = Path(__file__).resolve().parents[3]
DEFAULT_APP = ROOT / "release/Avalonia-AOT-preview.32/ADesktop48.exe"
DEFAULT_DATA = ROOT / ".build/hls-check"
LONG_DATA = ROOT / ".build/long14/data"
MASTER = b"""#EXTM3U
#EXT-X-VERSION:3
#EXT-X-STREAM-INF:BANDWIDTH=240000,RESOLUTION=160x90
low.m3u8
#EXT-X-STREAM-INF:BANDWIDTH=520000,RESOLUTION=320x180
vod.m3u8
"""


def load_files(directory, long_vod=False):
    # Only serve exact names from the two local manifests. The larger fixture
    # stores paths in the allowlist and reads a single segment per request.
    files = {"/master.m3u8": MASTER}
    for name in ("low", "vod"):
        manifest = (directory / f"{name}.m3u8").read_bytes()
        lines = manifest.decode().splitlines()
        if "#EXT-X-ENDLIST" not in lines:
            raise ValueError(f"Incomplete {name}.m3u8")
        durations = [float(line[8:].split(",")[0]) for line in lines if line.startswith("#EXTINF:")]
        if long_vod and durations != [10] * 317 + [2]:
            raise ValueError(f"{name}.m3u8 must contain 317 ten-second segments and a two-second tail")
        if not long_vod and not 59 < sum(durations) < 61:
            raise ValueError(f"Expected a short {name}.m3u8. Use --long for the 52:52 fixture")
        index = 0
        for line in lines:
            if not line or line.startswith("#"):
                continue
            index += 1
            path = directory / f"{name}-{index:08d}.ts"
            if line != path.name or path.is_symlink() or not path.is_file() or not path.stat().st_size:
                raise ValueError(f"Unexpected playlist entry {line}")
            files["/" + line] = path if long_vod else path.read_bytes()
        if index != len(durations):
            raise ValueError(f"Missing segments in {name}.m3u8")
        files[f"/{name}.m3u8"] = manifest
    return files


class Handler(BaseHTTPRequestHandler):
    protocol_version = "HTTP/1.1"

    def log_message(self, *args):
        pass

    def do_GET(self):
        self.respond(True)

    def do_HEAD(self):
        self.respond(False)

    def respond(self, body):
        path = self.path.partition("?")[0]
        fresh = path.startswith("/fresh/")
        if fresh and self.server.fault:
            path = path[6:]
        if self.server.fault and body:
            fault = self.server.fault
            blocked = "/vod-00000244.ts" if fault == "late" else "/vod-00000242.ts"
            recovered = "/vod-00000009.ts" if fault == "retarget" else blocked
            if path == blocked and (not fresh or fault == "missing"):
                self.server.faults += 1
                if fault in ("stall", "late", "retarget"):
                    time.sleep(17)
                else:
                    if not fresh:
                        time.sleep(2)
                    return self.send_error(403)
            elif fresh and path == recovered:
                self.server.recovered += 1
            elif fresh and fault == "retarget" and path == blocked:
                self.server.stale += 1
        content = self.server.files.get(path)
        if content is None:
            return self.send_error(404)
        if isinstance(content, Path):
            try:
                content = content.read_bytes()
            except OSError:
                return self.send_error(404)
        total = len(content)
        first, last = 0, total - 1
        part = re.fullmatch(r"bytes=([0-9]{0,18})-([0-9]{0,18})", self.headers.get("Range", ""))
        if part and any(part.groups()):
            if not part[1]:
                first = max(0, total - int(part[2]))
            else:
                first = int(part[1])
                if part[2]:
                    last = min(last, int(part[2]))
            if first > last:
                self.send_response(416)
                self.send_header("Content-Range", f"bytes */{total}")
                self.send_header("Content-Length", "0")
                self.end_headers()
                return
            self.send_response(206)
            self.send_header("Content-Range", f"bytes {first}-{last}/{total}")
        else:
            self.send_response(200)
        mime = "video/mp2t" if path.endswith(".ts") else "application/vnd.apple.mpegurl"
        self.send_header("Content-Type", mime)
        self.send_header("Content-Length", str(last - first + 1))
        self.send_header("Accept-Ranges", "bytes")
        self.send_header("Cache-Control", "no-store")
        self.end_headers()
        if body:
            self.wfile.write(content[first:last + 1])


class Server(ThreadingHTTPServer):
    fault = None
    faults = 0
    recovered = 0
    stale = 0

    def handle_error(self, request, client_address):
        # Seeking or switching quality can cancel an outstanding segment.
        if not isinstance(sys.exc_info()[1], ConnectionError):
            super().handle_error(request, client_address)


def run_check(executable, port, long_vod=False, fault=None):
    command = "--check-seek-hls-long" if long_vod else "--check-seek-hls"
    if fault:
        command = "--check-seek-hls-" + fault
    with subprocess.Popen([str(executable), command, str(port)],
                          stdin=subprocess.DEVNULL) as child:
        log = Path(tempfile.gettempdir()) / f"Desktop48-seek-{child.pid}" / "seek.txt"
        print(f"Log: {log}", flush=True)
        try:
            result = child.wait(timeout=180)
        except (subprocess.TimeoutExpired, KeyboardInterrupt):
            child.kill()
            child.wait()
            raise
        if log.exists():
            print(log.read_text(encoding="utf-8-sig"))
        return result


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--long", action="store_true", help="Serve the 52:52 fixture and select --check-seek-hls-long")
    parser.add_argument("--fault", choices=["expire", "stall", "missing", "late", "retarget"],
                        help="Fail at 40:19, block a later segment (late) or seek again during recovery (retarget)")
    parser.add_argument("--data", type=Path, help="Fixture directory (default: .build/hls-check or .build/long14/data)")
    parser.add_argument("--check", type=Path, nargs="?", const=DEFAULT_APP, metavar="EXE",
                        help="Run Desktop48's seek check, then stop the server (default: preview.32)")
    options = parser.parse_args()
    if options.fault and not options.long:
        parser.error("--fault requires --long")
    if options.check and not options.check.is_file():
        parser.error(f"Cannot find Desktop48 at {options.check}")
    try:
        data = options.data or (LONG_DATA if options.long else DEFAULT_DATA)
        files = load_files(data, options.long)
    except (OSError, ValueError) as error:
        parser.error(f"{error}. Run generate.py{' --long' if options.long else ''} first.")
    with Server(("127.0.0.1", 0), Handler) as server:
        server.files = files
        server.fault = options.fault
        Thread(target=server.serve_forever, args=(0.05,), daemon=True).start()
        print(f"http://127.0.0.1:{server.server_port}/vod.m3u8", flush=True)
        try:
            if options.check:
                code = run_check(options.check.resolve(), server.server_port, options.long, options.fault)
                if options.fault:
                    print(f"Faulted segment requests: {server.faults}, recovered segment requests: {server.recovered}")
                    if server.stale:
                        print(f"Stale segment requests after retarget: {server.stale}")
                        return 2
                    if not server.faults or options.fault != "missing" and not server.recovered:
                        return 2
                return code
            sys.stdin.buffer.read()
        except KeyboardInterrupt:
            return 130
        finally:
            server.shutdown()
    return 0


if __name__ == "__main__":
    sys.exit(main())
