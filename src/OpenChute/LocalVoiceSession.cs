using System.IO;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Windows.Threading;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;
using Whisper.net;

namespace OpenChute;

// ChatGPT plan sign-in permits text and image inference. Speech stays on this computer.
internal sealed class LocalVoiceSession : IAsyncDisposable
{
    private const string ModelUrl = "https://huggingface.co/ggerganov/whisper.cpp/resolve/main/ggml-base.en.bin";
    private const string ModelDigest = "a03779c86df3323075f5e796cb2ce5029f00ec8869eee3fdfb897afe36c6d002";
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(90) };
    private readonly System.Diagnostics.Stopwatch elapsed = new();
    private readonly CancellationTokenSource lifetime = new();
    private readonly SemaphoreSlim processorGate = new(1, 1);
    private WhisperFactory? factory;
    private Microphone? microphone;
    private CancellationTokenSource? transcription;
    private CancellationTokenSource? screen;
    private Task? screenTask;
    private Task? processing;
    private Task? stopping;
    private long generation;
    private long windowGeneration;
    private bool detected;
    private bool muted;
    private bool initialized;
    private CapturedWindow? latest;
    private DesktopWindow? latestWindow;
    private long latestAt;
    private readonly object frameLock = new();

    internal event Action? SpeechStarted;
    internal event Action<string>? RequestReady;
    internal event Action<string>? Failed;

    internal LocalVoiceSession() => timer.Tick += async (_, _) => await PollAsync();

    internal async Task StartAsync(DesktopWindow target)
    {
        foreach (string library in new[] { "msvcp140.dll", "vcruntime140.dll" })
        {
            if (!NativeLibrary.TryLoad(library, out nint handle))
                throw new InvalidOperationException("Local voice needs the Microsoft Visual C++ Redistributable. Open Settings for the download.");
            NativeLibrary.Free(handle);
        }
        string model = await EnsureModelAsync(lifetime.Token);
        var loaded = await Task.Run(() => WhisperFactory.FromPath(model), lifetime.Token);
        if (lifetime.IsCancellationRequested)
        {
            loaded.Dispose();
            return;
        }
        factory = loaded;
        initialized = true;
        SetTarget(target);
        await StartCaptureAsync();
    }

    private static async Task<string> EnsureModelAsync(CancellationToken token)
    {
        string directory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "OpenChute", "models");
        Directory.CreateDirectory(directory);
        string path = Path.Combine(directory, "ggml-base.en.bin");
        if (File.Exists(path) && await VerifyAsync(path, token))
            return path;

        string temporary = Path.Combine(directory, Guid.NewGuid().ToString("N") + ".download");
        try
        {
            // Model downloads may redirect to a CDN. Credentials are never attached.
            using var download = new HttpClient { Timeout = TimeSpan.FromMinutes(5) };
            using var response = await download.GetAsync(ModelUrl, HttpCompletionOption.ResponseHeadersRead, token);
            response.EnsureSuccessStatusCode();
            await using (var destination = File.Create(temporary))
                await response.Content.CopyToAsync(destination, token);
            if (!await VerifyAsync(temporary, token))
                throw new InvalidDataException("The local speech model failed its checksum.");
            File.Move(temporary, path, overwrite: true);
            return path;
        }
        finally
        {
            if (File.Exists(temporary))
                File.Delete(temporary);
        }
    }

    private static async Task<bool> VerifyAsync(string path, CancellationToken token)
    {
        await using var file = File.OpenRead(path);
        if (file.Length != 147964211)
            return false;
        byte[] hash = await SHA256.HashDataAsync(file, token);
        return Convert.ToHexString(hash).Equals(ModelDigest, StringComparison.OrdinalIgnoreCase);
    }

    private async Task StartCaptureAsync()
    {
        if (!initialized || muted || lifetime.IsCancellationRequested || microphone is not null)
            return;
        if (stopping is { } pending)
            await pending;
        if (muted || lifetime.IsCancellationRequested || microphone is not null)
            return;

        try
        {
            microphone = new Microphone();
            microphone.Start();
            elapsed.Restart();
            detected = false;
            timer.Start();
        }
        catch (Exception)
        {
            microphone?.Dispose();
            microphone = null;
            Failed?.Invoke("The local microphone could not start.");
        }
    }

    private async Task PollAsync()
    {
        var recording = microphone;
        if (recording is null || muted || lifetime.IsCancellationRequested)
            return;

        if (recording.HasUtterance && !detected)
        {
            detected = true;
            generation++;
            transcription?.Cancel();
            SpeechStarted?.Invoke();
        }

        if (!recording.UtteranceEnded && elapsed.Elapsed < TimeSpan.FromSeconds(30))
            return;

        bool hasSpeech = detected;
        long turn = generation;
        microphone = null;
        timer.Stop();
        var stop = StopRecordingAsync(recording);
        stopping = stop;
        byte[] wave = await stop;
        if (muted || lifetime.IsCancellationRequested)
            return;
        await StartCaptureAsync();

        if (hasSpeech && wave.Length > 0)
        {
            var source = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
            transcription = source;
            processing = TranscribeAsync(wave, turn, source);
        }
    }

    private async Task TranscribeAsync(byte[] wave, long turn, CancellationTokenSource source)
    {
        var token = source.Token;
        try
        {
            await processorGate.WaitAsync(token);
            string text;
            try
            {
                text = await Task.Run(async () =>
                {
                    using var stream = new MemoryStream(wave);
                    using var reader = new WaveFileReader(stream);
                    ISampleProvider samples = reader.ToSampleProvider();
                    if (samples.WaveFormat.Channels == 2)
                        samples = new StereoToMonoSampleProvider(samples) { LeftVolume = .5f, RightVolume = .5f };
                    var resampled = new WdlResamplingSampleProvider(samples, 16000);
                    using var converted = new MemoryStream();
                    WaveFileWriter.WriteWavFileToStream(converted, resampled.ToWaveProvider16());
                    converted.Position = 0;
                    using var processor = factory!.CreateBuilder().WithLanguage("en").Build();
                    var phrases = new List<string>();
                    await foreach (var result in processor.ProcessAsync(converted, token))
                        phrases.Add(result.Text.Trim());
                    return string.Join(" ", phrases).Trim();
                }, token);
            }
            finally { processorGate.Release(); }

            if (!muted && !token.IsCancellationRequested && generation == turn && !string.IsNullOrWhiteSpace(text))
                RequestReady?.Invoke(text);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception) { if (!token.IsCancellationRequested) Failed?.Invoke("Local transcription failed. Check the speech model and Windows runtime."); }
        finally
        {
            if (transcription == source)
                transcription = null;
            source.Dispose();
        }
    }

    internal void SetMuted(bool value)
    {
        muted = value;
        if (value)
        {
            generation++;
            transcription?.Cancel();
            timer.Stop();
            if (microphone is { } recording)
            {
                microphone = null;
                stopping = StopRecordingAsync(recording);
            }
        }
        else
            _ = StartCaptureAsync();
    }

    internal void SetTarget(DesktopWindow target)
    {
        if (!initialized || lifetime.IsCancellationRequested)
            return;
        long id = Interlocked.Increment(ref windowGeneration);
        if (screen is { } old) { try { old.Cancel(); } catch (ObjectDisposedException) { } }
        screen = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        lock (frameLock) { latest = null; latestWindow = null; }
        screenTask = CaptureAsync(target, id, screen);
    }

    private async Task CaptureAsync(DesktopWindow window, long id, CancellationTokenSource source)
    {
        try
        {
            await WindowCapture.StreamFramesAsync(window, frame =>
            {
                if (id != Interlocked.Read(ref windowGeneration) || !Native.IsExpectedForeground(window))
                    return;
                lock (frameLock)
                {
                    latest = frame;
                    latestWindow = window;
                    latestAt = Environment.TickCount64;
                }
            }, source.Token);
        }
        catch (OperationCanceledException) when (source.IsCancellationRequested) { }
        catch (Exception) { /* Fresh capture remains available to the task engine. */ }
        finally { source.Dispose(); }
    }

    internal CapturedWindow? Latest(DesktopWindow target, PixelBounds bounds)
    {
        lock (frameLock)
            return latestWindow?.Handle == target.Handle && latestWindow?.ProcessStart == target.ProcessStart &&
                latest?.Bounds == bounds && Environment.TickCount64 - latestAt < 1000 ? latest : null;
    }

    private static async Task<byte[]> StopRecordingAsync(Microphone recording)
    {
        try { return await recording.StopAsync().WaitAsync(TimeSpan.FromSeconds(4)); }
        catch (Exception) { return []; }
        finally { recording.Dispose(); }
    }

    public async ValueTask DisposeAsync()
    {
        lifetime.Cancel();
        SetMuted(true);
        try { await Task.WhenAll(new[] { stopping, processing, screenTask }.OfType<Task>()); }
        catch (Exception) { }
        await processorGate.WaitAsync();
        factory?.Dispose();
        processorGate.Release();
        lifetime.Dispose();
    }
}
