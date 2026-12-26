using System;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using soundcloud_tool.ViewModels;

namespace soundcloud_tool;

public partial class MainWindow : Window
{
    private bool _isClosed;

    public MainWindow()
    {
        InitializeComponent();
        DataContext = new MainWindowViewModel();
    }

    private async void SelectFolder_Click(object? sender, RoutedEventArgs e)
    {
        try
        {
            var topLevel = GetTopLevel(this);
            if (topLevel is null)
            {
                return;
            }

            var folders = await topLevel.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
            {
                Title = "다운로드 저장 폴더 선택",
                AllowMultiple = false
            });

            if (_isClosed)
            {
                return;
            }

            if (folders.Count > 0 && DataContext is MainWindowViewModel vm)
            {
                var folder = folders[0];
                string? localPath = folder.TryGetLocalPath();
                if (!string.IsNullOrEmpty(localPath))
                {
                    vm.SaveFolderPath = localPath;
                }
                else if (folder.Path is { IsAbsoluteUri: true, IsFile: true } uri)
                {
                    vm.SaveFolderPath = uri.LocalPath;
                }
            }
        }
        catch (Exception ex)
        {
            if (!_isClosed && DataContext is MainWindowViewModel vm)
            {
                vm.StatusMessage = $"❌ 폴더 선택 실패: {ex.Message}";
            }
        }
    }

    protected override void OnClosed(EventArgs e)
    {
        _isClosed = true;
        if (DataContext is IDisposable disposable)
        {
            disposable.Dispose();
        }

        base.OnClosed(e);
    }
}
