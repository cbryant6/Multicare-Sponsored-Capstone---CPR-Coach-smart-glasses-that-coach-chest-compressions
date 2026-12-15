// FatigueMonitor.cs
// Notice when compressions fade against the person's own start.
// Line-for-line port of cpr_engine/fatigue.py.

using System.Collections.Generic;

namespace CprCoach.Engine
{
    public sealed class FatigueConfig
    {
        public double BaselineS = 30.0;     // the person's own first stretch of compressions
        public int BaselineMinN = 20;       // ...and at least this many compressions in it
        public int RecentN = 20;            // "recent" = the median of this many compressions
        public double Decline = 0.15;       // tiring when travel is down by this share
        public double Recover = 0.07;       // no longer tiring when it is back within this share
        public int SustainN = 10;           // the drop must hold for this many compressions in a row
        public double SwapAfterS = 120.0;   // remind to swap after this long (short pauses included)
        public double RestResetS = 30.0;    // a rest this long starts everything again
        public double PauseS = 2.0;         // gaps longer than this are not compression time
    }

    public sealed class FatigueMonitor
    {
        readonly FatigueConfig cfg;
        bool hasLastT;
        double lastT;

        public double ActiveS, ElapsedS, Baseline, DeclineShare;
        public bool Tiring, SwapDue;

        double baselineFromS, swapSaidAtS;
        readonly List<double> baselineValues = new List<double>();
        readonly List<double> recent = new List<double>();
        int nDown, nBack;
        double[] scratch = new double[64];

        public FatigueMonitor(FatigueConfig config)
        {
            cfg = config ?? new FatigueConfig();
            Reset();
        }

        public void Reset()
        {
            ActiveS = 0.0; ElapsedS = 0.0;
            Baseline = double.NaN; DeclineShare = double.NaN;
            Tiring = false; SwapDue = false;
            baselineFromS = 0.0;
            baselineValues.Clear(); recent.Clear();
            nDown = 0; nBack = 0;
            swapSaidAtS = 0.0;
        }

        /// <summary>Measure the baseline afresh (after "ease off": getting shallower on purpose is not fatigue).</summary>
        public void Rebaseline()
        {
            Baseline = double.NaN; DeclineShare = double.NaN; Tiring = false;
            baselineFromS = ActiveS;
            baselineValues.Clear(); recent.Clear();
            nDown = 0; nBack = 0;
        }

        public void SwapSaid()
        {
            SwapDue = false;
            swapSaidAtS = ElapsedS;
        }

        double Median(List<double> v)
        {
            if (scratch.Length < v.Count) scratch = new double[v.Count * 2];
            return Stats.Median(v, scratch);
        }

        public void OnCompression(double t, double travelM)
        {
            if (hasLastT)
            {
                double gap = t - lastT;
                if (gap >= cfg.RestResetS) Reset();
                else if (gap > 0.0)
                {
                    ElapsedS += gap;
                    if (gap <= cfg.PauseS) ActiveS += gap;
                }
            }
            hasLastT = true; lastT = t;

            if (ElapsedS - swapSaidAtS >= cfg.SwapAfterS) SwapDue = true;

            if (double.IsNaN(travelM)) return;

            if (double.IsNaN(Baseline))
            {
                baselineValues.Add(travelM);
                bool longEnough = ActiveS - baselineFromS >= cfg.BaselineS;
                if (longEnough && baselineValues.Count >= cfg.BaselineMinN) Baseline = Median(baselineValues);
                return;
            }

            recent.Add(travelM);
            if (recent.Count > cfg.RecentN) recent.RemoveAt(0);
            if (recent.Count < cfg.RecentN) return;

            DeclineShare = 1.0 - Median(recent) / Baseline;
            if (DeclineShare >= cfg.Decline) { nDown++; nBack = 0; }
            else if (DeclineShare <= cfg.Recover) { nBack++; nDown = 0; }
            else { nDown = 0; nBack = 0; }
            if (nDown >= cfg.SustainN) Tiring = true;
            if (nBack >= cfg.SustainN) Tiring = false;
        }
    }
}
