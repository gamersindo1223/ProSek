"""Decode the synthetic ProSekViewer --check-recording output, not a user recording."""

from __future__ import annotations

import argparse
import json
import subprocess
from pathlib import Path


WIDTH, HEIGHT, FPS, FRAMES = 160, 90, 20, 10


def require(condition: bool, message: str) -> None:
    if not condition:
        raise ValueError(message)


def check_frames(label: str, source: Path) -> None:
    # Keep presentation timestamps intact. A resampling decoder could mask dropped frames.
    pixels = subprocess.check_output(
        ["ffmpeg", "-nostdin", "-v", "error", "-i", str(source), "-an", "-vsync", "0",
         "-frames:v", str(FRAMES + 1), "-f", "rawvideo", "-pix_fmt", "rgb24", "-"],
        timeout=30,
    )
    stride = WIDTH * HEIGHT * 3
    require(len(pixels) == stride * FRAMES, f"{label}: unexpected frame count or dimensions")
    for i in range(FRAMES):
        # After the third frame a palette-index delta bug can keep an old colour in GIF.
        for y in (12, HEIGHT - 13):
            offset = i * stride + (WIDTH * y + WIDTH // 2) * 3
            rgb = pixels[offset:offset + 3]
            for channel, value in enumerate(rgb):
                bright = y > HEIGHT // 2 and channel == i % 3
                require(value > 220 if bright else value < 24,
                        f"{label}: frame {i + 1} row {y}: wrong colour or orientation {tuple(rgb)}")
    print(f"{label}: {FRAMES} frames, {WIDTH}x{HEIGHT}, {FPS} fps, order and orientation OK")


def check(directory: Path) -> None:
    require(directory.is_dir(), "Pass the recording-... directory printed by the player")
    require(not any(".part" in p.name for p in directory.rglob("*")), "Unfinished recording files")
    frames = directory / "frames"
    manifest = json.loads((frames / "sequence.json").read_text(encoding="utf-8-sig"))
    expected = {"width": WIDTH, "height": HEIGHT, "frames": FRAMES, "fps": FPS, "firstFrame": 1}
    require(all(manifest.get(k) == v for k, v in expected.items()), "Unexpected PNG manifest")
    files = sorted(frames.glob("frame_*.png"))
    require(len(files) == FRAMES, "Unexpected PNG count")
    for i, path in enumerate(files, 1):
        require(path.name == f"frame_{i:06d}.png", "PNG numbering gap")
        with path.open("rb") as image:
            header = image.read(24)
        require(header[16:24] == WIDTH.to_bytes(4, "big") + HEIGHT.to_bytes(4, "big"), "PNG size")
    check_frames("PNG", frames / "frame_%06d.png")
    for extension in ("gif", "mp4"):
        path = directory / ("test." + extension)
        streams = json.loads(subprocess.check_output(
            ["ffprobe", "-v", "error", "-show_streams", "-of", "json", str(path)], timeout=15,
        ))["streams"]
        video = [s for s in streams if s["codec_type"] == "video"]
        audio = [s for s in streams if s["codec_type"] == "audio"]
        require(len(video) == 1 and len(audio) == int(extension == "mp4"), f"{extension}: wrong streams")
        require((video[0]["width"], video[0]["height"]) == (WIDTH, HEIGHT), f"{extension}: wrong size")
        require(all(abs(float(s["duration"]) - FRAMES / FPS) < .005 for s in video + audio),
                f"{extension}: unexpected stream duration")
        timestamps = json.loads(subprocess.check_output(
            ["ffprobe", "-v", "error", "-select_streams", "v:0", "-show_entries",
             "frame=best_effort_timestamp_time", "-of", "json", str(path)], timeout=15,
        ))["frames"]
        require(len(timestamps) == FRAMES and all(
            abs(float(f["best_effort_timestamp_time"]) - i / FPS) < .001 for i, f in enumerate(timestamps)
        ), f"{extension}: incorrect frame times")
        check_frames(extension.upper(), path)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("directory", type=Path, help="recording-... directory from the runtime check")
    check(parser.parse_args().directory)
