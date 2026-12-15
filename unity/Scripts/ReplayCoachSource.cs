// ReplayCoachSource.cs
// Test the coach and the display in the Editor, without the glasses: plays a
// recorded head_pose.csv through the same engine the glasses use, in real time.
//
// Setup:
// 1. Copy a session's head_pose.csv into Assets/Recordings/ and rename it,
//    e.g. 2026-12-14_s11.csv (Unity then imports it as a TextAsset).
// 2. Add this component to any GameObject and drag the csv into Recording.
// 3. On the display, set Source to this component. Press Play.
//
// The results match cpr_engine.coach.run_live on the same file.

using System.Collections.Generic;
using System.Globalization;
using CprCoach.Engine;
using UnityEngine;

public class ReplayCoachSource : CoachStateSource
{
    [Tooltip("A head_pose.csv from a session (t_s,x_m,y_m,z_m,qx,qy,qz,qw).")]
    public TextAsset recording;
    [Tooltip("1 = real time. 2 = twice as fast.")]
    public float speed = 1f;
    public bool loop = false;

    [Header("Depth calibration")]
    public bool useCalibration = true;
    public float gain = 1.04f;
    public float offsetCm = 0f;

    [Header("Debug")]
    public bool logCompressions = true;

    [Header("Read only")]
    public float playbackSeconds;
    public float lengthSeconds;

    double[] times, heights;
    int next;
    double clock;
    StreamingDetector detector;
    Coach coach;
    readonly List<Compression> found = new List<Compression>();

    void Start()
    {
        if (recording == null) { Debug.LogError("ReplayCoachSource: no recording set."); enabled = false; return; }
        Load(recording.text);
        Restart();
    }

    void Load(string text)
    {
        var t = new List<double>();
        var y = new List<double>();
        var lines = text.Split('\n');
        for (int i = 1; i < lines.Length; i++)   // line 0 is the header
        {
            var line = lines[i].Trim();
            if (line.Length == 0) continue;
            var p = line.Split(',');
            t.Add(double.Parse(p[0], CultureInfo.InvariantCulture));
            y.Add(double.Parse(p[2], CultureInfo.InvariantCulture));
        }
        times = t.ToArray();
        heights = y.ToArray();
        lengthSeconds = times.Length > 1 ? (float)(times[times.Length - 1] - times[0]) : 0f;
    }

    void Restart()
    {
        detector = new StreamingDetector();
        coach = new Coach(new CoachConfig(), useCalibration, gain, offsetCm / 100.0);
        State = new CoachState();
        next = 0;
        clock = times.Length > 0 ? times[0] : 0.0;
    }

    void Update()
    {
        if (times == null || times.Length == 0) return;
        clock += Time.deltaTime * speed;

        found.Clear();
        while (next < times.Length && times[next] <= clock)
        {
            detector.Update(times[next], heights[next], found);
            next++;
        }
        for (int i = 0; i < found.Count; i++)
        {
            coach.OnCompression(found[i]);
            if (logCompressions)
                Debug.Log($"[CPR replay] compression {State.compressions + i + 1} at {found[i].t - times[0]:F2} s: " +
                          $"travel {found[i].travelM * 100:F2} cm");
        }
        coach.Tick(clock, State);
        if (logCompressions && State.prompt != Prompt.None)
            Debug.Log($"[CPR replay] say: {CoachState.Words(State.prompt)}  (rate {State.rateCpm:F0}/min, depth {State.depthCm:F1} cm)");

        playbackSeconds = (float)(clock - times[0]);
        if (next >= times.Length && loop) Restart();
    }
}
