// MockCoachDriver.cs
// Fake coach data so the display can be designed and tested before the real
// detector runs on the glasses. Plays a scripted "session" on a loop: starting,
// too slow, good, too shallow, too deep, a pause, tiring, two-minute swap.
//
// Setup: add to any GameObject, then drag that GameObject into the
// CoachDisplay's "Source" field. Tweak the segments in the Inspector to try
// other situations.

using System.Collections.Generic;
using UnityEngine;

public class MockCoachDriver : CoachStateSource
{
    [System.Serializable]
    public class Segment
    {
        public string label = "Good";
        public float seconds = 8f;
        public bool active = true;
        public float rateCpm = 110f;
        public float depthCm = 5.5f;
        public RateCue rateCue = RateCue.Good;
        public DepthCue depthCue = DepthCue.Good;
        public Prompt prompt = Prompt.None;   // spoken once, after the hold delay
        public bool metronomeOn = false;
        public bool tiring = false;
    }

    [Tooltip("Seconds a cue waits before showing, like the real coach (no flicker).")]
    public float holdSeconds = 1.5f;
    [Tooltip("Random wobble added to readings, so numbers look live.")]
    public float rateNoise = 2f, depthNoiseCm = 0.15f;
    public float metronomeBpm = 110f;
    [Tooltip("Show the current segment name in the Console.")]
    public bool logSegments = true;

    public List<Segment> segments = new List<Segment>
    {
        new Segment { label = "Waiting to start", seconds = 4, active = false, rateCpm = float.NaN, depthCm = float.NaN,
                    rateCue = RateCue.None, depthCue = DepthCue.None },
        new Segment { label = "Starting, metronome on", seconds = 6, rateCpm = 104, depthCm = 5.3f,
                    rateCue = RateCue.None, depthCue = DepthCue.None, metronomeOn = true },
        new Segment { label = "Too slow", seconds = 8, rateCpm = 92, depthCm = 5.4f,
                    rateCue = RateCue.Faster, prompt = Prompt.Faster, metronomeOn = true },
        new Segment { label = "Good", seconds = 10, rateCpm = 110, depthCm = 5.5f, prompt = Prompt.Praise },
        new Segment { label = "Too shallow", seconds = 8, rateCpm = 111, depthCm = 4.3f,
                    depthCue = DepthCue.PushHarder, prompt = Prompt.PushHarder },
        new Segment { label = "Too deep", seconds = 8, rateCpm = 109, depthCm = 6.7f,
                    depthCue = DepthCue.EaseOff, prompt = Prompt.EaseOff },
        new Segment { label = "Too fast", seconds = 8, rateCpm = 131, depthCm = 5.4f,
                    rateCue = RateCue.Slower, prompt = Prompt.Slower, metronomeOn = true },
        new Segment { label = "Hands off (pause)", seconds = 12, active = false, rateCpm = float.NaN, depthCm = float.NaN,
                    rateCue = RateCue.None, depthCue = DepthCue.None, prompt = Prompt.HandsOff },
        new Segment { label = "Tiring", seconds = 10, rateCpm = 106, depthCm = 4.6f,
                    depthCue = DepthCue.PushHarder, prompt = Prompt.Tiring, tiring = true },
        new Segment { label = "Two-minute swap", seconds = 6, rateCpm = 108, depthCm = 5.1f, prompt = Prompt.Swap },
    };

    int index = -1;
    float segmentStart, lastCompression, nextTick;
    bool prompted;

    void Start() => NextSegment();

    void Update()
    {
        if (segments.Count == 0) return;
        float now = Time.time;
        Segment s = segments[index];
        if (now - segmentStart >= s.seconds) { NextSegment(); s = segments[index]; }

        float inSegment = now - segmentStart;
        bool held = inSegment >= holdSeconds;
        var st = State;

        st.active = s.active;
        st.rateCpm = float.IsNaN(s.rateCpm) ? float.NaN : s.rateCpm + Random.Range(-rateNoise, rateNoise);
        st.depthCm = float.IsNaN(s.depthCm) ? float.NaN : s.depthCm + Random.Range(-depthNoiseCm, depthNoiseCm);
        st.rateCue = held ? s.rateCue : RateCue.None;
        st.depthCue = held ? s.depthCue : DepthCue.None;
        st.tiring = s.tiring && held;

        if (s.active) lastCompression = now;
        st.handsOffSeconds = s.active ? 0f : now - lastCompression;

        st.prompt = Prompt.None;
        if (!prompted && s.prompt != Prompt.None && held)
        {
            st.prompt = s.prompt;
            prompted = true;
        }

        st.metronomeOn = s.metronomeOn;
        st.metronomeTick = false;
        if (st.metronomeOn && now >= nextTick)
        {
            st.metronomeTick = true;
            nextTick = now + 60f / metronomeBpm;
        }
    }

    void NextSegment()
    {
        index = (index + 1) % segments.Count;
        segmentStart = Time.time;
        prompted = false;
        if (logSegments) Debug.Log($"[MockCoach] {segments[index].label}");
    }
}
