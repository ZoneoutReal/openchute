using System.Threading.Channels;
using NAudio.Wave;
using NAudio.CoreAudioApi;
using OpenChute.Core;

namespace OpenChute;

internal sealed class RealtimeDesktopSession : IAsyncDisposable
{
    private readonly RealtimeVoiceClient client = new();
    private readonly CancellationTokenSource lifetime = new();
    private readonly Channel<byte[]> audio = Channel.CreateBounded<byte[]>(64);
    private readonly Channel<FrameEnvelope> frames = Channel.CreateBounded<FrameEnvelope>(new BoundedChannelOptions(1)
    {
        FullMode = BoundedChannelFullMode.DropOldest
    });
    private readonly record struct FrameEnvelope(long Turn, DesktopWindow Window, CapturedWindow Frame);
    private Task? audioPump;
    private Task? framePump;
    private CancellationTokenSource? screen;
    private Task? screenTask;
    private StreamingMicrophone? microphone;
    private long captureGeneration;
    private int failureReported;
    private volatile bool muted;
    private volatile bool started;
    private CapturedWindow? latest;
    private DesktopWindow? latestWindow;
    private long latestAt;
    private readonly object observationLock = new();

    internal event Action? SpeechStarted;
    internal event Action<string>? RequestReady;
    internal event Action<string>? Failed;

    internal RealtimeDesktopSession()
    {
        client.SpeechStarted += () => { if (!muted) SpeechStarted?.Invoke(); };
        client.RequestReady += request => { if (!muted) RequestReady?.Invoke(request); };
        client.Failed += Fail;
    }

    internal async Task StartAsync(string key, string instructions, DesktopWindow target)
    {
        await client.ConnectAsync(key, RealtimeVoiceClient.DefaultModel, instructions, lifetime.Token);
        lifetime.Token.ThrowIfCancellationRequested();
        started = true;
        audioPump = PumpAudioAsync(lifetime.Token);
        framePump = PumpFramesAsync(lifetime.Token);
        SetTarget(target);
        SetMuted(muted);
    }

    internal void SetTarget(DesktopWindow target)
    {
        if (!started || lifetime.IsCancellationRequested)
            return;
        long generation = Interlocked.Increment(ref captureGeneration);
        if (screen is { } old)
        {
            try { old.Cancel(); }
            catch (ObjectDisposedException) { }
        }
        screen = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        lock (observationLock)
        {
            latest = null;
            latestWindow = null;
        }
        screenTask = RunCaptureAsync(target, generation, screen);
    }

    internal CapturedWindow? Latest(DesktopWindow target, PixelBounds bounds)
    {
        lock (observationLock)
        {
            return latestWindow?.Handle == target.Handle && latestWindow?.ProcessStart == target.ProcessStart &&
                latest?.Bounds == bounds && Environment.TickCount64 - latestAt < 1000 ? latest : null;
        }
    }

    internal void SetMuted(bool value)
    {
        muted = value;
        if (!started || lifetime.IsCancellationRequested)
            return;
        if (value)
        {
            microphone?.Dispose();
            microphone = null;
            while (audio.Reader.TryRead(out _)) { }
            _ = ClearAsync();
        }
        else if (microphone is null)
        {
            try
            {
                microphone = new StreamingMicrophone(pcm =>
                {
                    if (!muted && !audio.Writer.TryWrite(pcm))
                        Fail("Realtime audio fell behind. Restart the voice session.");
                });
                microphone.Start();
            }
            catch (Exception)
            {
                Fail("The microphone could not start.");
            }
        }
    }

    private async Task ClearAsync()
    {
        try { await client.ClearAudioAsync(lifetime.Token); }
        catch (OperationCanceledException) { }
        catch (Exception) { Fail("The realtime audio buffer could not be cleared."); }
    }

    private async Task RunCaptureAsync(DesktopWindow target, long generation, CancellationTokenSource source)
    {
        try
        {
            await WindowCapture.StreamFramesAsync(target, frame =>
            {
                if (generation != Interlocked.Read(ref captureGeneration) ||
                    !Native.IsExpectedForeground(target) || !target.TryGetBounds(out var bounds) || bounds != frame.Bounds)
                    return;
                lock (observationLock)
                {
                    latest = frame;
                    latestWindow = target;
                    latestAt = Environment.TickCount64;
                }
                frames.Writer.TryWrite(new(generation, target, frame));
            }, source.Token);
        }
        catch (OperationCanceledException) when (source.IsCancellationRequested) { }
        catch (Exception) { if (!source.IsCancellationRequested) Fail("Live screen capture stopped. Reopen the session."); }
        finally { source.Dispose(); }
    }

