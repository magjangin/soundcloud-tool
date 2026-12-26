using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using soundcloud_tool.Models;
using soundcloud_tool.Services;

namespace soundcloud_tool.ViewModels;

public sealed partial class MainWindowViewModel : ObservableObject, IDisposable
{
    private readonly SoundCloudService _soundcloudService = new();
    private CancellationTokenSource? _operationCts;
    private bool _disposed;

    [ObservableProperty]
    private string _trackUrl = string.Empty;

    [ObservableProperty]
    private string _statusMessage = "사운드클라우드 트랙 또는 플레이리스트 주소를 입력하고 [분석하기] 버튼을 누르세요.";

    [ObservableProperty]
    private double _progressValue;

    [ObservableProperty]
    private bool _isDownloading;

    [ObservableProperty]
    private bool _isInfoLoaded;

    [ObservableProperty]
    private TrackInfoModel? _trackInfo;

    [ObservableProperty]
    private Bitmap? _artworkImage;

    [ObservableProperty]
    private string _saveFolderPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        "Downloads",
        "SoundCloud_Downloads");

    public MainWindowViewModel()
    {
        try
        {
            Directory.CreateDirectory(SaveFolderPath);
        }
        catch
        {
        }
    }

    private CancellationToken BeginOperation()
    {
        _operationCts?.Cancel();
        _operationCts?.Dispose();
        _operationCts = new CancellationTokenSource();
        return _operationCts.Token;
    }

    private void EndOperation()
    {
        _operationCts?.Dispose();
        _operationCts = null;
    }

    private void SetArtworkImage(Bitmap? newBitmap)
    {
        var previous = ArtworkImage;
        ArtworkImage = newBitmap;
        if (!ReferenceEquals(previous, newBitmap))
        {
            previous?.Dispose();
        }
    }

    [RelayCommand]
    private async Task FetchInfoAsync()
    {
        if (IsDownloading || string.IsNullOrWhiteSpace(TrackUrl))
        {
            if (string.IsNullOrWhiteSpace(TrackUrl))
            {
                StatusMessage = "⚠️ 사운드클라우드 URL을 입력해 주세요.";
            }
            return;
        }

        var ct = BeginOperation();
        try
        {
            IsDownloading = true;
            StatusMessage = "🔍 트랙 정보를 분석하는 중...";
            IsInfoLoaded = false;
            SetArtworkImage(null);

            var info = await _soundcloudService.GetInfoAsync(TrackUrl.Trim(), ct);
            TrackInfo = info;

            if (!string.IsNullOrEmpty(info.ArtworkUrl))
            {
                try
                {
                    var bytes = await _soundcloudService.GetArtworkBytesAsync(info.ArtworkUrl, ct);
                    if (bytes is { Length: > 0 })
                    {
                        using var ms = new MemoryStream(bytes, writable: false);
                        SetArtworkImage(new Bitmap(ms));
                    }
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    throw;
                }
                catch
                {
                }
            }

            IsInfoLoaded = true;
            StatusMessage = info.IsPlaylist
                ? $"💡 플레이리스트 분석 완료! ({info.TrackCount}곡) 아래 [일괄 다운로드 시작] 버튼을 누르세요."
                : "💡 트랙 분석 완료! 아래 [일괄 다운로드 시작] 버튼을 누르세요.";
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            StatusMessage = "⏹ 분석 작업이 취소되었습니다.";
            IsInfoLoaded = false;
        }
        catch (Exception ex)
        {
            StatusMessage = $"❌ 분석 실패: {ErrorText.Of(ex)}";
            IsInfoLoaded = false;
        }
        finally
        {
            IsDownloading = false;
            EndOperation();
        }
    }

    [RelayCommand]
    private async Task StartBatchDownloadAsync()
    {
        if (IsDownloading || string.IsNullOrWhiteSpace(TrackUrl))
        {
            if (string.IsNullOrWhiteSpace(TrackUrl))
            {
                StatusMessage = "⚠️ 사운드클라우드 URL을 입력해 주세요.";
            }
            return;
        }

        var ct = BeginOperation();
        try
        {
            IsDownloading = true;
            ProgressValue = 0;

            var progress = new Progress<double>(p => ProgressValue = p * 100.0);
            var statusProgress = new Progress<string>(msg => StatusMessage = msg);

            await _soundcloudService.BatchDownloadAsync(
                TrackUrl.Trim(),
                SaveFolderPath,
                progress,
                statusProgress,
                ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            StatusMessage = "⏹ 다운로드가 사용자에 의해 취소되었습니다.";
        }
        catch (Exception ex)
        {
            StatusMessage = $"❌ 일괄 다운로드 실패: {ErrorText.Of(ex)}";
        }
        finally
        {
            IsDownloading = false;
            EndOperation();
        }
    }

    [RelayCommand]
    private void Cancel()
    {
        if (_operationCts is { IsCancellationRequested: false } cts)
        {
            StatusMessage = "⏹ 작업을 취소하는 중...";
            cts.Cancel();
        }
    }

    [RelayCommand]
    private void OpenFolder()
    {
        try
        {
            Directory.CreateDirectory(SaveFolderPath);
            using var _ = Process.Start(new ProcessStartInfo
            {
                FileName = SaveFolderPath,
                UseShellExecute = true,
                Verb = "open"
            });
        }
        catch (Exception ex)
        {
            StatusMessage = $"폴더 열기 실패: {ex.Message}";
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _operationCts?.Cancel();
        _operationCts?.Dispose();
        _operationCts = null;
        SetArtworkImage(null);
        _soundcloudService.Dispose();
    }
}
