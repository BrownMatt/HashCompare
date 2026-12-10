using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Data;
using WinForms = System.Windows.Forms;

namespace HashCompare;

/// <summary>
/// Interaction logic for MainWindow.xaml
/// </summary>
// ReSharper disable once UnusedMember.Global
public partial class MainWindow
{
    private readonly ObservableCollection<FileComparisonResult> _comparisonResults = [];
    private readonly ICollectionView _resultsView;
    private readonly AppConfig _config;

    /// <summary>Current folder/file text-filter predicates; null = no filter (match all).</summary>
    private Func<string, bool>? _folderFilter;
    private Func<string, bool>? _fileFilter;

    public MainWindow()
    {
        InitializeComponent();

        // Configure the collection view for filtering
        _resultsView = CollectionViewSource.GetDefaultView(_comparisonResults);
        _resultsView.Filter = FilterResults;
        DgResults.ItemsSource = _resultsView;

        // By default, "Identical" files are not shown
        ChkIdentical.IsChecked = false;

        _config = ConfigService.Load();
        RefreshSourceHistory();

        // Pre-fill the folders used in the most recent comparison.
        var lastUsed = _config.FolderSets.FirstOrDefault();
        if (lastUsed != null)
        {
            CmbSourceFolder.Text = lastUsed.Source;
            TxtDestFolder.Text = lastUsed.Destination;
        }
    }

    // ----- Folder selection -----

    private void btnSourceFolder_Click(object sender, RoutedEventArgs e)
    {
        using var dialog = new FolderBrowserDialog { Description = "Select source folder" };
        if (dialog.ShowDialog() == WinForms.DialogResult.OK)
            CmbSourceFolder.Text = dialog.SelectedPath;
    }

    private void btnDestFolder_Click(object sender, RoutedEventArgs e)
    {
        using var dialog = new FolderBrowserDialog { Description = "Select destination folder" };
        if (dialog.ShowDialog() == WinForms.DialogResult.OK)
            TxtDestFolder.Text = dialog.SelectedPath;
    }

    /// <summary>Swaps the source and destination folder paths.</summary>
    private void btnSwapFolders_Click(object sender, RoutedEventArgs e)
    {
        (CmbSourceFolder.Text, TxtDestFolder.Text) = (TxtDestFolder.Text, CmbSourceFolder.Text);
    }

    /// <summary>Picking a remembered source folder auto-fills its matching destination.</summary>
    private void CmbSourceFolder_SelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        if (CmbSourceFolder.SelectedItem is not string source)
            return;

