using System.Security.Cryptography;

namespace LocalSearch.Indexing.Pipeline;

/// <summary>Cheap duplicate-detection key: SHA-256 over size + first/last 64 KB (hex, 128-bit).</summary>
public static class ContentKey
{
    private const int Window = 64 * 1024;

    public static string FromBytes(ReadOnlySpan<byte> data)
    {
        using var h = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        Span<byte> size = stackalloc byte[8];
        BitConverter.TryWriteBytes(size, (long)data.Length);
        h.AppendData(size);
        h.AppendData(data[..Math.Min(Window, data.Length)]);
        if (data.Length > Window)
        {
            h.AppendData(data[Math.Max(Window, data.Length - Window)..]);
        }

        Span<byte> hash = stackalloc byte[32];
        h.GetHashAndReset(hash);
        return Convert.ToHexStringLower(hash[..16]);
    }

    public static string FromFile(string path)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1, FileOptions.RandomAccess);
        var len = fs.Length;
        var head = new byte[(int)Math.Min(Window, len)];
        fs.ReadExactly(head);
        byte[] tail = [];
        if (len > Window)
        {
            var tailLen = (int)Math.Min(Window, len - Window);
            tail = new byte[tailLen];
            fs.Seek(len - tailLen, SeekOrigin.Begin);
            fs.ReadExactly(tail);
        }

        using var h = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        h.AppendData(BitConverter.GetBytes(len));
        h.AppendData(head);
        h.AppendData(tail);
        return Convert.ToHexStringLower(h.GetHashAndReset().AsSpan(0, 16));
    }
}
