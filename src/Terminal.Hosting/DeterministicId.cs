using System.Security.Cryptography;

namespace Terminal.Hosting;

/// <summary>Stable ids derived from their inputs, so a replayed message produces the same id and hits the same unique key.</summary>
public static class DeterministicId
{
    private const int GuidLength = 16;
    private const byte VersionByte = 6;
    private const byte VariantByte = 8;

    public static Guid From(Guid first, Guid second)
    {
        Span<byte> input = stackalloc byte[GuidLength * 2];
        first.TryWriteBytes(input, bigEndian: true, out _);
        second.TryWriteBytes(input[GuidLength..], bigEndian: true, out _);
        Span<byte> hash = stackalloc byte[SHA256.HashSizeInBytes];
        SHA256.HashData(input, hash);
        var bytes = hash[..GuidLength];
        // RFC 9562 version 8 ("custom"), variant 10.
        bytes[VersionByte] = (byte)((bytes[VersionByte] & 0x0F) | 0x80);
        bytes[VariantByte] = (byte)((bytes[VariantByte] & 0x3F) | 0x80);
        return new Guid(bytes, bigEndian: true);
    }
}
