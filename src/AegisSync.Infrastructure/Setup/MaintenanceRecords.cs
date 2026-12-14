namespace AegisSync.Infrastructure;

// File.Exists and Directory.Exists can hide access failures. Only absence is benign during inspection.
internal static class MaintenanceRecords
{
    public static bool Exists(string path, bool directory = false)
    {
        try
        {
            var attributes = File.GetAttributes(path);
            if (attributes.HasFlag(FileAttributes.ReparsePoint) || attributes.HasFlag(FileAttributes.Directory) != directory)
                throw new InvalidDataException("Unexpected maintenance record type.");
            return true;
        }
        catch (FileNotFoundException) { return false; }
        catch (DirectoryNotFoundException) { return false; }
    }
}
