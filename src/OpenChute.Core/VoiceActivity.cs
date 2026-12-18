namespace OpenChute.Core;

// Local end-of-utterance detector. Silence and brief transients do not submit a request.
public sealed class VoiceActivity
{
    public const double SpeechThreshold = 0.012;
    public const double MinimumSpeechSeconds = 0.20;
    public const double EndSilenceSeconds = 0.85;

    private double voicedSeconds;
    private double silenceSeconds;

    public bool HasSpeech => voicedSeconds >= MinimumSpeechSeconds;
    public bool HasEnded { get; private set; }

    public void Observe(double rms, double seconds)
    {
        if (HasEnded)
            return;

        if (rms >= SpeechThreshold)
        {
            voicedSeconds += seconds;
            silenceSeconds = 0;
            return;
        }

        silenceSeconds += seconds;
        if (HasSpeech && silenceSeconds >= EndSilenceSeconds)
            HasEnded = true;
        else if (!HasSpeech && silenceSeconds >= EndSilenceSeconds)
            voicedSeconds = 0;
    }
}