    private async Task PumpAudioAsync(CancellationToken token)
    {
        try
        {
            await foreach (byte[] pcm in audio.Reader.ReadAllAsync(token))
                if (!muted)
                    await client.AppendAudioAsync(pcm, token);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception) { Fail("Realtime audio could not be sent."); }
    }

    private async Task PumpFramesAsync(CancellationToken token)
    {
        string? last = null;
        long lastGeneration = 0;
        try
        {
            await foreach (var envelope in frames.Reader.ReadAllAsync(token))
            {
                if (envelope.Turn != Interlocked.Read(ref captureGeneration) ||
                    !Native.IsExpectedForeground(envelope.Window))
                    continue;

                string image = envelope.Frame.Encode(960, 74);
                if (last == image && lastGeneration == envelope.Turn)
                    continue;
                if (envelope.Turn != Interlocked.Read(ref captureGeneration) ||
                    !envelope.Window.TryGetBounds(out var bounds) || bounds != envelope.Frame.Bounds ||
                    !Native.IsExpectedForeground(envelope.Window))
                    continue;
                await client.SendFrameAsync(image, envelope.Window.Title, token);
                last = image;
                lastGeneration = envelope.Turn;
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception) { Fail("Realtime window frames could not be sent."); }
    }

    private void Fail(string message)
    {
        if (!lifetime.IsCancellationRequested && Interlocked.Exchange(ref failureReported, 1) == 0)
            Failed?.Invoke(message);
    }

    public async ValueTask DisposeAsync()
    {
        started = false;
        lifetime.Cancel();
        microphone?.Dispose();
        microphone = null;
        audio.Writer.TryComplete();
        frames.Writer.TryComplete();
        await client.DisposeAsync();
        try { await Task.WhenAll(new[] { audioPump, framePump, screenTask }.OfType<Task>()); }
        catch (Exception) { }
        lifetime.Dispose();
    }
}

internal sealed class StreamingMicrophone : IDisposable
{
    private readonly WasapiCapture source = new();
    private readonly WaveFormat format;
    private readonly PcmStreamConverter converter;
    private readonly Action<byte[]> output;

    internal StreamingMicrophone(Action<byte[]> output)
    {
        this.output = output;
        format = source.WaveFormat is WaveFormatExtensible extensible
            ? extensible.ToStandardWaveFormat() : source.WaveFormat;
        converter = new(format.SampleRate);
        source.DataAvailable += OnData;
    }

    internal void Start() => source.StartRecording();

    private void OnData(object? sender, WaveInEventArgs args)
    {
        int sampleBytes = format.BitsPerSample / 8;
        int channels = format.Channels;
        int count = args.BytesRecorded / (sampleBytes * channels);
        float[] mono = new float[count];
        for (int frame = 0; frame < count; frame++)
        {
            double total = 0;
            for (int channel = 0; channel < channels; channel++)
            {
                int offset = (frame * channels + channel) * sampleBytes;
                total += format.BitsPerSample switch
                {
                    16 => BitConverter.ToInt16(args.Buffer, offset) / 32768d,
                    24 => (args.Buffer[offset] << 8 | args.Buffer[offset + 1] << 16 | args.Buffer[offset + 2] << 24) / 2147483648d,
                    32 when format.Encoding == WaveFormatEncoding.IeeeFloat => BitConverter.ToSingle(args.Buffer, offset),
                    32 => BitConverter.ToInt32(args.Buffer, offset) / 2147483648d,
                    8 => (args.Buffer[offset] - 128) / 128d,
                    _ => 0
                };
            }
            mono[frame] = (float)(total / channels);
        }
        byte[] pcm = converter.Convert(mono);
        if (pcm.Length > 0)
            output(pcm);
    }

    public void Dispose()
    {
        source.DataAvailable -= OnData;
        try { source.StopRecording(); } catch (Exception) { }
        source.Dispose();
    }
}
