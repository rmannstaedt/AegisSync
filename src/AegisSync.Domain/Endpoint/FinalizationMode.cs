namespace AegisSync.Domain;

// Defines the operating modes for finalization.
public enum FinalizationMode
{
    CreateNew,   // final destination must not exist
    Overwrite    // overwriting an existing destination is allowed
}
