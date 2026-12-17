using System.Diagnostics;
using System.IO;
using AegisSync.Presentation;
using Microsoft.Win32;

namespace AegisSync.Presentation.Wpf.Services;

// Implements the presentation folder picker using the Windows dialog.
internal sealed class WpfFolderPicker : IFolderPicker
{
    public Task<string?> PickFolderAsync(string? title = null, string? initialPath = null)
    {
        var dialog = new OpenFolderDialog
        {
            Title = title ?? "Choose folder",
            Multiselect = false
        };
        if (!string.IsNullOrWhiteSpace(initialPath) && Directory.Exists(initialPath))
            dialog.InitialDirectory = initialPath;

        var owner = System.Windows.Application.Current?.MainWindow;
        var ok = owner is null ? dialog.ShowDialog() : dialog.ShowDialog(owner);
        return Task.FromResult(ok == true ? dialog.FolderName : null);
    }
}

// Gives the viewer a local, per-user report copy after the authorized download has completed.
internal sealed class WpfFileOpener : IFileOpener
{
    public async Task OpenDownloadedReportAsync(
        string fileName, Func<Stream, CancellationToken, Task> download, CancellationToken cancellationToken)
    {
        var directory = Directory.CreateTempSubdirectory("AegisSync-report-");
        var path = Path.Combine(directory.FullName, Path.GetFileName(fileName));
        try
        {
            await using (var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                4096, useAsync: true))
            {
                await download(stream, cancellationToken);
            }

            cancellationToken.ThrowIfCancellationRequested();
            using var viewer = Process.Start(new ProcessStartInfo { FileName = path, UseShellExecute = true });
        }
        catch
        {
            try
            {
                File.Delete(path);
                directory.Delete();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Preserve the download or launch error for the view model.
            }
            throw;
        }
    }

    public bool RevealInFolder(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;
        var select = File.Exists(path);
        if (!select && !Directory.Exists(path)) return false;
        using var explorer = Process.Start("explorer.exe", select ? $"/select,\"{path}\"" : $"\"{path}\"");
        return true;
    }
}
