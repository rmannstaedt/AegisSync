using System.Text;

namespace AegisSync.Infrastructure.Tests;

// Allocates an isolated filesystem root and disposes the fixture after the test.
internal sealed class TempDirectory : IDisposable
{
    public string Root { get; }

    public TempDirectory()
    {
        Root = System.IO.Path.Combine(
            System.IO.Path.GetTempPath(),
            "AegisSyncTests",
            System.IO.Path.GetRandomFileName());
        Directory.CreateDirectory(Root);
    }

    public string CreateFile(string relativePath, byte[]? content = null)
    {
        var fullPath = System.IO.Path.Combine(Root, relativePath);
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(fullPath)!);
        File.WriteAllBytes(fullPath, content ?? []);
        return fullPath;
    }

    public string CreateFile(string relativePath, string content)
        => CreateFile(relativePath, Encoding.UTF8.GetBytes(content));

    public string ManifestPath(string name = "manifest.jsonl")
        => System.IO.Path.Combine(Root, name);

    public void Dispose()
    {
        if (Directory.Exists(Root))
            Directory.Delete(Root, recursive: true);
    }
}
