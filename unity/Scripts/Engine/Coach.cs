// Coach.cs
// Coaching rules: turn live compressions into what to show and say.
// Line-for-line port of cpr_engine/coach.py (same thresholds, same timing
// rules, same prompt choices). Plain C#, no Unity types.
//
// Three rules (decision log E3, E12, E22):
// 1. Stay quiet when unsure: "good" only a margin inside the target range.
// 2. Do not flicker: a cue must hold for a moment before it appears
//    ("good" is withdrawn at once when the reading leaves the safe zone).
// 3. Do not nag: prompts are spaced out; a correction repeats only after a while.
//
// Use:
//   var coach = new Coach(new CoachConfig(), hasCalibration: true, gain: 1.04, offsetM: 0.0);
//   foreach (var c in newCompressions) coach.OnCompression(c);
//   coach.Tick(now, state);     // fills the CoachState; call every frame

using System;
using System.Collections.Generic;

namespace CprCoach.Engine
{
    public enum MetronomeMode { Adaptive, Always, Off }

    public sealed class CoachConfig
    {
        public double GoodRateLo = 100.0, GoodRateHi = 120.0;
        public double RateMarginCpm = 3.0;        // "good" only this far inside the range
        public double GoodDepthLoM = 0.05, GoodDepthHiM = 0.06;
        public double DepthMarginM = 0.002;       // "good" only this far inside the range
        public double EaseOffMarginM = 0.002;     // "ease off" only this far past the deep end

        public int RateOverN = 8;                 // rate = median of this many recent gaps
        public int RateMinN = 4;                  // no rate until this many gaps are seen
        public int DepthOverN = 7;                // depth = median of this many recent compressions
        public int DepthMinN = 3;

        public double HoldS = 1.5;                // a cue must hold this long before it shows
        public double PauseS = 2.0;               // no compression for this long = paused
        public double HandsOffAlertS = 10.0;      // prompt to restart after this long paused

        public double PromptGapS = 5.0;           // at least this long between any two prompts
        public double RepeatS = 12.0;             // repeat an uncorrected problem this often
        public double PraiseGapS = 20.0;          // at most this often

        public MetronomeMode Metronome = MetronomeMode.Adaptive;
        public double MetronomeBpm = 110.0;
        public double MetronomeSettleS = 10.0;    // adaptive: silent after holding the right rate this long
        public double MetronomeGraceS = 6.0;      // with the tick on, wait this long before speaking about rate

        public bool FatigueEnabled = true;
        public double FatigueRepeatS = 30.0;
        public FatigueConfig Fatigue = new FatigueConfig();
    }

    internal sealed class HeldCue
    {
        public const int Good = 3;
        public int Shown;
        int waiting;
        double since;

        public int Update(int wanted, double now, double holdS)
        {
            if (wanted == Shown) waiting = wanted;
            else if (Shown == Good)
            {
                // Never leave "good" up while the reading says otherwise.
                Shown = 0;
                waiting = wanted; since = now;
            }
            else if (wanted != waiting) { waiting = wanted; since = now; }
            else if (wanted == 0 || now - since >= holdS) Shown = wanted;
            return Shown;
        }

        public void Clear() { Shown = 0; waiting = 0; }
    }

    internal sealed class Metronome
    {
        readonly MetronomeMode mode;
        readonly double period;
        bool settled;
        bool hasInRangeSince; double inRangeSince;
        bool hasNextBeat; double nextBeat;

        public Metronome(CoachConfig cfg)
        {
            mode = cfg.Metronome;
            period = 60.0 / cfg.MetronomeBpm;
        }

        public void Update(double now, bool started, double handsOff, double rate, int rateCue, CoachConfig cfg,
                           out bool on, out bool tick)
        {
            if (mode == MetronomeMode.Off) { on = false; tick = false; return; }

            if (started && handsOff >= cfg.HandsOffAlertS)
            {
                // A long stop: fall silent, and start afresh when they come back.
                on = false;
                settled = false;
                hasInRangeSince = false;
            }
            else if (mode == MetronomeMode.Always) on = true;
            else
            {
                if (settled)
                {
                    if (rateCue == (int)RateCue.Faster || rateCue == (int)RateCue.Slower)
                    {
                        settled = false;            // drifted: bring the tick back
                        hasInRangeSince = false;
                    }
                }
                else if (!double.IsNaN(rate))
                {
                    if (cfg.GoodRateLo <= rate && rate <= cfg.GoodRateHi)
                    {
                        if (!hasInRangeSince) { hasInRangeSince = true; inRangeSince = now; }
                        else if (now - inRangeSince >= cfg.MetronomeSettleS) settled = true;
                    }
                    else hasInRangeSince = false;
                }
                on = !settled;
            }

            if (!on) { hasNextBeat = false; tick = false; return; }
            if (!hasNextBeat) { hasNextBeat = true; nextBeat = now; }
            tick = now >= nextBeat;
            if (tick)
            {
                nextBeat += period;
                if (nextBeat <= now) nextBeat = now + period;   // fell behind: do not burst to catch up
            }
        }
    }

