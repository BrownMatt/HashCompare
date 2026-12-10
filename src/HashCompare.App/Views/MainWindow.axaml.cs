using System.IO;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.VisualTree;
using HashCompare.App.ViewModels;
using HashCompare.Core;

namespace HashCompare.App.Views;

public partial class MainWindow : Window, IDialogs
{
    public MainWindow()
    {
        InitializeComponent();
        DataContext = new MainWindowViewModel(this);

        // Track the row under a right-click before the context menu opens (tunnel: fires
        // ahead of the DataGrid's own handlers).
        DgResults.AddHandler(PointerPressedEvent, DgResults_PointerPressed, RoutingStrategies.Tunnel);
    }

    private MainWindowViewModel Vm => (MainWindowViewModel)DataContext!;

    // ----- Row context menu -----

    /// <summary>The row under the cursor when the context menu opened; null = no row.</summary>
    private FileComparisonResult? _menuRow;

    private void DgResults_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(DgResults).Properties.IsRightButtonPressed)
            return;

        var row = (e.Source as Avalonia.Visual)?.FindAncestorOfType<DataGridRow>(includeSelf: true);
        _menuRow = row?.DataContext as FileComparisonResult;
        if (_menuRow != null)
            DgResults.SelectedItem = _menuRow;
    }

    private void RowMenu_Opening(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (_menuRow is not { } result)
        {
            // No row under the cursor (header, empty space): show no menu.
            e.Cancel = true;
            return;
        }

        // View and Delete apply only to single-file rows.
        var singleFile = result.Status is FileStatus.Missing or FileStatus.New;
        MenuView.IsVisible = singleFile;
        MenuDelete.IsVisible = singleFile;

        MenuHideFile.Header = $"File name '{EscapeMenuText(result.File)}'";

        var extension = Path.GetExtension(result.File);
        MenuHideExtension.IsVisible = !string.IsNullOrEmpty(extension);
        MenuHideExtension.Header = $"Extension '*{extension}'";

        MenuHideFolder.IsVisible = !string.IsNullOrEmpty(result.Folder);
        MenuHideFolder.Header = $"Folder '{EscapeMenuText(result.Folder)}'";
    }

    /// <summary>MenuItem treats '_' as an access-key marker, so file names need it doubled.</summary>
    private static string EscapeMenuText(string text) => text.Replace("_", "__");

    private void MenuView_Click(object? sender, RoutedEventArgs e)
    {
        if (_menuRow is { } row)
            Vm.ViewFileCommand.Execute(row);
    }

    private void MenuHideFile_Click(object? sender, RoutedEventArgs e)
    {
        if (_menuRow is { } row)
            Vm.HideFileNameCommand.Execute(row);
    }

    private void MenuHideExtension_Click(object? sender, RoutedEventArgs e)
    {
        if (_menuRow is { } row)
            Vm.HideExtensionCommand.Execute(row);
    }

    private void MenuHideFolder_Click(object? sender, RoutedEventArgs e)
    {
        if (_menuRow is { } row)
            Vm.HideFolderCommand.Execute(row);
    }

    private void MenuDelete_Click(object? sender, RoutedEventArgs e)
    {
        if (_menuRow is { } row)
            Vm.DeleteFileCommand.Execute(row);
    }

    public async Task<string?> PickFolderAsync(string title)
    {
        var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = title,
            AllowMultiple = false
        });

        return folders.Count > 0 ? folders[0].TryGetLocalPath() : null;
    }

    // ----- Phase 3 stubs: replaced with MessageDialog / ConfigWindow in Phase 4 -----

    public Task ShowInfoAsync(string title, string message) =>
        MessageDialog.Info(this, title, message);

    public Task ShowErrorAsync(string message) =>
        MessageDialog.Error(this, message);

    public Task<bool> ConfirmAsync(string title, string message) =>
        MessageDialog.Confirm(this, title, message);

    public async Task<bool> ShowConfigAsync(AppConfig config, string source, string destination)
    {
        var dialog = new ConfigWindow(source, destination, config);
        return await dialog.ShowDialog<bool?>(this) == true;
    }
}