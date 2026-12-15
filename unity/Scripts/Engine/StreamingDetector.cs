// StreamingDetector.cs
// Live compression detection: one head-pose sample in, compressions out.
// Line-for-line port of cpr_engine/stream.py (same constants, same filter
// coefficients, same decisions). Plain C#, no Unity types, so it can be
// tested outside Unity against recorded sessions.
//
// Use:
//   var detector = new StreamingDetector();
//   var found = new List<Compression>();
//   // every frame:
//   found.Clear();
//   detector.Update(t, headHeightMetres, found);   // usually adds none, sometimes one or more

using System;
using System.Collections.Generic;

namespace CprCoach.Engine
{
    public struct Compression
    {
        public double t;           // time of the bottom of the compression (input clock), seconds
        public double travelM;     // head travel on the way down, metres
        public double detectedAt;  // time the detector reported it; the difference is the delay
        public double prevRiseM;   // how far the head came back up after the PREVIOUS compression (NaN if none)
    }

    internal sealed class Biquad
    {
        readonly double b0, b1, b2, a1, a2;
        double z1, z2;

        public Biquad(double b0, double b1, double b2, double a1, double a2)
        {
            this.b0 = b0; this.b1 = b1; this.b2 = b2; this.a1 = a1; this.a2 = a2;
        }

        public double Step(double x)
        {
            double y = b0 * x + z1;
            z1 = b1 * x - a1 * y + z2;
            z2 = b2 * x - a2 * y;
            return y;
        }

        public void Reset() { z1 = 0.0; z2 = 0.0; }
    }

    internal static class Stats
    {
        // Median of the first n values of src (src is not changed).
        public static double Median(double[] src, int n, double[] scratch)
        {
            Array.Copy(src, scratch, n);
            Array.Sort(scratch, 0, n);
            return (n % 2 == 1) ? scratch[n / 2] : 0.5 * (scratch[n / 2 - 1] + scratch[n / 2]);
        }

        public static double Median(List<double> src, double[] scratch)
        {
            int n = src.Count;
            for (int i = 0; i < n; i++) scratch[i] = src[i];
            Array.Sort(scratch, 0, n);
            return (n % 2 == 1) ? scratch[n / 2] : 0.5 * (scratch[n / 2 - 1] + scratch[n / 2]);
        }
    }

    public sealed class StreamingDetector
    {
        // ---- constants (cpr_engine/rate.py and stream.py) ----
        public const double RateHz = 50.0;          // even grid the signal is stepped along
        const double MinTravelM = 0.008;            // ignore dips smaller than 8 mm of head travel
        const double RelProminence = 0.4;           // ignore dips under 40% of the typical dip
        const double MaxRateCpm = 220.0;            // no two compressions closer than this allows
        const double RunGapS = 1.5;                 // dips further apart than this are not in the same run
        const int MinRun = 4;                       // fewer dips in a row than this is not CPR

        const double LowpassHz = 6.0;
        const double ConfirmFraction = 0.15;
        const double ConfirmFloorM = 0.003;
        const int TypicalOverN = 8;
        const double BufferS = 2.5;
        const double BottomLookBackS = 0.15;
        const double BottomLookAheadS = 0.10;
        const double MaxHalfCycleS = 0.75;
        const double DropoutS = 0.5;

        // scipy.signal.butter(2, (0.8, 4.0), "bandpass", fs=50, output="sos") and
        // butter(2, 6.0, "lowpass", fs=50, output="sos"): rows are b0, b1, b2, a1, a2.
        static readonly double[][] BandSos =
        {
            new[] { 0.03123892367968625, 0.0624778473593725, 0.03123892367968625, -1.4761193707094011, 0.6366244860572678 },
            new[] { 1.0, -2.0, 1.0, -1.8776371513754009, 0.8898275467942198 },
        };
        static readonly double[][] LowSos =
        {
            new[] { 0.09131490043583196, 0.18262980087166392, 0.09131490043583196, -0.9824057931083952, 0.34766539485172315 },
        };