    public sealed class Coach
    {
        readonly CoachConfig cfg;
        readonly bool hasCalibration;
        readonly double gain, offsetM;

        readonly List<double> times = new List<double>();
        readonly List<double> travel = new List<double>();
        bool hasLastT; double lastT;
        readonly HeldCue rateCue = new HeldCue();
        readonly HeldCue depthCue = new HeldCue();
        double lastPromptT = -1e9;
        readonly double[] lastSaid;
        bool correctedSincePraise, handsOffSaid, tiringSaid;
        readonly FatigueMonitor fatigue;
        int wantedRate, wantedDepth;
        readonly Metronome metronome;
        bool hasRateFixSince; double rateFixSince;
        readonly double[] scratch = new double[64];
        int compressionCount;

        public Coach(CoachConfig config, bool hasCalibration, double gain = 1.0, double offsetM = 0.0)
        {
            cfg = config ?? new CoachConfig();
            this.hasCalibration = hasCalibration;
            this.gain = gain;
            this.offsetM = offsetM;
            lastSaid = new double[Enum.GetValues(typeof(Prompt)).Length];
            for (int i = 0; i < lastSaid.Length; i++) lastSaid[i] = -1e9;
            fatigue = cfg.FatigueEnabled ? new FatigueMonitor(cfg.Fatigue) : null;
            metronome = new Metronome(cfg);
        }

        // ---- inputs ----------------------------------------------------------------

        public void OnCompression(Compression c)
        {
            compressionCount++;
            if (hasLastT && c.t - lastT > cfg.PauseS)
            {
                // A new run after a pause: old readings no longer describe it.
                times.Clear();
                travel.Clear();
            }
            else if (travel.Count > 0 && !double.IsNaN(c.prevRiseM))
            {
                // Steady the previous compression's travel with how far the head came back up after it.
                travel[travel.Count - 1] = 0.5 * (travel[travel.Count - 1] + c.prevRiseM);
            }

            times.Add(c.t);
            if (times.Count > cfg.RateOverN + 1) times.RemoveAt(0);
            if (!double.IsNaN(c.travelM))
            {
                travel.Add(c.travelM);
                if (travel.Count > cfg.DepthOverN) travel.RemoveAt(0);
            }
            hasLastT = true; lastT = c.t;
            handsOffSaid = false;
            if (fatigue != null) fatigue.OnCompression(c.t, c.travelM);
        }

        /// <summary>Fill `state` with what to show at time `now`. Call it every frame.</summary>
        public void Tick(double now, CoachState state)
        {
            double handsOff = !hasLastT ? 0.0 : Math.Max(0.0, now - lastT);
            bool active = hasLastT && handsOff <= cfg.PauseS;

            double rate = double.NaN, depth = double.NaN;
            int rc, dc;
            if (active)
            {
                rate = Rate();
                depth = Depth();
                wantedRate = WantRate(rate);
                wantedDepth = WantDepth(depth);
                rc = rateCue.Update(wantedRate, now, cfg.HoldS);
                dc = depthCue.Update(wantedDepth, now, cfg.HoldS);
            }
            else
            {
                wantedRate = 0; wantedDepth = 0;
                rateCue.Clear(); depthCue.Clear();
                rc = 0; dc = 0;
            }

            // Tiring only counts while the person is not too deep: easing off from too deep is what they were asked to do.
            bool tiring = false;
            double decline = double.NaN;
            if (fatigue != null)
            {
                decline = fatigue.DeclineShare;
                bool tooDeep = !double.IsNaN(depth) && depth > cfg.GoodDepthHiM;
                tiring = active && fatigue.Tiring && dc != (int)DepthCue.EaseOff && !tooDeep;
                if (!fatigue.Tiring) tiringSaid = false;
            }

            if (rc == (int)RateCue.Faster || rc == (int)RateCue.Slower)
            {
                if (!hasRateFixSince) { hasRateFixSince = true; rateFixSince = now; }
            }
            else hasRateFixSince = false;

            bool metOn, metTick;
            metronome.Update(now, hasLastT, handsOff, rate, rc, cfg, out metOn, out metTick);

            Prompt prompt = ChoosePrompt(now, active, handsOff, rc, dc, tiring, metOn);

            state.active = active;
            state.rateCpm = (float)rate;
            state.rateCue = (RateCue)rc;
            state.depthCm = (float)(depth * 100.0);
            state.depthCue = (DepthCue)dc;
            state.handsOffSeconds = (float)handsOff;
            state.prompt = prompt;
            state.tiring = tiring;
            state.decline = (float)decline;
            state.metronomeOn = metOn;
            state.metronomeTick = metTick;
            state.compressions = compressionCount;
        }

        // ---- readings --------------------------------------------------------------

