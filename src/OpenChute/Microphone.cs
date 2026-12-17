using System.IO;
using NAudio.Wave;
using NAudio.CoreAudioApi;

namespace OpenChute;

internal sealed class Microphone : IDisposable
{
    private readonly WasapiCapture capture = new();
    private readonly MemoryStream stream = new();
    private readonly TaskCompletionSource<byte[]> result = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly WaveFileWriter writer;
    private bool disposed;
    private bool signal;
    private long audioBytes;

    internal Microphone()
    {
        writer = new WaveFileWriter(new NAudio.Utils.IgnoreDisposeStream(stream), capture.WaveFormat);
        capture.DataAvailable += OnData;
        capture.RecordingStopped += OnStopped;
    }

    internal void Start() => capture.StartRecording();

    internal Task<byte[]> StopAsync()
    {
        capture.StopRecording();
        return result.Task;
    }

    private void OnData(object? sender, WaveInEventArgs args)
    {
        writer.Write(args.Buffer, 0, args.BytesRecorded);
        audioBytes += args.BytesRecorded;
        if (signal)
            return;

        var format = capture.WaveFormat;
        var standard = format is WaveFormatExtensible extensible ? extensible.ToStandardWaveFormat() : format;
        for (int index = 0; index + standard.BitsPerSample / 8 <= args.BytesRecorded;
            index += standard.BitsPerSample / 8)
        {
            double amplitude = standard.BitsPerSample switch
            {
                16 => BitConverter.ToInt16(args.Buffer, index) / 32768d,
                32 when standard.Encoding == WaveFormatEncoding.IeeeFloat => BitConverter.ToSingle(args.Buffer, index),
                32 => BitConverter.ToInt32(args.Buffer, index) / 2147483648d,
                24 => (args.Buffer[index] << 8 | args.Buffer[index + 1] << 16 |
                    args.Buffer[index + 2] << 24) / 2147483648d,
                _ => 1
            };
            if (Math.Abs(amplitude) >= 0.002)
            {
                signal = true;
                break;
            }
        }
    }

    private void OnStopped(object? sender, StoppedEventArgs args)
    {
        writer.Dispose();
        if (args.Exception is not null)
            result.TrySetException(new InvalidOperationException("The microphone stopped unexpectedly."));
        else if (!signal || audioBytes < capture.WaveFormat.AverageBytesPerSecond / 4)
            result.TrySetResult([]);
        else
            result.TrySetResult(stream.ToArray());
    }

    public void Dispose()
    {
        if (disposed)
            return;
        disposed = true;
        capture.Dispose();
        writer.Dispose();
        stream.Dispose();
    }

}
