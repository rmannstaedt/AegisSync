namespace AegisSync.Domain;

public enum VerificationMode
{
    ModifiedAndNewFilesOnly,    // default (SR-VERIFY-002)
    DeepVerifyAllFiles,
    None                        // non-default; must be explicitly selected (SR-VERIFY-005)
}
