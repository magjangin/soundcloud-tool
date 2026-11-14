using System;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Threading.Tasks;
using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using soundcloud_tool.Models;
using soundcloud_tool.Services;

namespace soundcloud_tool.ViewModels
{
    public partial class MainWindowViewModel : ObservableObject
    {
        private readonly SoundCloudService _soundcloudService = new();
        private readonly HttpClient _httpClient = new();

        [ObservableProperty]
        private string _trackUrl = string.Empty;

        [ObservableProperty]
        private string _statusMessage = "사운드클라우드 트랙 또는 플레이리스트 주소를 입력하고 [분석하기] 버튼을 누르세요.";

        [ObservableProperty]
        private double _progressValue = 0;

        [ObservableProperty]
        private bool _isDownloading = false;

        [ObservableProperty]
        private bool _isInfoLoaded = false;

        [ObservableProperty]
        private TrackInfoModel? _trackInfo;

        [ObservableProperty]
        private Bitmap? _artworkImage;

        [ObservableProperty]
        private string _saveFolderPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads", "SoundCloud_Downloads");

        public MainWindowViewModel()
        {
            if (!Directory.Exists(SaveFolderPath))
            {
                try
                {
                    Directory.CreateDirectory(SaveFolderPath);
                }
                catch { }
            }
        }

        [RelayCommand]
        private async Task FetchInfoAsync()
        {
            if (string.IsNullOrWhiteSpace(TrackUrl))
            {
                StatusMessage = "⚠️ 사운드클라우드 URL을 입력해 주세요.";
                return;
            }

            try
            {
                IsDownloading = true;
                StatusMessage = "🔍 트랙 정보를 분석하는 중...";
                IsInfoLoaded = false;
                ArtworkImage = null;

                TrackInfo = await _soundcloudService.GetInfoAsync(TrackUrl.Trim());

                if (!string.IsNullOrEmpty(TrackInfo.ArtworkUrl))
                {
                    try
                    {
                        var bytes = await _httpClient.GetByteArrayAsync(TrackInfo.ArtworkUrl);
                        using var ms = new MemoryStream(bytes);
                        ArtworkImage = new Bitmap(ms);
                    }
                    catch { }
                }

                IsInfoLoaded = true;
                StatusMessage = TrackInfo.IsPlaylist
                    ? $"💡 플레이리스트 분석 완료! ({TrackInfo.TrackCount}곡) 아래 [일괄 다운로드 시작] 버튼을 누르세요."
                    : "💡 트랙 분석 완료! 아래 [일괄 다운로드 시작] 버튼을 누르세요.";
            }
            catch (Exception ex)
            {
                StatusMessage = $"❌ 분석 실패: {ex.Message}";
                IsInfoLoaded = false;
            }
            finally
            {
                IsDownloading = false;
            }
        }

        [RelayCommand]
        private async Task StartBatchDownloadAsync()
        {
            if (string.IsNullOrWhiteSpace(TrackUrl))
            {
                StatusMessage = "⚠️ 사운드클라우드 URL을 입력해 주세요.";
                return;
            }

            try
            {
                IsDownloading = true;
                ProgressValue = 0;

                var progress = new Progress<double>(p =>
                {
                    ProgressValue = p * 100;
                });

                await _soundcloudService.BatchDownloadAsync(
                    TrackUrl.Trim(),
                    SaveFolderPath,
                    progress,
                    msg => StatusMessage = msg
                );
            }
            catch (Exception ex)
            {
                StatusMessage = $"❌ 일괄 다운로드 실패: {ex.Message}";
            }
            finally
            {
                IsDownloading = false;
            }
        }

        [RelayCommand]
        private void OpenFolder()
        {
            try
            {
                if (!Directory.Exists(SaveFolderPath))
                {
                    Directory.CreateDirectory(SaveFolderPath);
                }
                Process.Start(new ProcessStartInfo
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
    }
}
