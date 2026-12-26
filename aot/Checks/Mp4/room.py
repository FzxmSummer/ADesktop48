"""Serve a silent MP4 with moov after mdat, no extension and no HTTP ranges."""

import argparse
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from pathlib import Path
import shutil
import subprocess
import sys
import tempfile
from threading import Thread


BUILD = Path(__file__).resolve().parents[3] / ".build"
VIDEO = BUILD / "media15/tail.mp4"
ENDPOINT = "/room/clip?sig=test%2B15"


def has_tail_index(path):
    """Check top-level MP4 boxes without searching inside compressed video."""
    if not path.is_file() or not 0 < path.stat().st_size < 2 * 1024 * 1024:
        return False
    data = path.read_bytes()
    offset = 0
    seen_media = False
    while offset + 8 <= len(data):
        size = int.from_bytes(data[offset:offset + 4], "big")
        kind = data[offset + 4:offset + 8]
        if size < 8 or offset + size > len(data):
            return False
        if kind == b"moov":
            return seen_media
        if kind == b"mdat":
            seen_media = True
        offset += size
    return False


def prepare_video(parser, ffmpeg):
    if has_tail_index(VIDEO):
        return
    binaries = BUILD / "mp414/tools/imageio_ffmpeg/binaries"
    program = ffmpeg or next(binaries.glob("ffmpeg*.exe"), shutil.which("ffmpeg"))
    if not program or not Path(program).is_file():
        parser.error("Missing FFmpeg. Install imageio-ffmpeg in .build/mp414/tools or pass --ffmpeg PATH")
    VIDEO.parent.mkdir(parents=True, exist_ok=True)
    with tempfile.TemporaryDirectory(dir=VIDEO.parent) as stage:
        clip = Path(stage) / VIDEO.name
        # A normal non-fragmented MP4 without +faststart puts moov at the end.
        subprocess.run([
            str(Path(program).resolve()), "-nostdin", "-hide_banner", "-loglevel", "error",
            "-f", "lavfi", "-i", "testsrc2=size=320x180:rate=20:duration=19.4",
            "-an", "-c:v", "libx264", "-pix_fmt", "yuv420p", "-threads", "3",
            "-preset", "veryfast", "-crf", "29", "-g", "200", "-sc_threshold", "0",
            "-bf", "2", "-x264-params", "open-gop=0:b-adapt=0", str(clip)
        ], check=True)
        if not has_tail_index(clip):
            parser.error("Expected an MP4 with moov after mdat")
        clip.replace(VIDEO)


class Handler(BaseHTTPRequestHandler):
    protocol_version = "HTTP/1.1"

    def log_message(self, *args):
        pass

    def do_HEAD(self):
        self.send_video(False)

    def do_GET(self):
        self.send_video(True)

    def send_video(self, body):
        # Compare the raw request target so a decoded or lost signature fails.
        if self.requestline.split()[1] != ENDPOINT:
            return self.send_error(404)
        if self.server.trace:
            request = self.headers.get("Range", "-")
            print(f"{self.command} Range={request} -> 200", file=sys.stderr, flush=True)
        self.send_response(200)
        self.send_header("Content-Type", "application/octet-stream")
        self.send_header("Content-Length", str(len(self.server.clip)))
        self.send_header("Cache-Control", "no-store")
        self.end_headers()
        if body:
            self.server.requested = True
            self.wfile.write(self.server.clip)


class Server(ThreadingHTTPServer):
    def handle_error(self, request, client_address):
        # LibVLC can close a keep-alive connection while we send or read again.
        if not isinstance(sys.exc_info()[1], ConnectionError):
            super().handle_error(request, client_address)


def run_check(executable, server):
    with subprocess.Popen([str(executable.resolve()), "--check-room-video", str(server.server_port)],
                          stdin=subprocess.DEVNULL) as child:
        log = Path(tempfile.gettempdir()) / f"Desktop48-roomvideo-{child.pid}" / "roomvideo.txt"
        print(f"Log: {log}", flush=True)
        try:
            result = child.wait(timeout=180)
        except (subprocess.TimeoutExpired, KeyboardInterrupt):
            child.kill()
            child.wait()
            raise
        if log.is_file():
            print(log.read_text(encoding="utf-8-sig"))
        if result == 0 and not server.requested:
            print("No GET for the signed room video URL.", file=sys.stderr)
            return 1
        return result


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--check", type=Path, metavar="EXE", help="Launch a build supporting --check-room-video")
    parser.add_argument("--ffmpeg", type=Path, help="Local FFmpeg executable with libx264")
    parser.add_argument("--trace", action="store_true", help="Log request ranges to stderr")
    options = parser.parse_args()
    if options.check and not options.check.is_file():
        parser.error(f"Missing executable {options.check}")
    prepare_video(parser, options.ffmpeg)
    with Server(("127.0.0.1", 0), Handler) as server:
        server.clip = VIDEO.read_bytes()
        server.requested = False
        server.trace = options.trace
        Thread(target=server.serve_forever, args=(0.05,), daemon=True).start()
        print(f"http://127.0.0.1:{server.server_port}{ENDPOINT}", flush=True)
        try:
            if options.check:
                return run_check(options.check, server)
            sys.stdin.buffer.read()
        except KeyboardInterrupt:
            return 130
        finally:
            server.shutdown()
    return 0


if __name__ == "__main__":
    sys.exit(main())
