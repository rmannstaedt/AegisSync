namespace AegisSync.Presentation;

// Abstracts away the platform folder-picker dialog so wizard ViewModels stay testable.
// WPF provides Microsoft.Win32.OpenFolderDialog in net8.0+; tests supply a stub.
public interface IFolderPicker
{
    /// <summary>Prompt the user to pick a folder. Returns null if cancelled.</summary>
    Task<string?> PickFolderAsync(string? title = null, string? initialPath = null);
}

// Gives report view models access to the desktop without using private service artifact paths.
public interface IFileOpener
{
    /// <summary>Write a local copy, then open it with the OS-default handler.</summary>
    Task OpenDownloadedReportAsync(
        string fileName, Func<Stream, CancellationToken, Task> download, CancellationToken cancellationToken);

    /// <summary>Open a folder or reveal a file. Returns false if the path is unavailable.</summary>
    bool RevealInFolder(string path);
}
