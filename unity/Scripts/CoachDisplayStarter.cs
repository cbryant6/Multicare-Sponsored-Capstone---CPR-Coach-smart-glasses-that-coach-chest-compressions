// CoachDisplayStarter.cs
// A deliberately plain starting display: three text lines and a metronome
// click. It exists to prove the wiring works. Yan: replace or redesign
// everything here; keep reading from `source.State`.
//
// Setup:
// 1. Create a world-space Canvas (or reuse one) with three TextMeshPro texts:
//    rate, depth, and a cue/prompt line.
// 2. Add this component to any GameObject and drag in the texts and the
//    MockCoachDriver (as Source).
// 3. Optional: drag an AudioClip into Tick Clip. With none, a short click is
//    generated so the metronome works out of the box.

using TMPro;
using UnityEngine;

[RequireComponent(typeof(AudioSource))]
public class CoachDisplayStarter : MonoBehaviour
{
    public CoachStateSource source;

    [Header("Text")]
    public TMP_Text rateText;
    public TMP_Text depthText;
    public TMP_Text cueText;

    [Header("Colors")]
    public Color goodColor = new Color(0.30f, 0.85f, 0.45f);
    public Color fixColor = new Color(1.00f, 0.70f, 0.20f);
    public Color neutralColor = Color.white;

    [Header("Audio")]
    public AudioClip tickClip;
    [Tooltip("Seconds a spoken prompt's words stay on screen.")]
    public float promptShowSeconds = 3f;

    AudioSource audioSource;
    string lastPrompt = "";
    float promptUntil;

    void Awake()
    {
        audioSource = GetComponent<AudioSource>();
        audioSource.playOnAwake = false;
        if (tickClip == null) tickClip = MakeClick();
    }

    void Update()
    {
        if (source == null) return;
        CoachState s = source.State;

        // Rate
        if (rateText != null)
        {
            rateText.text = float.IsNaN(s.rateCpm) ? "Rate  --" : $"Rate  {s.rateCpm:F0} /min";
            rateText.color = s.rateCue == RateCue.Good ? goodColor
                           : s.rateCue == RateCue.None ? neutralColor : fixColor;
        }

        // Depth
        if (depthText != null)
        {
            depthText.text = float.IsNaN(s.depthCm) ? "Depth  --" : $"Depth  {s.depthCm:F1} cm";
            depthText.color = s.depthCue == DepthCue.Good ? goodColor
                            : s.depthCue == DepthCue.None ? neutralColor : fixColor;
        }

        // Spoken prompt: no text-to-speech yet, so show the words for a few seconds
        // and log them. Recorded voice clips per Prompt can be played here later.
        if (s.prompt != Prompt.None)
        {
            lastPrompt = CoachState.Words(s.prompt);
            promptUntil = Time.time + promptShowSeconds;
            Debug.Log($"[Coach says] {lastPrompt}");
        }
        if (cueText != null)
        {
            if (Time.time < promptUntil) cueText.text = lastPrompt;
            else if (!s.active && s.handsOffSeconds > 0) cueText.text = $"Paused {s.handsOffSeconds:F0} s";
            else cueText.text = "";
        }

        // Metronome
        if (s.metronomeTick && tickClip != null) audioSource.PlayOneShot(tickClip);
    }

    // A 20 ms click so the metronome works with no audio file.
    static AudioClip MakeClick()
    {
        const int rate = 44100;
        int n = rate / 50;
        var data = new float[n];
        for (int i = 0; i < n; i++)
        {
            float env = Mathf.Exp(-i / (n * 0.15f));
            data[i] = env * Mathf.Sin(2f * Mathf.PI * 1500f * i / rate) * 0.8f;
        }
        var clip = AudioClip.Create("click", n, 1, rate, false);
        clip.SetData(data, 0);
        return clip;
    }
}
