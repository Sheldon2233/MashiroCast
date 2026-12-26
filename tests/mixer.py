"""Compare the last Windows sink session and one matching emulator run.
Use one logcat -v epoch excerpt per test. No audio or personal identifiers
are printed. Rates are approximate; only complete common intervals count.
"""
import argparse
from pathlib import Path
import math
import re
import statistics


def read(path):
    raw = path.read_bytes()
    return raw.decode("utf-16" if raw.startswith(b"\xff\xfe") else "utf-8-sig", "replace")


def fields(line):
    return {k: int(v) for k, v in re.findall(r"([a-zA-Z]+)=(-?\d+)", line)}


def sink(raw):
    rows = []
    names = ("delay period missing dropped overruns scan corrections gap "
             "age peakAge lead peakLead jump queued").split()
    for line in raw.rsplit("MC_CLOCK", 1)[-1].splitlines():
        if "MC_SINK " in line:
            row = fields(line)
        elif line.startswith("SINK "):
            row = dict(zip(names, map(int, line.split()[1:])))
        else:
            continue
        if row["delay"] > 0:
            rows.append(row)
    if not rows:
        raise ValueError("No clocked SINK data")
    delay = sorted(r["delay"] for r in rows)
    print("reports=%d delay_ms p50=%.2f p95=%.2f" %
          (len(rows), statistics.median(delay)/1000, delay[math.ceil(len(rows)*.95)-1]/1000))
    for key in ("missing", "dropped", "overruns", "gap", "peakAge", "jump"):
        if key in rows[-1]:
            print(key + ("_us" if key in ("gap", "peakAge", "jump") else ""),
                  max(abs(r[key]) for r in rows if key in r))


def phone(raw):
    tracks, windows = {}, []
    for line in raw.splitlines():
        when = re.match(r"\s*(\d+\.\d+)\s", line)
        if not when:
            continue
        end = float(when[1])
        track = re.search(r"MixerProbe: cn\.mashiro\.mixertest\.t([123]) ", line)
        if track:
            tracks.setdefault(track[1], []).append((end, fields(line)))
        if "PCM out " in line:
            row = fields(line)
            windows.append((end-row["span"]/1e6, end, row))
    for track, ticks in sorted(tracks.items()):
        print("track", track, "reports", len(ticks), "underruns", max(t["underrun"] for _, t in ticks))
    print("recorder_overflows", raw.count("RecordThread: buffer overflow"))
    if not windows:
        return
    print("peak_capture_gap_us", max(r["captureGap"] for _, _, r in windows),
          "peak_writer_us", max(r["writer"] for _, _, r in windows))
    if set(tracks) != set("123"):
        return
    # The service emits its first marker one second after starting playback.
    opts = [("one", tracks["1"][0][0], min(tracks[k][0][0] for k in "23")-1.1),
            ("three", max(t[0][0] for t in tracks.values()), min(t[-1][0] for t in tracks.values()))]
    for label, lo, hi in opts:
        region = [r for start, end, r in windows if start >= lo and end <= hi]
        if region:
            seconds = sum(r["span"] for r in region)/1e6
            rate = sum(r["frames"] for r in region)/seconds
            print(label, "seconds=%.3f frames_per_s=%.0f payload_Mbps=%.3f" % (seconds, rate, rate*32/1e6))


if __name__ == "__main__":
    args = argparse.ArgumentParser(description=__doc__)
    args.add_argument("sink_log", type=Path)
    args.add_argument("logcat", type=Path, nargs="?")
    options = args.parse_args()
    sink(read(options.sink_log))
    if options.logcat:
        phone(read(options.logcat))
