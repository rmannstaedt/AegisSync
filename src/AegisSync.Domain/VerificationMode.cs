namespace AegisSync.Domain;

// Defines the scope of checksum verification requested for a folder pair.
public enum VerificationMode
{
    ModifiedAndNewFilesOnly,    // default (SR-VERIFY-002)
    DeepVerifyAllFiles,
    None                        // non-default; must be explicitly selected (SR-VERIFY-005)
}
