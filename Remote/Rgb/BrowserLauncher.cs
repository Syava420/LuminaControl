using System;
using System.Diagnostics;
using System.IO;

namespace LuminaControl.Remote.Rgb;

/// <summary>
/// Открывает локальный веб-редактор подсветки в отдельном окне Chrome/Edge без вкладок.
/// </summary>
public static class BrowserLauncher
{
    private static readonly string[] AppBrowserCandidates =
    [
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), @"Google\Chrome\Application\chrome.exe"),
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), @"Google\Chrome\Application\chrome.exe"),
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), @"Microsoft\Edge\Application\msedge.exe"),
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), @"Microsoft\Edge\Application\msedge.exe")
    ];

    public static void OpenWebUi(string url)
    {
        foreach (string exe in AppBrowserCandidates)
        {
            if (!string.IsNullOrEmpty(exe) && File.Exists(exe))
            {
                try
                {
                    var psi = new ProcessStartInfo
                    {
                        FileName = exe,
                        Arguments = $"--app=\"{url}\" --window-size=1180,790",
                        UseShellExecute = false
                    };
                    Process.Start(psi);
                    return;
                }
                catch
                {
                    // Fall through to next browser or OS default handler.
                }
            }
        }

        Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
    }
}
