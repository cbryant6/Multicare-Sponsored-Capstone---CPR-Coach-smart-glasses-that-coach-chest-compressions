"""Check the C# port against the Python engine on recorded sessions.

Runs cpr_engine.coach.run_live (Python) and the C# ParityRunner on the same
head_pose.csv files and compares every compression and the coach state at
every sample.

Needs Mono (mcs + mono on PATH): https://www.mono-project.com/download/stable/

Usage (from the repo root):
    python unity/Tests/check_csharp_parity.py sessions/2026-12-14_P1_s02 sessions/...
"""

import csv
import math
import os
import shutil
import subprocess
import sys
import tempfile

sys.path.insert(0, os.getcwd())
from cpr_engine import load_session                    # noqa: E402
from cpr_engine.coach import run_live                  # noqa: E402
from cpr_engine.depth import Calibration               # noqa: E402

HERE = os.path.dirname(os.path.abspath(__file__))
GAIN, OFFSET = 1.04, 0.0
RATE = {"": 0, "faster": 1, "slower": 2, "good": 3}
DEPTH = {"": 0, "push harder": 1, "ease off": 2, "good": 3}
PROMPT = {
    None: "None", "A little faster": "Faster", "A little slower": "Slower", "Push harder": "PushHarder",
    "Not so deep": "EaseOff", "Start compressions again": "HandsOff", "Good, keep that up": "Praise",
    "You're tiring. Push harder, or swap if you can": "Tiring",
    "Two minutes. Swap if someone can take over": "Swap",
}


def close(a, b, tol):
    if math.isnan(a) and math.isnan(b):
        return True
    return abs(a - b) <= tol


def check(session_dir, exe):
    s = load_session(session_dir)
    comps, states = run_live(s.t, s.height, Calibration(GAIN, OFFSET))
    with tempfile.TemporaryDirectory() as d:
        prefix = os.path.join(d, "out")
        subprocess.run([MONO, exe, os.path.join(session_dir, "head_pose.csv"), prefix, str(GAIN), str(OFFSET)],
                       check=True)
        cs_comps = list(csv.DictReader(open(prefix + "_compressions.csv")))
        cs_states = list(csv.DictReader(open(prefix + "_states.csv")))

    problems = []
    if len(cs_comps) != len(comps):
        problems.append(f"compression count: python {len(comps)}, C# {len(cs_comps)}")
    for i, (p, c) in enumerate(zip(comps, cs_comps)):
        for name, pv, cv in (("t", p.t, c["t"]), ("travel", p.travel_m, c["travel_m"]),
                             ("detected_at", p.detected_at, c["detected_at"]),
                             ("prev_rise", p.prev_rise_m, c["prev_rise_m"])):
            if not close(pv, float(cv), 1e-9):
                problems.append(f"compression {i} {name}: python {pv}, C# {cv}")
    if len(cs_states) != len(states):
        problems.append(f"state count: python {len(states)}, C# {len(cs_states)}")
    mism = 0
    for i, (p, c) in enumerate(zip(states, cs_states)):
        bad = []
        if int(p.active) != int(c["active"]): bad.append("active")
        if not close(p.rate_cpm, float(c["rate_cpm"]), 1e-3): bad.append("rate")
        if RATE[p.rate_cue] != int(c["rate_cue"]): bad.append("rate_cue")
        if not close(p.depth_m * 100, float(c["depth_cm"]), 1e-3): bad.append("depth")
        if DEPTH[p.depth_cue] != int(c["depth_cue"]): bad.append("depth_cue")
        if PROMPT[p.prompt] != c["prompt"]: bad.append(f"prompt {p.prompt!r} vs {c['prompt']}")
        if int(p.tiring) != int(c["tiring"]): bad.append("tiring")
        if int(p.metronome_on) != int(c["metronome_on"]): bad.append("metronome_on")
        if int(p.metronome_tick) != int(c["metronome_tick"]): bad.append("metronome_tick")
        if bad:
            mism += 1
            if mism <= 5:
                problems.append(f"state at t={p.t:.3f}: {', '.join(bad)}")
    if mism > 5:
        problems.append(f"... {mism} states differ in total")
    n_prompts = sum(1 for p in states if p.prompt)
    return len(comps), len(states), n_prompts, problems


MONO = shutil.which("mono") or "mono"


def main():
    mcs = shutil.which("mcs")
    if mcs is None or shutil.which("mono") is None:
        sys.exit("Mono not found: install it and make sure mcs and mono are on PATH.")
    # Build fresh every run (a second or two), outside the repo.
    exe = os.path.join(tempfile.gettempdir(), "cpr_parity.exe")
    src = os.path.join(HERE, "..", "Scripts")
    engine = os.path.join(src, "Engine")
    subprocess.run([mcs, "-nologo", "-out:" + exe, os.path.join(HERE, "ParityRunner.cs"),
                    os.path.join(src, "CoachState.cs")] +
                   [os.path.join(engine, f) for f in sorted(os.listdir(engine)) if f.endswith(".cs")],
                   check=True)
    ok = True
    for d in sys.argv[1:]:
        n_c, n_s, n_p, problems = check(d, exe)
        status = "OK " if not problems else "DIFF"
        print(f"{status} {os.path.basename(d)}: {n_c} compressions, {n_s} states, {n_p} prompts")
        for p in problems:
            print("     " + p)
        ok = ok and not problems
    sys.exit(0 if ok else 1)


if __name__ == "__main__":
    main()