        readonly double dt = 1.0 / RateHz;
        readonly double minIntervalS = 60.0 / MaxRateCpm;
        readonly double lowDelayS = 0.225 / LowpassHz;   // the smoothing filter reports this much late
        readonly Biquad[] band;
        readonly Biquad[] low;

        // ring buffer of (t, smoothed height)
        readonly int bufCap = (int)(BufferS * RateHz);
        readonly double[] bufT, bufS;
        int bufStart, bufCount;

        bool hasPrev;
        double prevT, prevY, nextTick, origin;
        bool seekingDip;
        double extV, extT, lastTopV;
        bool hasPending;
        double pendingDipT;
        readonly double[] recent = new double[TypicalOverN];
        int recentStart, recentCount;
        readonly double[] recentLinear = new double[TypicalOverN];
        readonly double[] scratch = new double[TypicalOverN];
        bool hasLastBottom;
        double lastBottomT, lastBottomS;
        readonly List<Compression> run = new List<Compression>();
        int runReported;

        public StreamingDetector()
        {
            band = new Biquad[BandSos.Length];
            for (int i = 0; i < BandSos.Length; i++)
            {
                var r = BandSos[i];
                band[i] = new Biquad(r[0], r[1], r[2], r[3], r[4]);
            }
            low = new Biquad[LowSos.Length];
            for (int i = 0; i < LowSos.Length; i++)
            {
                var r = LowSos[i];
                low[i] = new Biquad(r[0], r[1], r[2], r[3], r[4]);
            }
            bufT = new double[bufCap];
            bufS = new double[bufCap];
            Restart();
        }

        /// <summary>Feed one head-pose sample (seconds, metres). Adds any completed compressions to output.</summary>
        public void Update(double t, double height, List<Compression> output)
        {
            if (!hasPrev || t - prevT > DropoutS || t < prevT)
            {
                Restart();
                hasPrev = true;
                prevT = t; prevY = height;
                nextTick = t;
                origin = height;
                return;
            }
            // Step along an even time grid, taking the height on the straight line between the last two samples.
            while (nextTick <= t)
            {
                double span = t - prevT;
                double w = span > 0 ? (nextTick - prevT) / span : 1.0;
                double y = prevY + w * (height - prevY);
                StepGrid(nextTick, y, output);
                nextTick += dt;
            }
            prevT = t; prevY = height;
        }

        public void Restart()
        {
            foreach (var f in band) f.Reset();
            foreach (var f in low) f.Reset();
            bufStart = 0; bufCount = 0;
            hasPrev = false;
            prevT = 0.0; prevY = 0.0; nextTick = 0.0; origin = 0.0;
            seekingDip = true;
            extV = 0.0; extT = 0.0; lastTopV = 0.0;
            hasPending = false; pendingDipT = 0.0;
            recentStart = 0; recentCount = 0;
            hasLastBottom = false; lastBottomT = 0.0; lastBottomS = 0.0;
            run.Clear(); runReported = 0;
        }

        void BufferAppend(double t, double s)
        {
            if (bufCount < bufCap)
            {
                int i = (bufStart + bufCount) % bufCap;
                bufT[i] = t; bufS[i] = s; bufCount++;
            }
            else
            {
                bufT[bufStart] = t; bufS[bufStart] = s;
                bufStart = (bufStart + 1) % bufCap;
            }
        }

        void RecentAppend(double v)
        {
            if (recentCount < TypicalOverN)
            {
                recent[(recentStart + recentCount) % TypicalOverN] = v; recentCount++;
            }
            else
            {
                recent[recentStart] = v;
                recentStart = (recentStart + 1) % TypicalOverN;
            }
        }

        double Typical()
        {
            if (recentCount == 0) return 0.0;
            for (int i = 0; i < recentCount; i++) recentLinear[i] = recent[(recentStart + i) % TypicalOverN];
            return Stats.Median(recentLinear, recentCount, scratch);
        }

