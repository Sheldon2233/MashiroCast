"""Check GPU color conversion with known SDR patches after tests/viewport.py."""
from pathlib import Path
from PIL import Image
from playback import packet
import struct
import subprocess
import sys
import time

out = Path("build/view-check")
ffmpeg = sys.argv[1] if len(sys.argv) > 1 else "ffmpeg.exe"
cases = [("smpte170m", "tv"), ("bt709", "tv"), ("bt709", "pc"), ("smpte170m", "pc")]
patch = bytes([116]) * (640 * 360) + bytes([96]) * (320 * 180) + bytes([176]) * (320 * 180)


def fixture(codec, matrix, level):
    cmd = [ffmpeg, "-loglevel", "error", "-f", "rawvideo", "-pix_fmt", "yuv420p",
           "-s", "640x360", "-colorspace", matrix, "-color_range", level, "-i", "pipe:0", "-an", "-frames:v", "1", "-c:v", codec,
           "-tune", "zerolatency", "-preset", "ultrafast", "-qp", "12",
           "-colorspace", matrix, "-color_range", level]
    if codec == "libx265":
        cmd.extend(["-x265-params", "log-level=error:pools=2"])
    return subprocess.check_output(cmd + ["-f", "h264" if codec == "libx264" else "hevc", "pipe:1"], input=patch)


def check(number, codec):
    samples = [fixture(codec, *case) for case in cases]
    app = subprocess.Popen([str((out / "view-test.exe").resolve()), "0", "0", "silent"],
                           cwd=out, stdin=subprocess.PIPE, stdout=subprocess.PIPE, stderr=subprocess.STDOUT)
    try:
        for frame in samples:
            app.stdin.write(packet(1, struct.pack(">BBBBHH", number, 1, 30, 0, 640, 360)))
            for i in range(20):
                app.stdin.write(packet(3, frame))
                app.stdin.flush()
                time.sleep(.25 if i == 0 else .035)
    finally:
        app.stdin.close()
        app.wait(timeout=10)
        log = app.stdout.read().decode(errors="replace")
        (out / (codec + "-color.log")).write_text(log)
    assert app.returncode == 0 and log.count("VIEW ") == 20, log
    for i, (matrix, level) in enumerate(cases, 1):
        kr, kb = (.2126, .0722) if matrix == "bt709" else (.299, .114)
        y = 100 * 255 / 219 if level == "tv" else 116
        c = 255 / 224 if level == "tv" else 1
        r, b = y + 2 * (1 - kr) * 48 * c, y - 2 * (1 - kb) * 32 * c
        g = (y - kr * r - kb * b) / (1 - kr - kb)
        expected = tuple(round(x) for x in (r, g, b))
        with Image.open(out / ("check-%d-5.bmp" % i)) as image:
            pixel = image.getpixel((image.width // 2, image.height // 2))[:3]
        print(codec, matrix, level, "expected", expected, "got", pixel, flush=True)
        assert max(abs(a - b) for a, b in zip(pixel, expected)) <= 3


if __name__ == "__main__":
    for n, codec in enumerate(("libx264", "libx265"), 1):
        check(n, codec)
