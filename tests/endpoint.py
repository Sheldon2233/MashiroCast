"""Measure the distribution of estimated output times for silent 48 kHz PCM.
Run on Windows after scripts/build.ps1. No loopback microphone or volume change.
"""
import ctypes as c
import os
import statistics
import subprocess
import sys
import time
from pathlib import Path


class Reading(c.Structure):
    _fields_ = [(s, c.c_int64) for s in "phase observed delay sample".split()] + [
        (s, c.c_int) for s in "period gaps missing dropped recover overrun changes queued scan exclusive".split()
    ]


def now():
    return time.perf_counter_ns() // 1000


def run(dll, frames, mode):
    pcm = (c.c_int16 * (frames * 2))()
    period = dll.mc_pcm_open(mode, 0)
    if not period:
        raise RuntimeError("Default output unavailable or unsupported by the direct path")
    try:
        values = []
        reading = Reading()
        origin = now()
        for i in range(int(3.5 * 48000 / frames)):
            pts = origin + i * frames * 1000 // 48
            left = origin + (i + 1) * frames * 1000 // 48 - now()
            if left > 0:
                time.sleep(left / 1e6)
            if not dll.mc_pcm_push(pcm, frames, pts, now() - pts) or not dll.mc_pcm_read(c.byref(reading)):
                raise RuntimeError("Output lost")
            if reading.observed:
                values.append(reading.delay / 1000)
        if not values or min(values) < 0:
            raise RuntimeError("Missing clock")
        values.sort()
        print(f"batch={frames} mode={'balanced' if mode else 'fast'} period={period}us "
              f"p50={statistics.median(values):.3f} p95={values[int(.95*len(values))]:.3f} "
              f"max={max(values):.3f} ms gaps={reading.gaps} missing={reading.missing} "
              f"dropped={reading.dropped} overruns={reading.overrun} corrections={reading.changes}", flush=True)
    finally:
        dll.mc_pcm_close()


if __name__ == "__main__":
    engine = Path(__file__).resolve().parents[1] / "dist/MashiroCast/engine"
    with os.add_dll_directory(str(engine)):
        device = c.CDLL(str(engine / "AudioDevice.dll"))
        device.mc_pcm_push.argtypes = (c.c_void_p, c.c_int, c.c_int64, c.c_int64)
        device.mc_pcm_read.argtypes = (c.POINTER(Reading),)
        device.mc_pcm_close.restype = None
        if "--busy-fallback" in sys.argv or "--request" in sys.argv:
            requesting = "--request" in sys.argv
            os.environ["MASHIROCAST_EXCLUSIVE"] = "1" if requesting else "0"
            period = device.mc_pcm_open(0, 0)
            if not period:
                raise RuntimeError("No compatible shared output")
            try:
                state = Reading()
                if not device.mc_pcm_read(c.byref(state)) or state.exclusive:
                    raise RuntimeError("Unexpected exclusive use of an active endpoint")
                if requesting:
                    print("PASS active shared endpoint preserved, period", period, flush=True)
                else:
                    subprocess.run([sys.executable, "-B", __file__, "--request"], check=True, timeout=8)
                    if not device.mc_pcm_read(c.byref(state)):
                        raise RuntimeError("First stream lost")
            finally:
                device.mc_pcm_close()
        else:
            for size in (240, 1024):
                for setting in (0, 5):
                    run(device, size, setting)
