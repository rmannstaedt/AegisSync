using System.Security.Cryptography;
using System.Text;

namespace AegisSync.Application;

internal static class ArtifactRevision
{
    public static string Compute(string version, Action<BinaryWriter> write)
    {
        using var sha256 = SHA256.Create();
        using var stream = new CryptoStream(Stream.Null, sha256, CryptoStreamMode.Write);
        using (var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true))
        {
            writer.Write(version);
            write(writer);
        }
        stream.FlushFinalBlock();
        return Convert.ToHexString(sha256.Hash!);
    }
}
