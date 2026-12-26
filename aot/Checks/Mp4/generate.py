"""Create a 52:52 silent H.264 MP4 from FFmpeg's built-in test pattern."""

import argparse
from pathlib import Path
import shutil
import subprocess
import tempfile


DATA = Path(__file__).resolve().parents[3] / ".build/mp414"


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--ffmpeg", type=Path, help="Local FFmpeg executable with libx264")
    options = parser.parse_args()
    program = options.ffmpeg or next((DATA / "tools/imageio_ffmpeg/binaries").glob("ffmpeg*.exe"),
                                     shutil.which("ffmpeg"))
    if not program or not Path(program).is_file():
        parser.error("Install imageio-ffmpeg in .build/mp414/tools or pass --ffmpeg PATH")

    DATA.mkdir(parents=True, exist_ok=True)
    output = DATA / "replay.mp4"
    # At 40:19 the preceding keyframe is 9 seconds behind the requested frame.
    with tempfile.TemporaryDirectory(dir=DATA) as stage:
        video = Path(stage) / output.name
        subprocess.run([
            str(Path(program).resolve()), "-nostdin", "-hide_banner", "-loglevel", "error",
            "-f", "lavfi", "-i", "testsrc2=size=320x180:rate=20:duration=3172",
            "-an", "-c:v", "libx264", "-pix_fmt", "yuv420p", "-threads", "3",
            "-preset", "veryfast", "-crf", "29", "-g", "200", "-sc_threshold", "0",
            "-bf", "2", "-x264-params", "open-gop=0:b-adapt=0",
            "-movflags", "+faststart", str(video)
        ], check=True)
        video.replace(output)
    print(f"{output}  {output.stat().st_size:,} bytes  H.264 20 fps  3172 s  GOP 200")


if __name__ == "__main__":
    main()
