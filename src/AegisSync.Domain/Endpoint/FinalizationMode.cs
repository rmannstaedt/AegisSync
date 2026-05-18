namespace AegisSync.Domain;

public enum FinalizationMode
{
    CreateNew,   // final destination must not exist
    Overwrite    // overwriting an existing destination is allowed
}
