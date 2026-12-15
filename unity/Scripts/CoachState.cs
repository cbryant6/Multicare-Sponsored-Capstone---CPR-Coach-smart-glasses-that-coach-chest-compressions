// CoachState.cs
// The contract between the measurement side (the live coach) and the
// coaching display (Yan). A CoachStateSource fills a CoachState every frame;
// the display reads it and decides what to show and play.
//
// Plain C# (no Unity types), so the engine can be tested outside Unity.
// Mirrors CoachState in cpr_engine/coach.py. Depth is in centimetres here.

public enum RateCue { None = 0, Faster = 1, Slower = 2, Good = 3 }
public enum DepthCue { None = 0, PushHarder = 1, EaseOff = 2, Good = 3 }

// A spoken prompt. Mostly None; set for a single frame when something should be said.
public enum Prompt { None, Faster, Slower, PushHarder, EaseOff, HandsOff, Praise, Tiring, Swap }

[System.Serializable]
public class CoachState
{
    public bool active;            // compressions are under way
    public float rateCpm;          // compressions per minute; NaN = no reading yet
    public RateCue rateCue;
    public float depthCm;          // compression depth in cm; NaN = no reading (or no calibration)
    public DepthCue depthCue;
    public float handsOffSeconds;  // time since the last compression (0 before the first)
    public Prompt prompt;          // say this now (one frame only)
    public bool tiring;            // compressions fading against the person's own start
    public float decline;          // by what share they have faded (NaN until the baseline is in)
    public bool metronomeOn;       // the beat should be sounding
    public bool metronomeTick;     // play one tick this frame
    public int compressions;       // compressions detected so far in this session

    // Target ranges (AHA adult guidelines)
    public const float RateMin = 100f, RateMax = 120f;
    public const float DepthMinCm = 5f, DepthMaxCm = 6f;

    public CoachState()
    {
        rateCpm = float.NaN;
        depthCm = float.NaN;
        decline = float.NaN;
    }

    // Current wording, same as cpr_engine/coach.py. Yan: change these freely.
    public static string Words(Prompt p)
    {
        switch (p)
        {
            case Prompt.Faster: return "A little faster";
            case Prompt.Slower: return "A little slower";
            case Prompt.PushHarder: return "Push harder";
            case Prompt.EaseOff: return "Not so deep";
            case Prompt.HandsOff: return "Start compressions again";
            case Prompt.Praise: return "Good, keep that up";
            case Prompt.Tiring: return "You're tiring. Push harder, or swap if you can";
            case Prompt.Swap: return "Two minutes. Swap if someone can take over";
            default: return "";
        }
    }
}
