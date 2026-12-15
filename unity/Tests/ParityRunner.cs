// ParityRunner.cs
// Runs the C# StreamingDetector + Coach over a recorded head_pose.csv, exactly
// as the glasses would live, and writes every compression and the coach state
// at every sample. Compare against cpr_engine.coach.run_live with
// tools/check_csharp_parity.py.
//
// Build (no Unity needed; check_csharp_parity.py does this for you):
//   mcs -out:parity.exe Tests/ParityRunner.cs Scripts/CoachState.cs Scripts/Engine/*.cs
// Run:
//   mono parity.exe <head_pose.csv> <out_prefix> [gain offset_m]

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using CprCoach.Engine;

public static class ParityRunner
{
    public static int Main(string[] args)
    {
        if (args.Length < 2) { Console.Error.WriteLine("usage: parity.exe head_pose.csv out_prefix [gain offset_m]"); return 2; }
        var inv = CultureInfo.InvariantCulture;
        bool cal = args.Length >= 4;
        double gain = cal ? double.Parse(args[2], inv) : 1.0;
        double off = cal ? double.Parse(args[3], inv) : 0.0;

        var det = new StreamingDetector();
        var coach = new Coach(new CoachConfig(), cal, gain, off);
        var found = new List<Compression>();
        var state = new CoachState();

        using (var comps = new StreamWriter(args[1] + "_compressions.csv"))
        using (var states = new StreamWriter(args[1] + "_states.csv"))
        {
            comps.WriteLine("t,travel_m,detected_at,prev_rise_m");
            states.WriteLine("t,active,rate_cpm,rate_cue,depth_cm,depth_cue,hands_off_s,prompt,tiring,metronome_on,metronome_tick");
            bool header = true;
            foreach (var line in File.ReadLines(args[0]))
            {
                if (header) { header = false; continue; }
                if (line.Length == 0) continue;
                var p = line.Split(',');
                double t = double.Parse(p[0], inv);
                double y = double.Parse(p[2], inv);    // y_m: height
                found.Clear();
                det.Update(t, y, found);
                foreach (var c in found)
                {
                    coach.OnCompression(c);
                    comps.WriteLine(string.Format(inv, "{0:R},{1:R},{2:R},{3:R}", c.t, c.travelM, c.detectedAt, c.prevRiseM));
                }
                coach.Tick(t, state);
                states.WriteLine(string.Format(inv, "{0:R},{1},{2:R},{3},{4:R},{5},{6:R},{7},{8},{9},{10}",
                    t, state.active ? 1 : 0, state.rateCpm, (int)state.rateCue, state.depthCm, (int)state.depthCue,
                    state.handsOffSeconds, state.prompt, state.tiring ? 1 : 0, state.metronomeOn ? 1 : 0, state.metronomeTick ? 1 : 0));
            }
        }
        return 0;
    }
}