        void StepGrid(double t, double y, List<Compression> output)
        {
            // Filter the height relative to where it started, so the filters do not ring at start-up.
            double x = y - origin;
            double v = x;
            for (int i = 0; i < band.Length; i++) v = band[i].Step(v);
            double s = x;
            for (int i = 0; i < low.Length; i++) s = low[i].Step(s);
            BufferAppend(t, s + origin);

            double typical = Typical();
            double confirm = Math.Max(ConfirmFloorM, ConfirmFraction * typical);

            // The band-passed signal proposes dips; each is checked and measured on the smoothed signal a moment later.
            if (seekingDip)
            {
                if (v < extV) { extV = v; extT = t; }
                else if (v > extV + confirm)
                {
                    if (lastTopV - extV >= 0.5 * MinTravelM) { pendingDipT = extT; hasPending = true; }
                    seekingDip = false;
                    extV = v; extT = t;
                }
            }
            else
            {
                if (v > extV) { extV = v; extT = t; }
                else if (v < extV - confirm)
                {
                    lastTopV = extV;
                    seekingDip = true;
                    extV = v; extT = t;
                }
            }

            if (hasPending && t >= pendingDipT + BottomLookAheadS)
            {
                double dipT = pendingDipT;
                hasPending = false;
                OnDip(dipT, typical, t, output);
            }
        }

        void OnDip(double dipT, double typical, double now, List<Compression> output)
        {
            double bottomT, bottom, top;
            if (!Measure(dipT, out bottomT, out bottom, out top)) return;
            double travel = top - bottom;
            // A real compression moves the head by a minimum amount, and by a fair share of what recent compressions did.
            if (travel < Math.Max(MinTravelM, RelProminence * typical)) return;
            if (hasLastBottom && bottomT - lastBottomT < minIntervalS) return;

            double prevRise = double.NaN;
            if (hasLastBottom && bottomT - lastBottomT <= MaxHalfCycleS * 2) prevRise = top - lastBottomS;
            hasLastBottom = true; lastBottomT = bottomT; lastBottomS = bottom;
            RecentAppend(travel);

            var comp = new Compression { t = bottomT - lowDelayS, travelM = travel, detectedAt = now, prevRiseM = prevRise };

            // Only runs of compressions count. The first few of a run are held back until the run is long enough.
            if (run.Count > 0 && comp.t - run[run.Count - 1].t > RunGapS)
            {
                run.Clear(); runReported = 0;
            }
            run.Add(comp);
            if (run.Count >= MinRun)
            {
                for (int i = runReported; i < run.Count; i++)
                {
                    var held = run[i];
                    held.detectedAt = now;
                    run[i] = held;
                    output.Add(held);
                }
                runReported = run.Count;
                if (run.Count > 2 * MinRun)
                {
                    int drop = run.Count - MinRun;
                    run.RemoveRange(0, drop);
                    runReported -= drop;
                }
            }
        }

        bool Measure(double dipT, out double bottomT, out double bottom, out double top)
        {
            double lo = dipT - BottomLookBackS, hi = dipT + BottomLookAheadS;
            bottomT = dipT; bottom = 0.0; top = 0.0;
            bool haveBottom = false;
            for (int k = 0; k < bufCount; k++)
            {
                int i = (bufStart + k) % bufCap;
                double bt = bufT[i], bs = bufS[i];
                if (lo <= bt && bt <= hi && (!haveBottom || bs < bottom)) { bottomT = bt; bottom = bs; haveBottom = true; }
            }
            if (!haveBottom) return false;

            double start = bottomT - MaxHalfCycleS;
            if (hasLastBottom && lastBottomT > start) start = lastBottomT;
            bool haveTop = false;
            for (int k = 0; k < bufCount; k++)
            {
                int i = (bufStart + k) % bufCap;
                double bt = bufT[i], bs = bufS[i];
                if (start <= bt && bt <= bottomT && (!haveTop || bs > top)) { top = bs; haveTop = true; }
            }
            return haveTop;
        }
    }
}
