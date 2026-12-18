using System.IO;
using NAudio.CoreAudioApi;
using NAudio.Wave;
using Windows.Media.SpeechSynthesis;

namespace OpenChute;

internal static class SpokenReply
{
    internal static async Task SpeakAsync(string message, CancellationToken token)
    {
        using var synthesizer = new SpeechSynthesizer();
        using var speech = await synthesizer.SynthesizeTextToStreamAsync(message).AsTask(token);
        using var stream = speech.AsStreamForRead();
        using var wave = new WaveFileReader(stream);
        using var output = new WasapiOut(AudioClientShareMode.Shared, false, 100);
        var finished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        output.PlaybackStopped += (_, args) =>
        {
            if (args.Exception is { } error)
                finished.TrySetException(error);
            else
                finished.TrySetResult();
        };
        output.Init(wave);
        token.ThrowIfCancellationRequested();
        output.Play();
        try { await finished.Task.WaitAsync(token); }
        finally { output.Stop(); }
    }
}
