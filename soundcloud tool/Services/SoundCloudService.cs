using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using SoundCloudExplode;
using SoundCloudExplode.Common;
using SoundCloudExplode.Tracks;
using soundcloud_tool.Models;

namespace soundcloud_tool.Services
{
    public class SoundCloudService
    {
        private readonly SoundCloudClient _soundcloud = new();
        private readonly HttpClient _httpClient = new();
        private bool _isInitialized = false;

        private async Task EnsureInitializedAsync()
        {
            if (!_isInitialized)
            {
                await _soundcloud.InitializeAsync();
                _isInitialized = true;
            }
        }

        public async Task<TrackInfoModel> GetInfoAsync(string url)
        {
            await EnsureInitializedAsync();
            var kind = await _soundcloud.GetUrlKindAsync(url);

            if (kind == Kind.Playlist || kind == Kind.Album)
            {
                var playlist = await _soundcloud.Playlists.GetAsync(url, true);
                return new TrackInfoModel
                {
                    Title = playlist.Title ?? "제목 없음",
                    Artist = playlist.User?.Username ?? "알 수 없음",
                    Duration = playlist.Duration > 0 ? TimeSpan.FromMilliseconds(playlist.Duration) : null,
                    ArtworkUrl = ToHighResArtwork((playlist.ArtworkUrl ?? playlist.User?.AvatarUrl)?.ToString()),
                    Url = url,
                    Genre = string.Empty,
                    IsPlaylist = true,
                    TrackCount = playlist.Tracks?.Count ?? (int)(playlist.TrackCount ?? 0)
                };
            }
            else
            {
                var track = await _soundcloud.Tracks.GetAsync(url)
                    ?? throw new Exception("트랙 정보를 가져올 수 없습니다.");

                var durationMs = track.FullDuration ?? track.Duration;
                return new TrackInfoModel
                {
                    Title = track.Title ?? "제목 없음",
                    Artist = track.User?.Username ?? "알 수 없음",
                    Duration = durationMs.HasValue ? TimeSpan.FromMilliseconds(durationMs.Value) : null,
                    ArtworkUrl = ToHighResArtwork((track.ArtworkUrl ?? track.User?.AvatarUrl)?.ToString()),
                    Url = url,
                    Genre = track.Genre ?? string.Empty,
                    IsPlaylist = false,
                    TrackCount = 1
                };
            }
        }

        public async Task BatchDownloadAsync(string url, string outputFolder, IProgress<double> progress, Action<string> statusCallback)
        {
            if (!Directory.Exists(outputFolder))
            {
                Directory.CreateDirectory(outputFolder);
            }

            await EnsureInitializedAsync();
            statusCallback("링크 정보를 조회하는 중...");
            var kind = await _soundcloud.GetUrlKindAsync(url);

            if (kind == Kind.Playlist || kind == Kind.Album)
            {
                var playlist = await _soundcloud.Playlists.GetAsync(url, true);
                var tracks = playlist.Tracks ?? new List<Track>();
                var playlistFolder = Path.Combine(outputFolder, SanitizeFileName(playlist.Title ?? "Playlist"));

                if (!Directory.Exists(playlistFolder))
                {
                    Directory.CreateDirectory(playlistFolder);
                }

                int total = tracks.Count;
                if (total == 0)
                {
                    statusCallback("⚠️ 플레이리스트에서 트랙을 찾을 수 없습니다.");
                    return;
                }

                for (int i = 0; i < total; i++)
                {
                    var track = tracks[i];
                    statusCallback($"[{i + 1}/{total}] {track.Title} 다운로드 중...");
                    try
                    {
                        await DownloadSingleTrackAsync(track, playlistFolder);
                    }
                    catch (Exception ex)
                    {
                        statusCallback($"[{i + 1}/{total}] {track.Title} 다운로드 실패 (건너뜀): {ex.Message}");
                    }
                    progress.Report((double)(i + 1) / total);
                }

                statusCallback($"✅ 플레이리스트 전체({total}곡) 다운로드 완료!");
            }
            else
            {
                var track = await _soundcloud.Tracks.GetAsync(url)
                    ?? throw new Exception("트랙 정보를 가져올 수 없습니다.");

                statusCallback($"{track.Title} 다운로드 중...");
                var trackProgress = new Progress<double>(p => progress.Report(p));
                await DownloadSingleTrackAsync(track, outputFolder, trackProgress);
                progress.Report(1.0);
                statusCallback("✅ 아트워크, 메타데이터, 음원(MP3) 다운로드 완료!");
            }
        }

        private async Task DownloadSingleTrackAsync(Track track, string outputFolder, IProgress<double>? progress = null)
        {
            var safeTitle = SanitizeFileName(track.Title ?? $"track_{track.Id}");
            string basePath = Path.Combine(outputFolder, safeTitle);
            string audioPath = $"{basePath}.mp3";
            string artworkPath = $"{basePath}_artwork.jpg";
            string infoPath = $"{basePath}_info.txt";

            try
            {
                var artworkUrl = ToHighResArtwork((track.ArtworkUrl ?? track.User?.AvatarUrl)?.ToString());
                if (!string.IsNullOrEmpty(artworkUrl))
                {
                    var bytes = await _httpClient.GetByteArrayAsync(artworkUrl);
                    await File.WriteAllBytesAsync(artworkPath, bytes);
                }
            }
            catch { }

            try
            {
                var sb = new StringBuilder();
                sb.AppendLine($"제목: {track.Title}");
                sb.AppendLine($"아티스트: {track.User?.Username}");
                sb.AppendLine($"장르: {track.Genre}");
                sb.AppendLine($"게시일: {track.CreatedAt:yyyy-MM-dd}");
                sb.AppendLine($"URL: {track.PermalinkUrl}");
                sb.AppendLine(new string('-', 50));
                sb.AppendLine("설명:");
                sb.AppendLine(track.Description);

                await File.WriteAllTextAsync(infoPath, sb.ToString(), Encoding.UTF8);
            }
            catch { }

            await _soundcloud.DownloadAsync(track, audioPath, progress);
        }

        private static string ToHighResArtwork(string? artworkUrl)
        {
            if (string.IsNullOrEmpty(artworkUrl))
            {
                return string.Empty;
            }

            return artworkUrl.Replace("-large.jpg", "-t500x500.jpg");
        }

        private static string SanitizeFileName(string fileName)
        {
            var invalidChars = Regex.Escape(new string(Path.GetInvalidFileNameChars()));
            var invalidRegStr = string.Format(@"([{0}]*\.+$)|([{0}])", invalidChars);
            return Regex.Replace(fileName, invalidRegStr, "_");
        }
    }
}
