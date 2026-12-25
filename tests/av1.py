"""Play an AV1 IVF fixture through the release viewer. Requires Python 3 on Windows."""
import struct
import sys
import time
from pathlib import Path
from subprocess import Popen, PIPE
from playback import packet

def main(path):
    frames = []
    with path.open("rb") as stream:
        header = stream.read(32)
        assert header[:4] == b"DKIF" and header[8:12] == b"AV01"
        width, height = struct.unpack_from("<HH", header, 12)
        while True:
            meta = stream.read(12)
            if not meta:
                break
            size = struct.unpack_from("<I", meta)[0]
            assert 0 < size <= 16 * 1024**2
            data = stream.read(size)
            assert len(data) == size
            frames.append(data)
    assert frames
    proc = Popen(["dist/MashiroCast/engine/viewer.exe", "0", "0"],
                 stdin=PIPE, stdout=PIPE, stderr=PIPE)
    try:
        proc.stdin.write(packet(1, bytes([3, 1, 60, 0])))
        start = time.perf_counter()
        for i in range(180):
            time.sleep(max(0, start + i / 60 - time.perf_counter()))
            proc.stdin.write(packet(3, frames[i % len(frames)]))
            proc.stdin.flush()
        proc.stdin.close()
    finally:
        proc.wait(timeout=10)
        output = proc.stdout.read().decode()
        print(output, proc.stderr.read().decode(errors="replace")[-600:])
    assert proc.returncode == 0 and f"SIZE {width}x{height}" in output and "PRESENT " in output

if __name__ == "__main__":
    main(Path(sys.argv[1]))
