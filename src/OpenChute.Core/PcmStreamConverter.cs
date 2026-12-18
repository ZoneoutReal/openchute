namespace OpenChute.Core;

// Continuous mono PCM16 output at 24 kHz. Carries the interpolation position across capture buffers.
public sealed class PcmStreamConverter(int sampleRate)
{
    private long frames;
    private long nextOutput = sampleRate;
    private float previous;

    public byte[] Convert(ReadOnlySpan<float> samples)
    {
        using var output = new MemoryStream();
        foreach (float sample in samples)
        {
            float current = float.IsFinite(sample) ? Math.Clamp(sample, -1, 1) : 0;
            if (frames == 0)
                previous = current;
            frames++;
            while (nextOutput <= frames * 24000)
            {
                double fraction = (nextOutput - (frames - 1) * 24000) / 24000.0;
                float value = previous + (current - previous) * (float)Math.Clamp(fraction, 0, 1);
                short pcm = (short)Math.Clamp(Math.Round(value * 32767), short.MinValue, short.MaxValue);
                output.WriteByte((byte)pcm);
                output.WriteByte((byte)(pcm >> 8));
                nextOutput += sampleRate;
            }
            previous = current;
        }
        return output.ToArray();
    }
}
