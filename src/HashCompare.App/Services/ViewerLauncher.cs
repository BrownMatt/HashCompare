using System.Diagnostics;
using System.IO;
using HashCompare.Core;

namespace HashCompare.App.Services;

/// <summary>Opens a file for the row "View" action, per-OS.</summary>
public static class ViewerLauncher
{
    /// <summary>
    /// Opens the file with the configured viewer tool, or with the OS default application when no
    /// tool is configured. Returns false when a configured tool path does not exist.
    /// </summary>
    public static bool TryLaunch(AppConfig config, string file)
    {
        // 1. Configured tool with {file} token replacement.
        if (!string.IsNullOrWhiteSpace(config.ViewerToolPath))
        {
            if (!File.Exists(config.ViewerToolPath))
                return false;

            var template = string.IsNullOrWhiteSpace(config.ViewerToolArguments)
                ? "\"{file}\""
                : config.ViewerToolArguments;
            var args = template.Replace("{file}", file);
            Process.Start(new ProcessStartInfo(config.ViewerToolPath, args) { UseShellExecute = false });
            return true;
        }

        // 2. OS default application.
        if (OperatingSystem.IsWindows())
            Process.Start(new ProcessStartInfo(file) { UseShellExecute = true });
        else if (OperatingSystem.IsMacOS())
            Process.Start("open", $"\"{file}\"");
        else
            Process.Start("xdg-open", $"\"{file}\"");

        return true;
    }
}
