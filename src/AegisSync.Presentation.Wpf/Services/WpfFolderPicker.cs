using System.Diagnostics;
using System.IO;
using AegisSync.Presentation;
using Microsoft.Win32;

namespace AegisSync.Presentation.Wpf.Services;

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

internal sealed class WpfFileOpener : IFileOpener
{
    public void OpenFile(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return;
        Process.Start(new ProcessStartInfo
        {
            FileName = path,
            UseShellExecute = true
        });
    }

    public void RevealInFolder(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return;
        if (File.Exists(path))
        {
            Process.Start("explorer.exe", $"/select,\"{path}\"");
        }
        else if (Directory.Exists(path))
        {
            Process.Start("explorer.exe", $"\"{path}\"");
        }
    }
}
