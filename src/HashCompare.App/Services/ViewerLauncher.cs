using System.Diagnostics;
using System.IO;
using HashCompare.Core;

namespace HashCompare.App.Services;

/// <summary>Opens a file for the row "View" action, per-OS.</summary>
public static class ViewerLauncher
{
    /// <summary>
    /// Opens the file with the configured viewer tool, else the configured diff tool, else the
    /// OS default application. Returns false when a configured viewer tool path does not exist.
    /// </summary>
    public static bool TryLaunch(AppConfig config, string file)
    {
        // 1. Configured viewer tool with {file} token replacement.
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

        // 2. Configured diff tool. The file goes to it alone; the {left}/{right} template does not apply.
        if (!string.IsNullOrWhiteSpace(config.DiffToolPath) && File.Exists(config.DiffToolPath))
        {
            Process.Start(new ProcessStartInfo(config.DiffToolPath, $"\"{file}\"") { UseShellExecute = false });
            return true;
        }

        // 3. OS default application.
        if (OperatingSystem.IsWindows())
            Process.Start(new ProcessStartInfo(file) { UseShellExecute = true });
        else if (OperatingSystem.IsMacOS())
            Process.Start("open", $"\"{file}\"");
        else
            Process.Start("xdg-open", $"\"{file}\"");

        return true;
    }
}
