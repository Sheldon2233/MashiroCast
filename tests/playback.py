"""Measure Windows video playback using 60 fps Annex B AVC input with access-unit delimiters.
Run from the project root after creating build/clip{3200,1600}.h264 (see README).
The split test sends the same test pattern to two decoders to exercise the full pixel load.
"""
from pathlib import Path
import struct
import subprocess
import time

def packet(tag, data):
    return struct.pack(">BI", tag, len(data)) + data

def run(height):
    src = Path(f"build/clip{height}.h264").read_bytes()
    aud = b"\x00\x00\x00\x01\x09"
    frames = [aud + unit for unit in src.split(aud)[1:]]
    assert len(frames) == 180, len(frames)
    split = height == 1600
    proc = subprocess.Popen(["dist/MashiroCast/engine/viewer.exe", "0", "0"],
                            stdin=subprocess.PIPE, stdout=subprocess.PIPE, stderr=subprocess.PIPE)
    proc.stdin.write(packet(1, bytes([1, 1, 60, int(split)])))
    proc.stdin.flush()
    time.sleep(.5)
    start = time.perf_counter()
    for i in range(540):
        frame = frames[i % len(frames)]
        if split:
            frame = struct.pack(">I", len(frame)) + frame + frame
        wait = start + i / 60 - time.perf_counter()
        if wait > 0:
            time.sleep(wait)
        proc.stdin.write(packet(3, frame))
        proc.stdin.flush()
    proc.stdin.close()
    proc.wait(timeout=15)
    elapsed = time.perf_counter() - start
    output = proc.stdout.read().decode()
    print("dual" if split else "single", f"540 frames in {elapsed:.3f} s", output, flush=True)
    assert proc.returncode == 0 and "SIZE 1440x3200" in output, proc.stderr.read()

if __name__ == "__main__":
    for height in (3200, 1600):
        run(height)
