#!/usr/bin/env python3
"""Summarise an ASKA BepInEx LogOutput.log for culling-fix diagnostics.

Usage: diagnose_log.py <LogOutput.log>

Prints: plugin version + patch-installed lines, camera census lines,
the last few telemetry windows, and any patch/load failures. Written so a
third party (or future me) can hand over one log and get a verdict without
reading 77 KB of Unity spam.
"""
import re
import sys

LOAD_RE = re.compile(r"AskaCullingFix ([\d.]+) loaded")
INSTALLED_RE = re.compile(r"TurboBatch patch installed: (\w+)")
MISSING_RE = re.compile(r"TurboBatchRenderer\.(\w+) not found")
FAILED_RE = re.compile(r"TurboBatch patch failed for (\w+): (.+)")
CENSUS_RE = re.compile(r"camera census \(([^)]*)\): picked=(\S*) :: (.*)$")
TELE_RE = re.compile(r"telemetry (\d+)s: (.*)$")
KEEP = ("fps_avg", "worst_frame", "shadow_downgrades_blocked",
        "batch_shadow_retargeted", "prepare_calls", "frame_calls",
        "retarget_no_cam", "cull_cam", "cam_bind", "batch_retarget")


def keyvals(blob):
    out = {}
    for k in KEEP:
        m = re.search(k + r"=([^\s]+)", blob)
        if m:
            out[k] = m.group(1)
    return out


def main(path):
    lines = open(path, "r", errors="replace").read().replace("\r", "").split("\n")
    versions, installed, missing, failed, census, tele = [], [], [], [], [], []
    for ln in lines:
        m = LOAD_RE.search(ln)
        if m:
            versions.append(m.group(1))
        m = INSTALLED_RE.search(ln)
        if m:
            installed.append(m.group(1))
        m = MISSING_RE.search(ln)
        if m:
            missing.append(m.group(1))
        m = FAILED_RE.search(ln)
        if m:
            failed.append(f"{m.group(1)}: {m.group(2)}")
        m = CENSUS_RE.search(ln)
        if m:
            census.append((m.group(1), m.group(2), m.group(3)))
        m = TELE_RE.search(ln)
        if m:
            tele.append((m.group(1), keyvals(m.group(2))))

    print(f"== {path}")
    print(f"loads           : {versions or 'PLUGIN NEVER LOADED'}")
    print(f"patches installed: {installed or 'none'}")
    print(f"patches missing  : {missing or 'none'}")
    print(f"patch failures   : {failed or 'none'}")
    print(f"census lines     : {len(census)}")
    for why, picked, cams in census[:4]:
        names = [c.split("[")[0] for c in cams.split(" | ")]
        print(f"  ({why}) picked={picked}  cameras={names}")
    print(f"telemetry windows: {len(tele)}")
    for secs, kv in tele[-4:]:
        print("  " + " ".join(f"{k}={v}" for k, v in kv.items()))

    if tele:
        first = tele[0][1]
        last = tele[-1][1]

        def num(kv, k):
            try:
                return int(re.sub(r"\D", "", kv.get(k, "0") or "0"))
            except ValueError:
                return 0

        print("\n== verdict")
        if "PrepareCullingWork" not in installed:
            print("prepare path NOT patched - the shadow retarget never runs in this build.")
        if num(last, "prepare_calls") == 0 and num(last, "frame_calls") == 0:
            print("Neither batcher method is being called: wrong target, or the world is paused.")
        if num(last, "prepare_calls") > 0:
            print(f"PrepareCullingWork is live ({last['prepare_calls']}/window).")
        if num(last, "frame_calls") > 0:
            print(f"OnBeginFrameRendering is live ({last['frame_calls']}/window).")
        # Judge on TOTALS across all windows, never on the last window: a session ends with
        # the freecam off, so the final window legitimately reads retargeted=0.
        peak = max(num(kv, "batch_shadow_retargeted") for _, kv in tele)
        calls = max(num(kv, "prepare_calls") for _, kv in tele)
        nocam = max(num(kv, "retarget_no_cam") for _, kv in tele)
        if calls:
            print(f"shadow-list retargets: {peak} of {calls} batcher calls")
            if peak:
                print("  -> a detached camera IS being substituted (retarget is meaningful here).")
            else:
                print("  -> 0 retargets: ASKA already passes the render camera (single-camera setup).")
        if nocam and calls and nocam > calls * 0.01:
            print(f"  !! retarget_no_cam={nocam} - cull camera repeatedly unresolved; check CullCameraName.")
        elif nocam:
            print(f"  retarget_no_cam={nocam} (camera-change frames only - harmless).")
        seen = sorted({picked for _, picked, _ in census if picked and picked != "<none>"})
        if seen:
            print("cameras seen: " + ", ".join(seen))


if __name__ == "__main__":
    if len(sys.argv) != 2:
        sys.exit(__doc__)
    main(sys.argv[1])