        var match = _config.FolderSets.FirstOrDefault(fs =>
            string.Equals(fs.Source, source, StringComparison.OrdinalIgnoreCase));
        if (match != null)
            TxtDestFolder.Text = match.Destination;
    }

    private void RefreshSourceHistory()
    {
        var current = CmbSourceFolder.Text;
        CmbSourceFolder.ItemsSource = _config.FolderSets
            .Select(fs => fs.Source)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        CmbSourceFolder.Text = current;
    }

    // ----- Configuration dialog -----

    private void btnConfig_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new ConfigWindow(CmbSourceFolder.Text, TxtDestFolder.Text, _config) { Owner = this };
        if (dialog.ShowDialog() == true)
            ConfigService.Save(_config);
    }

    // ----- Comparison -----

    private async void btnCompare_Click(object sender, RoutedEventArgs e)
    {
        var source = CmbSourceFolder.Text;
        var destination = TxtDestFolder.Text;

        if (string.IsNullOrWhiteSpace(source) || string.IsNullOrWhiteSpace(destination))
        {
            System.Windows.MessageBox.Show("Please select both source and destination folders.",
                "Missing Folders", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        if (!Directory.Exists(source) || !Directory.Exists(destination))
        {
            System.Windows.MessageBox.Show("Source and destination folders must both exist.",
                "Invalid Folders", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        // Remember this pairing before comparing.
        ConfigService.RememberFolderSet(_config, source, destination);
        ConfigService.Save(_config);
        RefreshSourceHistory();

        // Snapshot exclude rules so the background thread doesn't touch UI/config state.
        var folderPatterns = WildcardMatcher.CompileFolderPatterns(_config.ExcludeFolders);
        var filePatterns = WildcardMatcher.Compile(WildcardMatcher.ExpandFileExcludes(_config.ExcludeFiles));

        SetBusy(true);
        var progress = new Progress<(int done, int total)>(p =>
        {
            CompareProgress.Maximum = Math.Max(1, p.total);
            CompareProgress.Value = p.done;
            TxtProgress.Text = $"{p.done} / {p.total}";
        });

        try
        {
            var results = await Task.Run(
                () => BuildComparison(source, destination, folderPatterns, filePatterns, progress));

            _comparisonResults.Clear();
            foreach (var result in results)
                _comparisonResults.Add(result);
            _resultsView.Refresh();
            UpdateStatusCounts();
        }
        catch (Exception ex)
        {
            ShowError(ex);
        }
        finally
        {
            SetBusy(false);
        }
    }

    /// <summary>
    /// Runs on a background thread: enumerates and hashes files, reporting progress, and returns the
    /// rows to display. Must not touch UI or shared mutable state.
    /// </summary>
    private static List<FileComparisonResult> BuildComparison(
        string sourceDir,
        string destDir,
        WildcardMatcher.FolderPatternSet folderPatterns,
        IReadOnlyList<System.Text.RegularExpressions.Regex> filePatterns,
        IProgress<(int done, int total)> progress)
    {
        bool IsExcluded(string relativePath)
        {
            if (WildcardMatcher.IsMatch(filePatterns, Path.GetFileName(relativePath)))
                return true;

            var dir = Path.GetDirectoryName(relativePath);
            return !string.IsNullOrEmpty(dir) && WildcardMatcher.IsFolderExcluded(folderPatterns, dir);
        }

        var sourceFiles = Directory.GetFiles(sourceDir, "*", SearchOption.AllDirectories)
            .Select(f => f[sourceDir.Length..].TrimStart('\\', '/'))
            .Where(rel => !IsExcluded(rel))
            .ToList();

        var destFiles = Directory.GetFiles(destDir, "*", SearchOption.AllDirectories)
            .Select(f => f[destDir.Length..].TrimStart('\\', '/'))
            .Where(rel => !IsExcluded(rel))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var sourceFileSet = new HashSet<string>(sourceFiles, StringComparer.OrdinalIgnoreCase);
        var results = new List<FileComparisonResult>(sourceFiles.Count + destFiles.Count);

        var total = sourceFiles.Count + destFiles.Count;
        var done = 0;
        var step = Math.Max(1, total / 100); // throttle progress updates to ~1% increments

        void Report()
        {
            done++;
            if (done % step == 0 || done == total)
                progress.Report((done, total));
        }

        // Source-side pass: classify each source file against its destination counterpart.
        foreach (var relativePath in sourceFiles)
        {
            var sourcePath = Path.Combine(sourceDir, relativePath);
            var destPath = Path.Combine(destDir, relativePath);
            var destExists = destFiles.Contains(relativePath);

            string status;
            if (!destExists)
                status = "Missing";
            else
                status = CalculateSha256(sourcePath) == CalculateSha256(destPath) ? "Identical" : "Different";

            results.Add(new FileComparisonResult
            {
                RelativePath = relativePath,
                SourceFullPath = sourcePath,
                DestFullPath = destPath,
                Status = status
            });

            Report();
        }

        // Destination-only files are "New".
        foreach (var relativePath in destFiles)
        {
            if (sourceFileSet.Contains(relativePath))
            {
                Report();
                continue;
            }

            results.Add(new FileComparisonResult
            {
                RelativePath = relativePath,
                SourceFullPath = Path.Combine(sourceDir, relativePath),
                DestFullPath = Path.Combine(destDir, relativePath),
                Status = "New"
            });

            Report();
        }

        return results;
    }

    /// <summary>Toggles the progress UI and disables interaction while a comparison runs.</summary>
    private void SetBusy(bool busy)
    {
        BtnCompare.IsEnabled = !busy;
        BtnConfig.IsEnabled = !busy;
        BtnSourceFolder.IsEnabled = !busy;
        BtnDestFolder.IsEnabled = !busy;
        CmbSourceFolder.IsEnabled = !busy;

        var visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        CompareProgress.Visibility = visibility;
        TxtProgress.Visibility = visibility;

        if (busy)
        {
            CompareProgress.Value = 0;
            TxtProgress.Text = string.Empty;
        }
    }

    private static string CalculateSha256(string filePath)
    {
        using var sha256 = SHA256.Create();
        using var stream = File.OpenRead(filePath);
        var hash = sha256.ComputeHash(stream);
        return Convert.ToHexString(hash);
    }

    // ----- Row actions -----

    private void CopyToDest_Click(object sender, RoutedEventArgs e)
    {
        if (GetResult(sender) is not { } result)
            return;

        try
        {
            CopyOver(result.SourceFullPath, result.DestFullPath);
            result.Status = "Identical";
            _resultsView.Refresh();
            UpdateStatusCounts();
        }
        catch (Exception ex)
        {
            ShowError(ex);
        }
    }

    private void ReplaceDest_Click(object sender, RoutedEventArgs e)
    {
        if (GetResult(sender) is not { } result)
            return;

        try
        {
            CopyOver(result.SourceFullPath, result.DestFullPath);
            result.Status = "Identical";
            _resultsView.Refresh();
            UpdateStatusCounts();
        }
        catch (Exception ex)
        {
            ShowError(ex);
        }
    }

    private void RemoveFromDest_Click(object sender, RoutedEventArgs e)
    {
        if (GetResult(sender) is not { } result)
            return;

        if (System.Windows.MessageBox.Show($"Delete from destination?\n\n{result.DestFullPath}",
                "Confirm Delete", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
            return;

        try
        {
            File.Delete(result.DestFullPath);
            _comparisonResults.Remove(result);
            UpdateStatusCounts();
        }
        catch (Exception ex)
        {
            ShowError(ex);
        }
    }

    private void CompareFiles_Click(object sender, RoutedEventArgs e)
    {
        if (GetResult(sender) is not { } result)
            return;

        if (!TryLaunchDiff(_config, result.SourceFullPath, result.DestFullPath))
        {
            System.Windows.MessageBox.Show(
                "No diff tool was found. Configure one under Config, or install WinMerge or VS Code.\n\n" +
                $"Source: {result.SourceFullPath}\nDestination: {result.DestFullPath}",
                "Compare", MessageBoxButton.OK, MessageBoxImage.Information);
        }
    }

    // ----- Row context menu -----

    /// <summary>The row under the cursor when the context menu opened.</summary>
    private FileComparisonResult? _menuRow;

    private void DgResults_ContextMenuOpening(object sender, System.Windows.Controls.ContextMenuEventArgs e)
    {
        var row = FindRow(e.OriginalSource as DependencyObject);
        if (row?.Item is not FileComparisonResult result)
        {
            // No row under the cursor (header, empty space): show no menu.
            e.Handled = true;
            return;
        }

        row.IsSelected = true;
        _menuRow = result;

        // View and Delete apply only to single-file rows.
        var singleFile = result.Status is "Missing" or "New";
        MenuView.Visibility = singleFile ? Visibility.Visible : Visibility.Collapsed;
        MenuDelete.Visibility = MenuView.Visibility;

        MenuHideFile.Header = $"File name '{EscapeMenuText(result.File)}'";

        var extension = Path.GetExtension(result.File);
        MenuHideExtension.Visibility = string.IsNullOrEmpty(extension) ? Visibility.Collapsed : Visibility.Visible;
        MenuHideExtension.Header = $"Extension '*{extension}'";

        MenuHideFolder.Visibility = string.IsNullOrEmpty(result.Folder) ? Visibility.Collapsed : Visibility.Visible;
        MenuHideFolder.Header = $"Folder '{EscapeMenuText(result.Folder)}'";
    }

    /// <summary>Walks up from the right-click source to the containing DataGrid row, if any.</summary>
    private static System.Windows.Controls.DataGridRow? FindRow(DependencyObject? source)
    {
        while (source != null)
        {
            if (source is System.Windows.Controls.DataGridRow row)
                return row;

            // Visual tree for visuals; logical tree for content elements such as Run.
            source = source is System.Windows.Media.Visual or System.Windows.Media.Media3D.Visual3D
                ? System.Windows.Media.VisualTreeHelper.GetParent(source)
                : LogicalTreeHelper.GetParent(source);
        }

        return null;
    }

    /// <summary>MenuItem treats '_' as an access-key marker, so file names need it doubled.</summary>
    private static string EscapeMenuText(string text) => text.Replace("_", "__");

    /// <summary>Opens the single existing copy with the configured viewer, else the diff tool, else the Windows default app.</summary>
    private void ViewFile_Click(object sender, RoutedEventArgs e)
    {
        if (_menuRow is not { } result)
            return;

        var file = result.Status == "New" ? result.DestFullPath : result.SourceFullPath;
        try
        {
            if (!string.IsNullOrWhiteSpace(_config.ViewerToolPath))
            {
                if (!File.Exists(_config.ViewerToolPath))
                {
                    System.Windows.MessageBox.Show(
                        $"The viewer tool was not found:\n{_config.ViewerToolPath}\n\nFix the path under Config.",
                        "View", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }

                var template = string.IsNullOrWhiteSpace(_config.ViewerToolArguments)
                    ? "\"{file}\""
                    : _config.ViewerToolArguments;
                var args = template.Replace("{file}", file);
                Process.Start(new ProcessStartInfo(_config.ViewerToolPath, args) { UseShellExecute = false });
            }
            else if (!string.IsNullOrWhiteSpace(_config.DiffToolPath) && File.Exists(_config.DiffToolPath))
            {
                // The file goes to the diff tool alone; the {left}/{right} argument template does not apply.
                Process.Start(new ProcessStartInfo(_config.DiffToolPath, $"\"{file}\"") { UseShellExecute = false });
            }
            else
            {
                Process.Start(new ProcessStartInfo(file) { UseShellExecute = true });
            }
        }
        catch (Exception ex)
        {
            ShowError(ex);
        }
    }

    private void HideFileName_Click(object sender, RoutedEventArgs e)
    {
        if (_menuRow is { } result)
            AppendFileExclude(result.File);
    }

    private void HideExtension_Click(object sender, RoutedEventArgs e)
    {
        if (_menuRow is not { } result)
            return;

        var extension = Path.GetExtension(result.File);
        if (!string.IsNullOrEmpty(extension))
            AppendFileExclude("*" + extension);
    }

    private void HideFolder_Click(object sender, RoutedEventArgs e)
    {
        if (_menuRow is not { } result || string.IsNullOrEmpty(result.Folder))
            return;

        _config.ExcludeFolders = WildcardMatcher.Append(_config.ExcludeFolders, [result.Folder]);
        ConfigService.Save(_config);
        RemoveExcludedRows();
    }

    private void AppendFileExclude(string pattern)
    {
        _config.ExcludeFiles = WildcardMatcher.Append(_config.ExcludeFiles, [pattern]);
        ConfigService.Save(_config);
        RemoveExcludedRows();
    }

    /// <summary>
    /// Removes rows that the current exclude rules match, with the same compiled patterns the next
    /// comparison will use, so the grid and the next run agree.
    /// </summary>
    private void RemoveExcludedRows()
    {
        var folderPatterns = WildcardMatcher.CompileFolderPatterns(_config.ExcludeFolders);
        var filePatterns = WildcardMatcher.Compile(WildcardMatcher.ExpandFileExcludes(_config.ExcludeFiles));

        var matches = _comparisonResults
            .Where(r => WildcardMatcher.IsMatch(filePatterns, r.File)
                        || WildcardMatcher.IsFolderExcluded(folderPatterns, r.Folder))
            .ToList();

        foreach (var match in matches)
            _comparisonResults.Remove(match);

        UpdateStatusCounts();
    }

    /// <summary>Deletes the single existing copy of a Missing (source) or New (destination) file.</summary>
    private void DeleteFile_Click(object sender, RoutedEventArgs e)
    {
        if (_menuRow is not { } result || result.Status is not ("Missing" or "New"))
            return;

        var (path, side) = result.Status == "New"
            ? (result.DestFullPath, "destination")
            : (result.SourceFullPath, "source");

        if (System.Windows.MessageBox.Show($"Delete this {side} file?\n\n{path}",
                "Confirm Delete", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
            return;

        try
        {
            File.Delete(path);
            _comparisonResults.Remove(result);
            UpdateStatusCounts();
        }
        catch (Exception ex)
        {
            ShowError(ex);
        }
    }

    private static void CopyOver(string source, string destination)
    {
        var dir = Path.GetDirectoryName(destination);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);
        File.Copy(source, destination, overwrite: true);
    }

    /// <summary>
    /// Launches an external diff tool. Prefers the one configured in <see cref="AppConfig"/>, then
    /// falls back to auto-detecting WinMerge and finally VS Code.
    /// </summary>
    private static bool TryLaunchDiff(AppConfig config, string left, string right)
    {
        // 1. Configured tool.
        if (!string.IsNullOrWhiteSpace(config.DiffToolPath) && File.Exists(config.DiffToolPath))
        {
            var template = string.IsNullOrWhiteSpace(config.DiffToolArguments)
                ? "\"{left}\" \"{right}\""
                : config.DiffToolArguments;
            var args = template.Replace("{left}", left).Replace("{right}", right);
            Process.Start(new ProcessStartInfo(config.DiffToolPath, args) { UseShellExecute = false });
            return true;
        }

        // 2. Auto-detect WinMerge.
        foreach (var winMerge in new[]
                 {
                     @"C:\Program Files\WinMerge\WinMergeU.exe",
                     @"C:\Program Files (x86)\WinMerge\WinMergeU.exe"
                 })
        {
            if (File.Exists(winMerge))
            {
                Process.Start(new ProcessStartInfo(winMerge, $"\"{left}\" \"{right}\"") { UseShellExecute = false });
                return true;
            }
        }

        // 3. Fall back to VS Code on PATH.
        try
        {
            Process.Start(new ProcessStartInfo("code", $"--diff \"{left}\" \"{right}\"") { UseShellExecute = true });
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static FileComparisonResult? GetResult(object sender) =>
        (sender as FrameworkElement)?.DataContext as FileComparisonResult;

    private static void ShowError(Exception ex) =>
        System.Windows.MessageBox.Show($"Error: {ex.Message}", "Error",
            MessageBoxButton.OK, MessageBoxImage.Error);

    // ----- Filtering -----

    private bool FilterResults(object item)
    {
        if (item is FileComparisonResult result)
        {
            var statusVisible = result.Status switch
            {
                "Identical" => ChkIdentical.IsChecked ?? false,
                "Different" => ChkDifferent.IsChecked ?? true,
                "Missing" => ChkMissing.IsChecked ?? true,
                "New" => ChkNew.IsChecked ?? true,
                _ => true
            };

            return statusVisible
                   && (_folderFilter?.Invoke(result.Folder) ?? true)
                   && (_fileFilter?.Invoke(result.File) ?? true);
        }
        return true;
    }

    private void FilterCheckBox_Changed(object sender, RoutedEventArgs e)
    {
        // ReSharper disable once ConditionalAccessQualifierIsNonNullableAccordingToAPIContract
        _resultsView?.Refresh();
    }

    /// <summary>Clears the folder text filter and returns focus to its box.</summary>
    private void ClearFolderFilter_Click(object sender, RoutedEventArgs e)
    {
        TxtFolderFilter.Clear();
        TxtFolderFilter.Focus();
    }

    /// <summary>Clears the file text filter and returns focus to its box.</summary>
    private void ClearFileFilter_Click(object sender, RoutedEventArgs e)
    {
        TxtFileFilter.Clear();
        TxtFileFilter.Focus();
    }

    /// <summary>Rebuilds the folder/file text-filter predicates and reapplies the view filter.</summary>
    private void TextFilter_Changed(object sender, System.Windows.Controls.TextChangedEventArgs e)
    {
        _folderFilter = BuildTextFilter(TxtFolderFilter.Text);
        _fileFilter = BuildTextFilter(TxtFileFilter.Text);
        // ReSharper disable once ConditionalAccessQualifierIsNonNullableAccordingToAPIContract
        _resultsView?.Refresh();
    }

    /// <summary>
    /// Builds a match predicate from filter text: plain text matches as a case-insensitive
    /// substring; text containing * or ? is treated as a wildcard pattern instead.
    /// Returns null (match all) for empty text.
    /// </summary>
    private static Func<string, bool>? BuildTextFilter(string text)
    {
        text = text.Trim();
        if (text.Length == 0)
            return null;

        if (text.Contains('*') || text.Contains('?'))
        {
            var patterns = WildcardMatcher.Compile(text);
            return value => WildcardMatcher.IsMatch(patterns, value);
        }

        return value => value.Contains(text, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Refreshes the per-status totals shown above each filter checkbox. Counts reflect all
    /// comparison results regardless of the active filter, so hiding a status doesn't zero it out.
    /// </summary>
    private void UpdateStatusCounts()
    {
        var counts = _comparisonResults
            .GroupBy(r => r.Status)
            .ToDictionary(g => g.Key, g => g.Count());

        int Count(string status) => counts.TryGetValue(status, out var n) ? n : 0;

        TxtCountIdentical.Text = Count("Identical").ToString();
        TxtCountDifferent.Text = Count("Different").ToString();
        TxtCountMissing.Text = Count("Missing").ToString();
        TxtCountNew.Text = Count("New").ToString();
    }
}
