using System.Buffers.Binary;
using System.Runtime.InteropServices;

namespace LocalSearch.Storage;

/// <summary>
/// Versioned vector blob formats.
/// F32: [0x01][float32 LE × d]. I8: [0x02][float32 LE scale][int8 × d], value = q * scale.
/// </summary>
public static class VectorCodec
{
    private const byte F32 = 0x01;
    private const byte I8 = 0x02;

    public static byte[] EncodeF32(ReadOnlySpan<float> v)
    {
        var bytes = new byte[1 + v.Length * 4];
        bytes[0] = F32;
        MemoryMarshal.AsBytes(v).CopyTo(bytes.AsSpan(1));
        return bytes;
    }

    public static byte[] EncodeI8(ReadOnlySpan<float> v)
    {
        var max = 0f;
        foreach (var x in v)
        {
            max = Math.Max(max, Math.Abs(x));
        }

        var scale = max > 0 ? max / 127f : 1f;
        var bytes = new byte[1 + 4 + v.Length];
        bytes[0] = I8;
        BinaryPrimitives.WriteSingleLittleEndian(bytes.AsSpan(1), scale);
        for (var i = 0; i < v.Length; i++)
        {
            bytes[5 + i] = (byte)(sbyte)Math.Clamp((int)MathF.Round(v[i] / scale), -127, 127);
        }

        return bytes;
    }

    public static float[] DecodeF32(byte[] blob) => Decode(blob);

    public static float[] Decode(byte[] blob)
    {
        ArgumentNullException.ThrowIfNull(blob);
        switch (blob[0])
        {
            case F32:
                return MemoryMarshal.Cast<byte, float>(blob.AsSpan(1)).ToArray();
            case I8:
            {
                var scale = BinaryPrimitives.ReadSingleLittleEndian(blob.AsSpan(1));
                var v = new float[blob.Length - 5];
                for (var i = 0; i < v.Length; i++)
                {
                    v[i] = (sbyte)blob[5 + i] * scale;
                }

                return v;
            }

            default:
                throw new InvalidDataException($"Unknown vector format 0x{blob[0]:x2}.");
        }
    }
}
