namespace AegisSync.Infrastructure;

// Supplies the shared text encoding used to write inspectable artifacts.
internal static class Encodings
{
    // UTF-8 without a byte-order mark. JSONL files conventionally have no BOM,
    // and the default `Encoding.UTF8` emits one when the underlying stream is at position 0
    // (such as the first append to a freshly-created event log).
    public static readonly Encoding Utf8NoBom =
        new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
}
