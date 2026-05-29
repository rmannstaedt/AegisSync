namespace AegisSync.Presentation;

// Abstracts away the platform folder-picker dialog so wizard ViewModels stay testable.
// WPF provides Microsoft.Win32.OpenFolderDialog in net8.0+; tests supply a stub.
public interface IFolderPicker
{
    /// <summary>Prompt the user to pick a folder. Returns null if cancelled.</summary>
    Task<string?> PickFolderAsync(string? title = null, string? initialPath = null);
}

public interface IFileOpener
{
    /// <summary>Open a file with the OS-default handler.</summary>
    void OpenFile(string path);
    /// <summary>Reveal a file in its containing folder (Explorer on Windows).</summary>
    void RevealInFolder(string path);
}
