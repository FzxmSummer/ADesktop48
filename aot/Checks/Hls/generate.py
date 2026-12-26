"""Generate two silent, local MPEG-2 transport stream playlists with LibVLC 3."""

import argparse
from collections import Counter
import ctypes as c
import os
from pathlib import Path
import struct
import tempfile
import time


ROOT = Path(__file__).resolve().parents[3]
DEFAULT_VLC = ROOT / "release/Avalonia-AOT-preview.32/libvlc/win-x64"
DEFAULT_DATA = ROOT / ".build/hls-check"
LONG_DATA = ROOT / ".build/long14/data"
FPS = 25
SEGMENT = 10
LONG_SECONDS = 52 * 60 + 52


def write_clip(path, width, height, duration):
    # Planar YUV 4:2:0, a moving grayscale ramp, no audio.
    chroma = b"\x80" * (width * height // 2)
    with path.open("wb") as stream:
        stream.write(f"YUV4MPEG2 W{width} H{height} F{FPS}:1 Ip A1:1 C420jpeg\n".encode())
        for frame in range(duration * FPS):
            row = bytes(24 + (x + frame * 5) % 208 for x in range(width))
            stream.write(b"FRAME\n" + row * height + chroma)


def load_engine(directory):
    lib = c.CDLL(str(directory / "libvlc.dll"))
    ptr = c.c_void_p
    signatures = {
        "new": (ptr, c.c_int, c.POINTER(c.c_char_p)),
        "release": (None, ptr),
        "media_new_path": (ptr, ptr, c.c_char_p),
        "media_add_option": (None, ptr, c.c_char_p),
        "media_release": (None, ptr),
        "media_player_new_from_media": (ptr, ptr),
        "media_player_play": (c.c_int, ptr),
        "media_player_get_state": (c.c_int, ptr),
        "media_player_stop": (None, ptr),
        "media_player_release": (None, ptr),
    }
    for name, (result, *args) in signatures.items():
        function = getattr(lib, "libvlc_" + name)
        function.argtypes = args
        function.restype = result
    return lib


def expand(name):
    """Repeat one closed GOP with continuous 90 kHz clocks and TS packet counters."""
    seed = Path(f"{name}-00000001.ts").read_bytes()
    data = bytearray(seed)
    clock, frames, counters = [], [], {}
    packets = Counter()
    # Only accept our own no-B-frame, single-stream VLC MPEG-2 output.
    for start in range(0, len(seed), 188):
        packet = seed[start:start + 188]
        if len(packet) != 188 or packet[0] != 0x47 or not packet[3] & 0x10:
            raise ValueError("Unexpected TS packet format")
        pid = ((packet[1] & 31) << 8) | packet[2]
        counters[start + 3] = pid
        packets[pid] += 1
        body = 4
        if packet[3] & 0x20:
            body = 5 + packet[4]
            if packet[4] and packet[5] & 0x10:
                clock.append((start + 6, int.from_bytes(packet[6:12], "big")))
        if packet[1] & 0x40 and packet[body:body + 4] == b"\0\0\1\xe0":
            if packet[body + 7] & 0xc0 != 0x80:
                raise ValueError("Expected one PTS and no separate DTS")
            pts = packet[body + 9:body + 14]
            ticks = ((pts[0] & 14) << 29 | pts[1] << 22 | (pts[2] & 254) << 14
                     | pts[3] << 7 | pts[4] >> 1)
            frames.append((start, start + body + 9, ticks))

    gop = seed.find(b"\0\0\1\xb8") + 4
    if (len(frames) != FPS * SEGMENT or not clock or gop < 4 or
            seed.count(b"\0\0\1\xb8") != 1 or not seed[gop + 3] & 0x40 or
            any(b[2] - a[2] != 90000 // FPS for a, b in zip(frames, frames[1:])) or
            any(a[1] >= b[1] for a, b in zip(clock, clock[1:])) or
            clock[-1][1] - clock[0][1] >= (SEGMENT * 90000 << 15)):
        raise ValueError("Expected a single ten-second MPEG-2 GOP with valid PCR clocks")
    # A seek to 40:19 is nine seconds from the preceding keyframe.
    manifest = ["#EXTM3U", "#EXT-X-VERSION:3", "#EXT-X-TARGETDURATION:10",
                "#EXT-X-PLAYLIST-TYPE:VOD", "#EXT-X-MEDIA-SEQUENCE:1",
                "#EXT-X-INDEPENDENT-SEGMENTS"]
    for index, second in enumerate(range(0, LONG_SECONDS, SEGMENT)):
        duration = min(SEGMENT, LONG_SECONDS - second)
        cut = len(seed) if duration == SEGMENT else frames[duration * FPS][0]
        for pos, pid in counters.items():
            data[pos] = (seed[pos] & 0xf0) | ((seed[pos] + index * packets[pid]) & 15)
        # Increment the PCR base while retaining the reserved bits and 27 MHz extension.
        for pos, raw in clock:
            data[pos:pos + 6] = (raw + (second * 90000 << 15)).to_bytes(6, "big")
        for _, pos, raw in frames:
            pts = raw + second * 90000
            data[pos] = 0x21 | ((pts >> 29) & 14)
            data[pos + 1:pos + 3] = ((pts >> 14 & 0xfffe) | 1).to_bytes(2, "big")
            data[pos + 3:pos + 5] = ((pts << 1 & 0xfffe) | 1).to_bytes(2, "big")
        # Update MPEG-2 GOP timecode, retaining the closed GOP / broken link flags.
        stamp = ((second // 3600 << 26) | (second // 60 % 60 << 20) | (1 << 19)
                 | (second % 60 << 13) | (seed[gop + 3] & 127))
        data[gop:gop + 4] = stamp.to_bytes(4, "big")
        file = f"{name}-{index + 1:08d}.ts"
        Path(file).write_bytes(memoryview(data)[:cut])
        manifest.extend((f"#EXTINF:{duration}.000,", file))
    manifest.append("#EXT-X-ENDLIST")
    Path(name + ".m3u8").write_text("\n".join(manifest) + "\n", encoding="ascii")
    print(f"{name}.m3u8  {LONG_SECONDS}s  {index + 1} segments  40:19 in {name}-00000242.ts")


def encode(lib, engine, name, width, height, kbps, long_vod=False):
    source = Path.cwd() / "input.y4m"
    duration = 14 if long_vod else 60
    write_clip(source, width, height, duration)
    segment = name + "-########.ts"
    encoder = "venc=avcodec{keyint=250,bframes=0}" if long_vod else "vencoder=avcodec{keyint=50,bframes=0}"
    seglen = 12 if long_vod else 2  # close the seed at the ten-second keyframe
    output = (
        ":sout=#transcode{vcodec=mp2v," + encoder + ","
        f"vb={kbps},acodec=none" + "}:std{access=livehttp{seglen=" + str(seglen) + ",no-delsegs,"
        f"numsegs=0,no-ratecontrol,index={name}.m3u8,index-url={segment}"
        + "},mux=ts{use-key-frames},dst=" + segment + "}"
    )
    media = lib.libvlc_media_new_path(engine, str(source).encode())
    if not media:
        raise RuntimeError(f"LibVLC cannot open {source}")
    try:
        lib.libvlc_media_add_option(media, output.encode())
        player = lib.libvlc_media_player_new_from_media(media)
        if not player:
            raise RuntimeError("LibVLC could not create a player")
        try:
            if lib.libvlc_media_player_play(player) != 0:
                raise RuntimeError(f"Cannot start encoder for {name}")
            deadline = time.monotonic() + 90
            while (state := lib.libvlc_media_player_get_state(player)) != 6:  # Ended
                if state == 7:  # Error
                    raise RuntimeError(f"Encoder failed for {name}")
                if time.monotonic() > deadline:
                    raise TimeoutError(name)
                time.sleep(0.05)
        finally:
            lib.libvlc_media_player_stop(player)
            lib.libvlc_media_player_release(player)
    finally:
        lib.libvlc_media_release(media)
    source.unlink()
    playlist = Path(name + ".m3u8")
    if not playlist.exists():
        raise RuntimeError("Missing playlist. Check LibVLC avcodec, transcode, TS and livehttp plugins.")
    lines = playlist.read_text(encoding="utf-8").splitlines()
    seconds = sum(float(line[8:].split(",")[0]) for line in lines if line.startswith("#EXTINF:"))
    parts = [line for line in lines if line.endswith(".ts")]
    if abs(seconds - duration) >= 1 or "#EXT-X-ENDLIST" not in lines or len(parts) < (2 if long_vod else 25):
        raise RuntimeError(f"Incomplete playlist {playlist}")
    for i, part in enumerate(parts, start=1):
        if part != f"{name}-{i:08d}.ts" or not Path(part).stat().st_size:
            raise RuntimeError(f"Unexpected or empty segment {part}")
    if long_vod:
        expand(name)
    else:
        print(f"{playlist}  {width}x{height}  {seconds:.2f}s  {len(parts)} segments")


def generate(directory, output, long_vod=False):
    args = [b"--quiet", b"--no-sub-autodetect-file", b"--no-audio",
            b"--vout=dummy", b"--aout=dummy"]
    os.environ["VLC_PLUGIN_PATH"] = str(directory / "plugins")
    output.mkdir(parents=True, exist_ok=True)
    # LibVLC's livehttp output uses relative paths to avoid quoting Windows
    # drive letters and spaces in the stream-output chain.
    with os.add_dll_directory(str(directory)), tempfile.TemporaryDirectory(dir=output) as stage:
        lib = load_engine(directory)
        engine = lib.libvlc_new(len(args), (c.c_char_p * len(args))(*args))
        if not engine:
            raise RuntimeError("Cannot initialize LibVLC")
        previous = Path.cwd()
        try:
            os.chdir(stage)
            encode(lib, engine, "low", 160, 90, 75 if long_vod else 140, long_vod)
            encode(lib, engine, "vod", 320, 180, 140 if long_vod else 350, long_vod)
        finally:
            os.chdir(previous)
            lib.libvlc_release(engine)
        for pattern in ("*.ts", "*.m3u8"):
            for path in Path(stage).glob(pattern):
                path.replace(output / path.name)
    print(f"Ready in {output}")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--libvlc-dir", type=Path, default=DEFAULT_VLC,
                        help="Directory containing libvlc.dll and the plugins folder")
    parser.add_argument("--long", action="store_true", help="Generate the 52:52 seek fixture with 10s GOPs")
    parser.add_argument("--output", type=Path, help="Fixture directory (default: .build/hls-check or .build/long14/data)")
    options = parser.parse_args()
    if os.name != "nt" or struct.calcsize("P") != 8:
        parser.error("Use 64-bit Python for Windows x64")
    vlc = options.libvlc_dir.resolve()
    if not (vlc / "libvlc.dll").is_file() or not (vlc / "plugins").is_dir():
        parser.error(f"Missing LibVLC at {vlc}. Pass --libvlc-dir or publish the application first.")
    generate(vlc, (options.output or (LONG_DATA if options.long else DEFAULT_DATA)).resolve(), options.long)
