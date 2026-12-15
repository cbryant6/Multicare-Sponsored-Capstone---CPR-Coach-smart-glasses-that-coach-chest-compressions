// LiveCoachSource.cs
// The real coach on the glasses. Every frame it reads the head height, finds
// compressions, and fills the CoachState that the display reads.
//
// Setup (HelloMR scene):
// 1. Add this component to any GameObject (the same one as HeadPoseRecorder is fine).
// 2. Head: drag in Main Camera (or leave empty to use Camera.main).
// 3. On the display (CoachDisplayStarter or Yan's version), set Source to this.
//
// The maths is in Scripts/Engine (a straight port of cpr_engine, checked
// against the Python on recorded sessions). This file only connects it to Unity.

using System.Collections.Generic;
using CprCoach.Engine;
using UnityEngine;

public class LiveCoachSource : CoachStateSource
{
    [Tooltip("The head: Main Camera. Empty = Camera.main.")]
    public Transform head;

    [Header("Depth calibration (Brayden, Dec 14)")]
    [Tooltip("Off = rate only, no depth readings or depth cues.")]
    public bool useCalibration = true;
    [Tooltip("Depth = gain x head travel + offset.")]
    public float gain = 1.04f;
    public float offsetCm = 0f;

    [Header("Debug")]
    [Tooltip("Write each compression to the log (adb logcat -s Unity).")]
    public bool logCompressions = true;

    StreamingDetector detector;
    Coach coach;
    readonly List<Compression> found = new List<Compression>();

    void Awake()
    {
        ResetSession();
    }

    /// <summary>Start afresh: forget all compressions so far.</summary>
    public void ResetSession()
    {
        detector = new StreamingDetector();
        coach = new Coach(new CoachConfig(), useCalibration, gain, offsetCm / 100.0);
        State = new CoachState();
    }

    // LateUpdate, so the head pose for this frame is already applied.
    void LateUpdate()
    {
        if (head == null)
        {
            if (Camera.main == null) return;
            head = Camera.main.transform;
        }
        double now = Time.realtimeSinceStartupAsDouble;

        found.Clear();
        detector.Update(now, head.position.y, found);
        for (int i = 0; i < found.Count; i++)
        {
            coach.OnCompression(found[i]);
            if (logCompressions)
                Debug.Log($"[CPR] compression {State.compressions + i + 1}: travel {found[i].travelM * 100:F2} cm, " +
                          $"delay {(found[i].detectedAt - found[i].t) * 1000:F0} ms");
        }
        coach.Tick(now, State);
        if (logCompressions && State.prompt != Prompt.None)
            Debug.Log($"[CPR] say: {CoachState.Words(State.prompt)}  (rate {State.rateCpm:F0}/min, depth {State.depthCm:F1} cm)");
    }

    void OnApplicationPause(bool paused)
    {
        // Back from the background: a long gap, so start a fresh session.
        if (!paused) ResetSession();
    }
}
