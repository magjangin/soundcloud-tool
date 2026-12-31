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
    private volatile bool _disposed;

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

    private CancellationTokenSource BeginOperation()
    {
        var previous = Interlocked.Exchange(ref _operationCts, null);
        SafeCancel(previous);

        var next = new CancellationTokenSource();
        Volatile.Write(ref _operationCts, next);
        if (_disposed)
        {
            SafeCancel(Interlocked.Exchange(ref _operationCts, null));
        }

        return next;
    }

    private void EndOperation(CancellationTokenSource cts)
    {
        Interlocked.CompareExchange(ref _operationCts, null, cts);
    }

    private static void SafeCancel(CancellationTokenSource? cts)
    {
        if (cts is null)
        {
            return;
        }

        try
        {
            if (!cts.IsCancellationRequested)
            {
                cts.Cancel();
            }
        }
        catch (ObjectDisposedException)
        {
        }
    }

    partial void OnTrackUrlChanged(string value)
    {
        if (_disposed)
        {
            return;
        }

        IsInfoLoaded = false;
        TrackInfo = null;
        SetArtworkImage(null);
    }

    private void SetArtworkImage(Bitmap? newBitmap)
    {
        if (_disposed && newBitmap is not null)
        {
            newBitmap.Dispose();
            return;
        }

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
        if (_disposed || IsDownloading || string.IsNullOrWhiteSpace(TrackUrl))
        {
            if (!_disposed && string.IsNullOrWhiteSpace(TrackUrl))
            {
                StatusMessage = "⚠️ 사운드클라우드 URL을 입력해 주세요.";
            }
            return;
        }

        using var cts = BeginOperation();
        var ct = cts.Token;
        try
        {
            IsDownloading = true;
            StatusMessage = "🔍 트랙 정보를 분석하는 중...";
            IsInfoLoaded = false;
            SetArtworkImage(null);

            var info = await _soundcloudService.GetInfoAsync(TrackUrl.Trim(), ct);
            if (_disposed)
            {
                return;
            }

            TrackInfo = info;

            if (!string.IsNullOrEmpty(info.ArtworkUrl))
            {
                try
                {
                    var bytes = await _soundcloudService.GetArtworkBytesAsync(info.ArtworkUrl, ct);
                    if (_disposed || ct.IsCancellationRequested)
                    {
                        return;
                    }

                    if (bytes is { Length: > 0 })
                    {
                        var bmp = await Task.Run(() =>
                        {
                            using var ms = new MemoryStream(bytes, writable: false);
                            return new Bitmap(ms);
                        }, ct);
                        if (_disposed || ct.IsCancellationRequested)
                        {
                            bmp.Dispose();
                            return;
                        }
                        SetArtworkImage(bmp);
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

            if (_disposed)
            {
                return;
            }

            IsInfoLoaded = true;
            StatusMessage = info.IsPlaylist
                ? $"💡 플레이리스트 분석 완료! ({info.TrackCount}곡) 아래 [일괄 다운로드 시작] 버튼을 누르세요."
                : "💡 트랙 분석 완료! 아래 [일괄 다운로드 시작] 버튼을 누르세요.";
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            if (!_disposed)
            {
                StatusMessage = "⏹ 분석 작업이 취소되었습니다.";
                IsInfoLoaded = false;
            }
        }
        catch (Exception ex)
        {
            if (!_disposed)
            {
                StatusMessage = $"❌ 분석 실패: {ErrorText.Of(ex)}";
                IsInfoLoaded = false;
            }
        }
        finally
        {
            EndOperation(cts);
            if (!_disposed)
            {
                IsDownloading = false;
            }
        }
    }

    [RelayCommand]
    private async Task StartBatchDownloadAsync()
    {
        if (_disposed || IsDownloading || string.IsNullOrWhiteSpace(TrackUrl))
        {
            if (!_disposed && string.IsNullOrWhiteSpace(TrackUrl))
            {
                StatusMessage = "⚠️ 사운드클라우드 URL을 입력해 주세요.";
            }
            return;
        }

        using var cts = BeginOperation();
        var ct = cts.Token;
        try
        {
            IsDownloading = true;
            ProgressValue = 0;

            var progress = new Progress<double>(p =>
            {
                if (!_disposed)
                {
                    ProgressValue = p * 100.0;
                }
            });
            var statusProgress = new Progress<string>(msg =>
            {
                if (!_disposed)
                {
                    StatusMessage = msg;
                }
            });

            await _soundcloudService.BatchDownloadAsync(
                TrackUrl.Trim(),
                SaveFolderPath,
                progress,
                statusProgress,
                ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            if (!_disposed)
            {
                StatusMessage = "⏹ 다운로드가 사용자에 의해 취소되었습니다.";
            }
        }
        catch (Exception ex)
        {
            if (!_disposed)
            {
                StatusMessage = $"❌ 일괄 다운로드 실패: {ErrorText.Of(ex)}";
            }
        }
        finally
        {
            EndOperation(cts);
            if (!_disposed)
            {
                IsDownloading = false;
            }
        }
    }

    [RelayCommand]
    private void Cancel()
    {
        var cts = Volatile.Read(ref _operationCts);
        if (!_disposed && cts is { IsCancellationRequested: false })
        {
            StatusMessage = "⏹ 작업을 취소하는 중...";
            SafeCancel(cts);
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
        var cts = Interlocked.Exchange(ref _operationCts, null);
        SafeCancel(cts);
        SetArtworkImage(null);
        _soundcloudService.Dispose();
    }
}