        double Rate()
        {
            int nGaps = times.Count - 1;
            if (nGaps < cfg.RateMinN) return double.NaN;
            for (int i = 0; i < nGaps; i++) scratch[i] = times[i + 1] - times[i];
            Array.Sort(scratch, 0, nGaps);
            double med = (nGaps % 2 == 1) ? scratch[nGaps / 2] : 0.5 * (scratch[nGaps / 2 - 1] + scratch[nGaps / 2]);
            return 60.0 / med;
        }

        double Depth()
        {
            if (!hasCalibration || travel.Count < cfg.DepthMinN) return double.NaN;
            return gain * Stats.Median(travel, scratch) + offsetM;
        }

        int WantRate(double rate)
        {
            if (double.IsNaN(rate)) return (int)RateCue.None;
            double lo = cfg.GoodRateLo, hi = cfg.GoodRateHi, m = cfg.RateMarginCpm;
            if (rate < lo) return (int)RateCue.Faster;
            if (rate > hi) return (int)RateCue.Slower;
            if (lo + m <= rate && rate <= hi - m) return (int)RateCue.Good;
            return (int)RateCue.None;
        }

        int WantDepth(double depth)
        {
            if (double.IsNaN(depth)) return (int)DepthCue.None;
            double lo = cfg.GoodDepthLoM, hi = cfg.GoodDepthHiM, m = cfg.DepthMarginM;
            if (depth < lo) return (int)DepthCue.PushHarder;
            // Shallow compressions are the common fault, so the coach is slower to say "ease off".
            if (depth > hi + cfg.EaseOffMarginM) return (int)DepthCue.EaseOff;
            if (lo + m <= depth && depth <= hi - m) return (int)DepthCue.Good;
            return (int)DepthCue.None;
        }

        // ---- speech ----------------------------------------------------------------

        static Prompt RatePrompt(int cue) { return cue == (int)RateCue.Faster ? Prompt.Faster : Prompt.Slower; }
        static Prompt DepthPrompt(int cue) { return cue == (int)DepthCue.PushHarder ? Prompt.PushHarder : Prompt.EaseOff; }

        Prompt ChoosePrompt(double now, bool active, double handsOff, int rc, int dc, bool tiring, bool metronomeOn)
        {
            if (now - lastPromptT < cfg.PromptGapS) return Prompt.None;

            if (!active)
            {
                if (hasLastT && handsOff >= cfg.HandsOffAlertS && !handsOffSaid)
                {
                    handsOffSaid = true;
                    return Say(Prompt.HandsOff, now);
                }
                return Prompt.None;
            }

            // Corrections: the one unsaid longest goes first, depth before rate on a tie.
            bool haveDue = false;
            double bestLast = 0.0;
            Prompt bestCue = Prompt.None;

            // depth
            if (dc != 0 && dc != HeldCue.Good && wantedDepth == dc)
            {
                Prompt p = DepthPrompt(dc);
                double last = lastSaid[(int)p];
                if (now - last >= cfg.RepeatS) { haveDue = true; bestLast = last; bestCue = p; }
            }
            // rate
            if (rc != 0 && rc != HeldCue.Good && wantedRate == rc)
            {
                double fixSince = (hasRateFixSince && rateFixSince != 0.0) ? rateFixSince : now;
                bool inGrace = metronomeOn && now - fixSince < cfg.MetronomeGraceS;
                if (!inGrace)
                {
                    Prompt p = RatePrompt(rc);
                    double last = lastSaid[(int)p];
                    if (now - last >= cfg.RepeatS && (!haveDue || last < bestLast))
                    {
                        haveDue = true; bestLast = last; bestCue = p;
                    }
                }
            }

            // Tiring already says "push harder", so it stands in for that correction.
            if (tiring && (!tiringSaid || now - lastSaid[(int)Prompt.Tiring] >= cfg.FatigueRepeatS))
            {
                tiringSaid = true;
                correctedSincePraise = true;
                if (dc == (int)DepthCue.PushHarder) lastSaid[(int)Prompt.PushHarder] = now;
                return Say(Prompt.Tiring, now);
            }

            if (haveDue)
            {
                correctedSincePraise = true;
                if (bestCue == Prompt.EaseOff && fatigue != null) fatigue.Rebaseline();
                return Say(bestCue, now);
            }

            if (fatigue != null && fatigue.SwapDue)
            {
                fatigue.SwapSaid();
                return Say(Prompt.Swap, now);
            }

            // Praise: once everything measured is good after a correction.
            bool depthFine = dc == HeldCue.Good || !hasCalibration;
            if (correctedSincePraise && rc == HeldCue.Good && depthFine &&
                now - lastSaid[(int)Prompt.Praise] >= cfg.PraiseGapS)
            {
                correctedSincePraise = false;
                return Say(Prompt.Praise, now);
            }
            return Prompt.None;
        }

        Prompt Say(Prompt key, double now)
        {
            lastPromptT = now;
            lastSaid[(int)key] = now;
            return key;
        }
    }
}
