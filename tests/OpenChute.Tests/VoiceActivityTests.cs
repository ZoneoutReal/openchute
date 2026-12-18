using OpenChute.Core;

namespace OpenChute.Tests;

public sealed class VoiceActivityTests
{
    [Fact]
    public void SilenceAndShortNoiseDoNotSubmit()
    {
        var activity = new VoiceActivity();
        activity.Observe(0.001, 10);
        activity.Observe(0.1, 0.1);
        activity.Observe(0, 2);
        Assert.False(activity.HasSpeech);
        Assert.False(activity.HasEnded);
    }

    [Fact]
    public void ContinuesThroughShortPauseAndEndsAfterSpeech()
    {
        var activity = new VoiceActivity();
        activity.Observe(0.04, 0.4);
        activity.Observe(0, 0.5);
        Assert.True(activity.HasSpeech);
        Assert.False(activity.HasEnded);
        activity.Observe(0.05, 0.25);
        activity.Observe(0, 0.8);
        Assert.False(activity.HasEnded);
        activity.Observe(0, 0.1);
        Assert.True(activity.HasEnded);
    }
}
