using System;
using System.Buffers;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using SoundCloudExplode;
using SoundCloudExplode.Common;
using SoundCloudExplode.Playlists;
using SoundCloudExplode.Tracks;
using soundcloud_tool.Models;

namespace soundcloud_tool.Services;

public sealed class SoundCloudService
{
    private const int MaxPlaylistConcurrency = 4;
    private const int MaxCachedArtworks = 64;

    private static readonly HttpClient SharedHttpClient = CreateSharedHttpClient();
    private static readonly SearchValues<char> InvalidFileNameChars = SearchValues.Create(Path.GetInvalidFileNameChars());
    private static readonly HashSet<string> ReservedWindowsNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9"
    };

    private readonly SoundCloudClient _soundcloud = new(SharedHttpClient);
    private readonly SemaphoreSlim _initLock = new(1, 1);
    private readonly object _cacheLock = new();
    private readonly ConcurrentDictionary<string, byte[]> _artworkCache = new(StringComparer.OrdinalIgnoreCase);

    private volatile bool _isInitialized;
    private ResolvedInfoCache? _resolvedCache;

    private sealed record ResolvedInfoCache(
        string Url,
        Kind Kind,
        Track? Track,
        Playlist? Playlist,
        bool IsPlaylistPopulated);

    private static HttpClient CreateSharedHttpClient()
    {
        var handler = new SocketsHttpHandler
        {
            PooledConnectionLifetime = TimeSpan.FromMinutes(10),
            AutomaticDecompression = DecompressionMethods.All,
            MaxConnectionsPerServer = 8
        };

        return new HttpClient(handler, disposeHandler: true)
        {
            Timeout = TimeSpan.FromMinutes(10)
        };
    }

    private async Task EnsureInitializedAsync(CancellationToken cancellationToken)
    {
        if (_isInitialized)
        {
            return;
        }

        await _initLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!_isInitialized)
            {
                await _soundcloud.InitializeAsync(cancellationToken).ConfigureAwait(false);
                _isInitialized = true;
            }
        }
        finally
        {
            _initLock.Release();
        }
    }

    public async Task<TrackInfoModel> GetInfoAsync(string url, CancellationToken cancellationToken = default)
    {
        url = url.Trim();
        if (string.IsNullOrEmpty(url))
        {
            throw new ArgumentException("사운드클라우드 URL이 비어 있습니다.", nameof(url));
        }

        await EnsureInitializedAsync(cancellationToken).ConfigureAwait(false);

        ResolvedInfoCache? cached;
        lock (_cacheLock)
        {
            cached = _resolvedCache?.Url == url ? _resolvedCache : null;
        }

        Kind kind;
        Track? track = null;
        Playlist? playlist = null;

        if (cached is not null)
        {
            kind = cached.Kind;
            track = cached.Track;
            playlist = cached.Playlist;
        }
        else
        {
            kind = await _soundcloud.GetUrlKindAsync(url, cancellationToken).ConfigureAwait(false);

            if (kind is Kind.Playlist or Kind.Album)
            {
                // 프리뷰 단계에서는 전체 트랙 배치를 불러오지 않아 불필요한 HTTP 왕복을 줄인다.
                playlist = await _soundcloud.Playlists.GetAsync(url, populateAllTracks: false, cancellationToken)
                    .ConfigureAwait(false);
                lock (_cacheLock)
                {
                    _resolvedCache = new ResolvedInfoCache(url, kind, null, playlist, IsPlaylistPopulated: false);
                }
            }
            else if (kind == Kind.Track)
            {
                track = await _soundcloud.Tracks.GetAsync(url, cancellationToken).ConfigureAwait(false)
                    ?? throw new InvalidOperationException("트랙 정보를 가져올 수 없습니다.");
                lock (_cacheLock)
                {
                    _resolvedCache = new ResolvedInfoCache(url, kind, track, null, IsPlaylistPopulated: false);
                }
            }
            else
            {
                throw new NotSupportedException($"지원하지 않는 SoundCloud 링크 유형입니다: {kind}");
            }
        }

        if (kind is Kind.Playlist or Kind.Album && playlist is not null)
        {
            int count = playlist.Tracks?.Count > 0
                ? playlist.Tracks.Count
                : (int)(playlist.TrackCount ?? 0);

            return new TrackInfoModel
            {
                Title = playlist.Title ?? "제목 없음",
                Artist = playlist.User?.Username ?? "알 수 없음",
                Duration = playlist.Duration > 0 ? TimeSpan.FromMilliseconds(playlist.Duration) : null,
                ArtworkUrl = ToHighResArtwork((playlist.ArtworkUrl ?? playlist.User?.AvatarUrl)?.ToString()),
                Url = url,
                Genre = playlist.Genre ?? string.Empty,
                IsPlaylist = true,
                TrackCount = count
            };
        }

        if (track is not null)
        {
            long? durationMs = track.FullDuration ?? track.Duration;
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

        throw new InvalidOperationException("트랙 정보를 가져올 수 없습니다.");
    }

    public async Task<byte[]?> GetArtworkBytesAsync(string artworkUrl, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(artworkUrl))
        {
            return null;
        }

        if (_artworkCache.TryGetValue(artworkUrl, out var cachedBytes))
        {
            return cachedBytes;
        }

        var bytes = await SharedHttpClient.GetByteArrayAsync(artworkUrl, cancellationToken).ConfigureAwait(false);
        if (bytes.Length > 0)
        {
            if (_artworkCache.Count >= MaxCachedArtworks)
            {
                _artworkCache.Clear();
            }

            _artworkCache.TryAdd(artworkUrl, bytes);
        }

        return bytes;
    }

    public async Task BatchDownloadAsync(
        string url,
        string outputFolder,
        IProgress<double> progress,
        IProgress<string> statusProgress,
        CancellationToken cancellationToken = default)
    {
        url = url.Trim();
        if (string.IsNullOrEmpty(url))
        {
            throw new ArgumentException("사운드클라우드 URL이 비어 있습니다.", nameof(url));
        }

        Directory.CreateDirectory(outputFolder);
        await EnsureInitializedAsync(cancellationToken).ConfigureAwait(false);

        ResolvedInfoCache? cached;
        lock (_cacheLock)
        {
            cached = _resolvedCache?.Url == url ? _resolvedCache : null;
        }

        Kind kind;
        if (cached is not null)
        {
            kind = cached.Kind;
        }
        else
        {
            statusProgress.Report("링크 정보를 조회하는 중...");
            kind = await _soundcloud.GetUrlKindAsync(url, cancellationToken).ConfigureAwait(false);
        }

        if (kind is Kind.Playlist or Kind.Album)
        {
            Playlist playlist;
            if (cached is { IsPlaylistPopulated: true, Playlist: not null })
            {
                playlist = cached.Playlist;
            }
            else
            {
                statusProgress.Report("플레이리스트 트랙 목록을 불러오는 중...");
                playlist = await _soundcloud.Playlists.GetAsync(url, populateAllTracks: true, cancellationToken)
                    .ConfigureAwait(false);
                lock (_cacheLock)
                {
                    _resolvedCache = new ResolvedInfoCache(url, kind, null, playlist, IsPlaylistPopulated: true);
                }
            }

            var tracks = playlist.Tracks ?? [];
            if (tracks.Count == 0)
            {
                statusProgress.Report("⚠️ 플레이리스트에서 트랙을 찾을 수 없습니다.");
                return;
            }

            string playlistFolder = Path.Combine(outputFolder, SanitizeFileName(playlist.Title, "Playlist"));
            Directory.CreateDirectory(playlistFolder);

            var workItems = BuildUniqueWorkItems(tracks);
            int total = workItems.Count;
            int completed = 0;
            int failed = 0;

            statusProgress.Report($"⚡ 플레이리스트 {total}곡 병렬 다운로드 시작 (동시 {MaxPlaylistConcurrency}곡)...");

            var parallelOptions = new ParallelOptions
            {
                MaxDegreeOfParallelism = MaxPlaylistConcurrency,
                CancellationToken = cancellationToken
            };

            await Parallel.ForEachAsync(workItems, parallelOptions, async (item, ct) =>
            {
                try
                {
                    await DownloadSingleTrackAsync(item.Track, playlistFolder, item.SafeBaseName, progress: null, ct)
                        .ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    Interlocked.Increment(ref failed);
                    int doneOnError = Interlocked.Increment(ref completed);
                    progress.Report((double)doneOnError / total);
                    statusProgress.Report($"[{doneOnError}/{total}] {item.Track.Title} 다운로드 실패 (건너뜀): {ex.Message}");
                    return;
                }

                int done = Interlocked.Increment(ref completed);
                progress.Report((double)done / total);
                statusProgress.Report($"[{done}/{total}] {item.Track.Title} 완료");
            }).ConfigureAwait(false);

            statusProgress.Report(failed == 0
                ? $"✅ 플레이리스트 전체({total}곡) 다운로드 완료!"
                : $"⚠️ 플레이리스트 다운로드 완료 ({total - failed}/{total}곡 성공, {failed}곡 실패)");
            return;
        }

        if (kind == Kind.Track)
        {
            Track track;
            if (cached?.Track is not null)
            {
                track = cached.Track;
            }
            else
            {
                statusProgress.Report("트랙 정보를 불러오는 중...");
                track = await _soundcloud.Tracks.GetAsync(url, cancellationToken).ConfigureAwait(false)
                    ?? throw new InvalidOperationException("트랙 정보를 가져올 수 없습니다.");
                lock (_cacheLock)
                {
                    _resolvedCache = new ResolvedInfoCache(url, kind, track, null, IsPlaylistPopulated: false);
                }
            }

            statusProgress.Report($"{track.Title} 다운로드 중...");
            var throttledProgress = new ThrottledProgress(progress);
            string safeBaseName = SanitizeFileName(track.Title, $"track_{track.Id}");
            await DownloadSingleTrackAsync(track, outputFolder, safeBaseName, throttledProgress, cancellationToken)
                .ConfigureAwait(false);

            progress.Report(1.0);
            statusProgress.Report("✅ 아트워크, 메타데이터, 음원(MP3) 다운로드 완료!");
            return;
        }

        throw new NotSupportedException($"지원하지 않는 SoundCloud 링크 유형입니다: {kind}");
    }

    private static List<(Track Track, string SafeBaseName)> BuildUniqueWorkItems(IReadOnlyList<Track> tracks)
    {
        var usedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var items = new List<(Track Track, string SafeBaseName)>(tracks.Count);

        foreach (var track in tracks)
        {
            string baseName = SanitizeFileName(track.Title, $"track_{track.Id}");
            if (!usedNames.Add(baseName))
            {
                string disambiguated = $"{baseName}_{track.Id}";
                int suffix = 2;
                while (!usedNames.Add(disambiguated))
                {
                    disambiguated = $"{baseName}_{track.Id}_{suffix++}";
                }

                baseName = disambiguated;
            }

            items.Add((track, baseName));
        }

        return items;
    }

    private async Task DownloadSingleTrackAsync(
        Track track,
        string outputFolder,
        string safeBaseName,
        IProgress<double>? progress,
        CancellationToken cancellationToken)
    {
        string basePath = Path.Combine(outputFolder, safeBaseName);
        string audioPath = $"{basePath}.mp3";
        string artworkPath = $"{basePath}_artwork.jpg";
        string infoPath = $"{basePath}_info.txt";

        var artworkTask = SaveArtworkAsync(track, artworkPath, cancellationToken);
        var metadataTask = SaveMetadataAsync(track, infoPath, cancellationToken);
        var audioTask = DownloadAudioAtomicAsync(track, audioPath, progress, cancellationToken);

        await Task.WhenAll(artworkTask, metadataTask, audioTask).ConfigureAwait(false);
    }

    private async Task SaveArtworkAsync(Track track, string artworkPath, CancellationToken cancellationToken)
    {
        try
        {
            string artworkUrl = ToHighResArtwork((track.ArtworkUrl ?? track.User?.AvatarUrl)?.ToString());
            if (string.IsNullOrEmpty(artworkUrl))
            {
                return;
            }

            var bytes = await GetArtworkBytesAsync(artworkUrl, cancellationToken).ConfigureAwait(false);
            if (bytes is { Length: > 0 })
            {
                await File.WriteAllBytesAsync(artworkPath, bytes, cancellationToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            // 아트워크 누락이 음원 다운로드를 중단시키지 않도록 무시한다.
        }
    }

    private static async Task SaveMetadataAsync(Track track, string infoPath, CancellationToken cancellationToken)
    {
        try
        {
            long? durationMs = track.FullDuration ?? track.Duration;
            string durationText = durationMs.HasValue
                ? TimeSpan.FromMilliseconds(durationMs.Value).ToString(@"hh\:mm\:ss")
                : "-";

            var sb = new StringBuilder(256);
            sb.AppendLine($"제목: {track.Title}");
            sb.AppendLine($"아티스트: {track.User?.Username}");
            sb.AppendLine($"장르: {track.Genre}");
            sb.AppendLine($"길이: {durationText}");
            sb.AppendLine($"게시일: {track.CreatedAt:yyyy-MM-dd}");
            sb.AppendLine($"URL: {track.PermalinkUrl}");
            sb.AppendLine(new string('-', 50));
            sb.AppendLine("설명:");
            sb.AppendLine(track.Description);

            await File.WriteAllTextAsync(infoPath, sb.ToString(), Encoding.UTF8, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            // 메타데이터 저장 실패가 음원 다운로드를 중단시키지 않도록 무시한다.
        }
    }

    private async Task DownloadAudioAtomicAsync(
        Track track,
        string audioPath,
        IProgress<double>? progress,
        CancellationToken cancellationToken)
    {
        string tempAudioPath = $"{audioPath}.{Guid.NewGuid():N}.part";
        try
        {
            await _soundcloud.DownloadAsync(track, tempAudioPath, progress, cancellationToken: cancellationToken)
                .ConfigureAwait(false);

            if (File.Exists(tempAudioPath))
            {
                File.Move(tempAudioPath, audioPath, overwrite: true);
            }
        }
        catch
        {
            TryDeleteFile(tempAudioPath);
            throw;
        }
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch
        {
        }
    }

    private static string ToHighResArtwork(string? artworkUrl)
    {
        if (string.IsNullOrWhiteSpace(artworkUrl))
        {
            return string.Empty;
        }

        int idx = artworkUrl.IndexOf("-large.", StringComparison.OrdinalIgnoreCase);
        if (idx < 0)
        {
            return artworkUrl;
        }

        return string.Concat(artworkUrl.AsSpan(0, idx), "-t500x500.", artworkUrl.AsSpan(idx + 7));
    }

    internal static string SanitizeFileName(string? fileName, string fallback = "untitled")
    {
        if (string.IsNullOrWhiteSpace(fileName))
        {
            return fallback;
        }

        var span = fileName.AsSpan();
        char[]? rented = span.Length <= 256 ? null : ArrayPool<char>.Shared.Rent(span.Length);
        Span<char> buffer = rented is null ? stackalloc char[span.Length] : rented.AsSpan(0, span.Length);

        try
        {
            span.CopyTo(buffer);

            int searchStart = 0;
            while (true)
            {
                int invalidIdx = buffer[searchStart..].IndexOfAny(InvalidFileNameChars);
                if (invalidIdx < 0)
                {
                    break;
                }

                int absoluteIdx = searchStart + invalidIdx;
                buffer[absoluteIdx] = '_';
                searchStart = absoluteIdx + 1;
            }

            var trimmed = buffer.TrimEnd(". ");
            if (trimmed.IsEmpty)
            {
                return fallback;
            }

            string result = new string(trimmed);
            return ReservedWindowsNames.Contains(result) ? $"_{result}" : result;
        }
        finally
        {
            if (rented is not null)
            {
                ArrayPool<char>.Shared.Return(rented);
            }
        }
    }

    private sealed class ThrottledProgress(IProgress<double> inner) : IProgress<double>
    {
        private readonly Lock _gate = new();
        private double _lastReported = -1.0;

        public void Report(double value)
        {
            if (double.IsNaN(value) || double.IsInfinity(value))
            {
                return;
            }

            double clamped = Math.Clamp(value, 0.0, 1.0);
            lock (_gate)
            {
                if (clamped < 1.0 && _lastReported >= 0.0 && clamped - _lastReported < 0.01)
                {
                    return;
                }

                _lastReported = clamped;
            }

            inner.Report(clamped);
        }
    }
}
