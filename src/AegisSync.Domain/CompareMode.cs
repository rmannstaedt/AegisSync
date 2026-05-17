namespace AegisSync.Domain;

// Fast: relative path + file size + modified timestamp.
// Checksum: relative path + file size + content checksum.
// There is deliberately no filesize-only mode (BR-COMPARE-002).
public enum CompareMode
{
    Fast,
    Checksum
}
