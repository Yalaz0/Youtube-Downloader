using Microsoft.Win32;
using System.Diagnostics;
using System.IO;
using System.Windows;

namespace FastLoad.App.Services;

public interface IDesktopServices
{
    string? GetClipboardText();
    string? ChooseFolder(string initialDirectory);
    void RevealFile(string path);
}

public sealed class DesktopServices : IDesktopServices
{
    public string? GetClipboardText() => Clipboard.ContainsText() ? Clipboard.GetText() : null;

    public string? ChooseFolder(string initialDirectory)
    {
        var dialog = new OpenFolderDialog { Title = "Choose where FastLoad saves videos", InitialDirectory = initialDirectory };
        return dialog.ShowDialog() == true ? dialog.FolderName : null;
    }

    public void RevealFile(string path)
    {
        var fullPath = Path.GetFullPath(path);
        if (!File.Exists(fullPath)) throw new FileNotFoundException("The completed file is no longer available.", fullPath);
        var startInfo = new ProcessStartInfo("explorer.exe") { UseShellExecute = false };
        startInfo.ArgumentList.Add($"/select,{fullPath}");
        Process.Start(startInfo);
    }
}
