"""Serve only the synthetic replay.mp4 on an ephemeral IPv4 loopback port."""

import argparse
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from pathlib import Path
import re
import subprocess
import sys
import tempfile
from threading import Thread
import time


VIDEO = Path(__file__).resolve().parents[3] / ".build/mp414/replay.mp4"


class Handler(BaseHTTPRequestHandler):
    protocol_version = "HTTP/1.1"

    def log_message(self, *args):
        pass

    def do_HEAD(self):
        self.send_video(False)

    def do_GET(self):
        self.send_video(True)

    def send_video(self, body):
        if self.path != "/replay.mp4":
            return self.send_error(404)
        size = VIDEO.stat().st_size
        first, last = 0, size - 1
        part = re.fullmatch(r"bytes=([0-9]{0,18})-([0-9]{0,18})", self.headers.get("Range", ""))
        if part and any(part.groups()):
            if not part[1]:
                first = max(0, size - int(part[2]))
            else:
                first = int(part[1])
                if part[2]:
                    last = min(last, int(part[2]))
            if first > last:
                self.send_response(416)
                self.send_header("Content-Range", f"bytes */{size}")
                self.send_header("Content-Length", "0")
                self.end_headers()
                return
            self.send_response(206)
            self.send_header("Content-Range", f"bytes {first}-{last}/{size}")
        else:
            self.send_response(200)
        self.send_header("Content-Type", "video/mp4")
        self.send_header("Accept-Ranges", "bytes")
        self.send_header("Content-Length", str(last - first + 1))
        self.send_header("Cache-Control", "no-store")
        self.end_headers()
        if not body:
            return
        if self.server.trace:
            print(f"GET bytes {first}-{last}/{size}", file=sys.stderr, flush=True)
        # Each seek can interrupt a previous request. Never share a file cursor.
        with VIDEO.open("rb") as stream:
            stream.seek(first)
            while stream.tell() <= last:
                chunk = stream.read(min(32768, last + 1 - stream.tell()))
                if not chunk:
                    break
                self.wfile.write(chunk)
                if self.server.rate and stream.tell() <= last:
                    time.sleep(len(chunk) / self.server.rate)


class Server(ThreadingHTTPServer):
    def handle_error(self, request, client_address):
        if not isinstance(sys.exc_info()[1], ConnectionError):
            super().handle_error(request, client_address)


def run_check(executable, port):
    with subprocess.Popen([str(executable.resolve()), "--check-seek-mp4-long", str(port)],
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
    parser.add_argument("--check", type=Path, metavar="EXE",
                        help="Launch a build supporting --check-seek-mp4-long and exit with its status")
    parser.add_argument("--rate-kib", type=int, default=512,
                        help="Per-request KiB/s limit (default 512, 0 for unlimited)")
    parser.add_argument("--trace", action="store_true", help="Log GET ranges to stderr")
    options = parser.parse_args()
    if options.rate_kib < 0:
        parser.error("--rate-kib must be nonnegative")
    if not VIDEO.is_file():
        parser.error("Missing replay.mp4. Run generate.py first.")
    if options.check and not options.check.is_file():
        parser.error(f"Missing executable {options.check}")
    with Server(("127.0.0.1", 0), Handler) as server:
        server.rate = options.rate_kib * 1024
        server.trace = options.trace
        Thread(target=server.serve_forever, args=(0.05,), daemon=True).start()
        print(f"http://127.0.0.1:{server.server_port}/replay.mp4", flush=True)
        try:
            if options.check:
                return run_check(options.check, server.server_port)
            sys.stdin.buffer.read()
        except KeyboardInterrupt:
            return 130
        finally:
            server.shutdown()
    return 0


if __name__ == "__main__":
    sys.exit(main())
