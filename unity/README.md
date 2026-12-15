# unity/ — the coach in C# for the glasses app

The Python engine (`cpr_engine/`) is where ideas are tried and tested. This folder is the same live coach ported to C# for the Unity app on the XREAL glasses.

The Unity project itself is not in this repo yet. This folder is a copy of its scripts, kept here for the team and for testing.

## Scripts (copy into the Unity project's `Assets/Scripts/`)

| File | What it does |
| --- | --- |
| `Engine/StreamingDetector.cs` | Finds compressions in the head height, one sample at a time. Port of `cpr_engine/stream.py`. |
| `Engine/Coach.cs` | Turns compressions into rate, depth, cues, prompts and the metronome. Port of `cpr_engine/coach.py`. |
| `Engine/FatigueMonitor.cs` | Notices compressions fading. Port of `cpr_engine/fatigue.py`. |
| `CoachState.cs` | What the display reads: rate, depth (cm), cues, prompt, metronome tick. |
| `CoachStateSource.cs` | Base class for anything that fills a `CoachState`. |
| `LiveCoachSource.cs` | The live coach on the glasses: reads Main Camera height every frame. |
| `ReplayCoachSource.cs` | Plays a recorded `head_pose.csv` through the coach in the Unity Editor. |
| `MockCoachDriver.cs` | Scripted fake readings, for designing the display (Yan). |
| `CoachDisplayStarter.cs` | A plain three-line display with a metronome click (Yan's starting point). |

The three `Engine/` files and `CoachState.cs` use no Unity types, so they can be compiled and tested outside Unity.

Depth calibration: depth = 1.04 × head travel (Brayden Pro, 9 sessions, Dec 14 2026).

## Keeping C# and Python the same

When `stream.py`, `coach.py` or `fatigue.py` changes, the C# must change the same way. To check, run the C# and the Python on recorded sessions and compare every compression and the coach state at every sample:

```powershell
python unity/Tests/check_csharp_parity.py (Get-ChildItem sessions -Directory).FullName
```

This needs [Mono](https://www.mono-project.com/download/stable/) (`mcs` and `mono` on PATH). Each session should print `OK`.

Dec 14 2026: all 14 recorded sessions match exactly.
