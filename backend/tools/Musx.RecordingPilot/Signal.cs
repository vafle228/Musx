namespace Musx.RecordingPilot;

internal sealed record Signal(float[] Left, float[] Right)
{
    public const int Rate = 11_025;

    public int Length => Left.Length;
    public double Seconds => (double)Length / Rate;

    public byte[] Interleave()
    {
        var samples = new float[Length * 2];
        for (var i = 0; i < Length; i++)
        {
            samples[2 * i] = Left[i];
            samples[2 * i + 1] = Right[i];
        }

        return System.Runtime.InteropServices.MemoryMarshal.AsBytes(samples.AsSpan()).ToArray();
    }

    public static Signal FromStereo(byte[] data)
    {
        if (data.Length == 0 || data.Length % (2 * sizeof(float)) != 0)
            throw new InvalidDataException("Неполный стереосигнал.");

        var samples = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, float>(data);
        var signal = new Signal(new float[samples.Length / 2], new float[samples.Length / 2]);
        for (var i = 0; i < signal.Length; i++)
        {
            signal.Left[i] = samples[2 * i];
            signal.Right[i] = samples[2 * i + 1];
        }

        return signal;
    }
}
