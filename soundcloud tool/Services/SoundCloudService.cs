using System;
using System.Buffers;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using SoundCloudExplode;
using SoundCloudExplode.Common;
using SoundCloudExplode.Playlists;
using SoundCloudExplode.Tracks;
using soundcloud_tool.Models;

namespace soundcloud_tool.Services;

public sealed class SoundCloudService : IDisposable
{
    private const int MaxPlaylistConcurrency = 4;
    private const int MaxCachedArtworks = 64;
    private const int SegmentAttempts = 3;

    private static readonly HttpClient SharedHttpClient = CreateSharedHttpClient();
    private static readonly SearchValues<char> InvalidFileNameChars = SearchValues.Create(Path.GetInvalidFileNameChars());
    private static readonly HashSet<string> ReservedWindowsNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL", "CONIN$", "CONOUT$",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9"
    };

    private readonly SoundCloudClient _soundcloud = new(SharedHttpClient);
    private readonly SemaphoreSlim _initLock = new(1, 1);
    private readonly object _cacheLock = new();
    private readonly ConcurrentDictionary<string, byte[]> _artworkCache = new(StringComparer.OrdinalIgnoreCase);

    private volatile bool _isInitialized;
    private volatile bool _disposed;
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

        ObjectDisposedException.ThrowIf(_disposed, this);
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
            if (!_disposed)
            {
                try
                {
                    _initLock.Release();
                }
                catch (ObjectDisposedException)
                {
                }
            }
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
                    statusProgress.Report($"[{doneOnError}/{total}] {item.Track.Title} 다운로드 실패 (건너뜀): {ErrorText.Of(ex)}");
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
            statusProgress.Report("✅ 아트워크, 메타데이터, 음원 다운로드 완료!");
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
        string artworkPath = $"{basePath}_artwork.jpg";
        string infoPath = $"{basePath}_info.txt";

        var artworkTask = SaveArtworkAsync(track, artworkPath, cancellationToken);
        var metadataTask = SaveMetadataAsync(track, infoPath, cancellationToken);
        var audioTask = DownloadAudioAtomicAsync(track, basePath, progress, cancellationToken);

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
                ? TimeSpan.FromMilliseconds(durationMs.Value).ToString(@"hh\:mm\:ss", CultureInfo.InvariantCulture)
                : "-";

            var sb = new StringBuilder(256);
            sb.AppendLine($"제목: {track.Title}");
            sb.AppendLine($"아티스트: {track.User?.Username}");
            sb.AppendLine($"장르: {track.Genre}");
            sb.AppendLine($"길이: {durationText}");
            sb.AppendLine($"게시일: {track.CreatedAt.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}");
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

    /// <summary>
    /// 음원을 임시 파일에 받은 뒤 제 이름으로 옮긴다. 파일이 만들어지지 않으면 성공으로 넘기지 않고 예외를 던진다.
    /// SoundCloud는 예전 곡 일부만 mp3 직접 주소를 주고, 나머지는 조각 스트림(HLS)만 준다. SoundCloudExplode의
    /// DownloadAsync는 직접 주소가 없으면 예외 없이 아무것도 저장하지 않으므로 이때는 조각을 직접 이어 받는다.
    /// </summary>
    private async Task DownloadAudioAtomicAsync(
        Track track,
        string basePath,
        IProgress<double>? progress,
        CancellationToken cancellationToken)
    {
        string tempAudioPath = $"{basePath}.{Guid.NewGuid():N}.part";
        try
        {
            string extension = ".mp3";
            await _soundcloud.DownloadAsync(track, tempAudioPath, progress, cancellationToken: cancellationToken)
                .ConfigureAwait(false);

            if (!HasContent(tempAudioPath))
            {
                extension = await DownloadHlsAsync(track, tempAudioPath, progress, cancellationToken).ConfigureAwait(false);
            }

            if (!HasContent(tempAudioPath))
            {
                throw new IOException("음원 파일이 만들어지지 않았습니다.");
            }

            File.Move(tempAudioPath, basePath + extension, overwrite: true);
        }
        catch
        {
            TryDeleteFile(tempAudioPath);
            throw;
        }
    }

    private static bool HasContent(string path) => new FileInfo(path) is { Exists: true, Length: > 0 };

    /// <summary>조각 스트림을 받아 한 파일로 잇고, 형식에 맞는 확장자를 돌려준다.</summary>
    private async Task<string> DownloadHlsAsync(
        Track track,
        string path,
        IProgress<double>? progress,
        CancellationToken cancellationToken)
    {
        var candidates = RankHlsTranscodings(track.Media?.Transcodings);
        if (candidates.Count == 0)
        {
            throw new InvalidOperationException("SoundCloud가 이 곡의 음원을 내려주지 않습니다(미리 듣기 전용이거나 지역·구독 제한).");
        }

        string? authorization = await GetTrackAuthorizationAsync(track.Id, cancellationToken).ConfigureAwait(false);
        Exception? lastError = null;

        foreach (var transcoding in candidates)
        {
            try
            {
                var playlistUri = await ResolveStreamAsync(transcoding.Url!, authorization, cancellationToken).ConfigureAwait(false);
                string text = await SharedHttpClient.GetStringAsync(playlistUri, cancellationToken).ConfigureAwait(false);
                await SaveSegmentsAsync(HlsPlaylist.Parse(text, playlistUri), path, progress, cancellationToken).ConfigureAwait(false);
                return IsMpeg(transcoding) ? ".mp3" : ".m4a";
            }
            catch (Exception ex) when (ex is HttpRequestException or FormatException or JsonException or NotSupportedException)
            {
                // 이 음질을 받지 못하면 다음 음질로 넘어간다.
                lastError = ex;
            }
        }

        throw new InvalidOperationException($"음원 스트림을 받지 못했습니다: {lastError?.Message}", lastError);
    }

    /// <summary>받을 수 있는 조각 스트림을 좋은 순서로 고른다: mp3 → 표준 음질 AAC → 낮은 음질 AAC. 미리 듣기 조각은 뺀다.</summary>
    internal static IReadOnlyList<Transcoding> RankHlsTranscodings(IEnumerable<Transcoding>? transcodings) =>
        (transcodings ?? [])
            .Where(t => t is { Url: not null, Snipped: false, Format.Protocol: "hls" }
                && (IsMpeg(t) || t.Format.MimeType?.StartsWith("audio/mp4", StringComparison.OrdinalIgnoreCase) == true))
            .OrderBy(t => IsMpeg(t) ? 0 : t.Quality == "sq" ? 1 : 2)
            .ToList();

    private static bool IsMpeg(Transcoding transcoding) =>
        string.Equals(transcoding.Format?.MimeType, "audio/mpeg", StringComparison.OrdinalIgnoreCase);

    private async Task<string?> GetTrackAuthorizationAsync(long trackId, CancellationToken cancellationToken)
    {
        try
        {
            string json = await SharedHttpClient.GetStringAsync(
                $"https://api-v2.soundcloud.com/tracks/{trackId}?client_id={_soundcloud.ClientId}", cancellationToken).ConfigureAwait(false);
            using var document = JsonDocument.Parse(json);
            return document.RootElement.TryGetProperty("track_authorization", out var value)
                && value.ValueKind == JsonValueKind.String
                ? value.GetString()
                : null;
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException)
        {
            return null;
        }
    }

    private async Task<Uri> ResolveStreamAsync(Uri transcodingUrl, string? authorization, CancellationToken cancellationToken)
    {
        string request = $"{transcodingUrl}{(transcodingUrl.Query.Length > 0 ? '&' : '?')}client_id={_soundcloud.ClientId}"
            + (authorization is null ? "" : $"&track_authorization={authorization}");
        string json = await SharedHttpClient.GetStringAsync(request, cancellationToken).ConfigureAwait(false);
        using var document = JsonDocument.Parse(json);
        return document.RootElement.TryGetProperty("url", out var url)
            && url.ValueKind == JsonValueKind.String
            && url.GetString() is { Length: > 0 } value
            && Uri.TryCreate(value, UriKind.Absolute, out var streamUri)
            ? streamUri
            : throw new FormatException("스트림 주소가 비어 있거나 올바르지 않습니다.");
    }

    private static async Task SaveSegmentsAsync(
        HlsPlaylist playlist,
        string path,
        IProgress<double>? progress,
        CancellationToken cancellationToken)
    {
        await using var output = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true);
        if (playlist.Init is not null)
        {
            await output.WriteAsync(await GetSegmentAsync(playlist.Init, cancellationToken).ConfigureAwait(false), cancellationToken)
                .ConfigureAwait(false);
        }

        for (int i = 0; i < playlist.Segments.Count; i++)
        {
            await output.WriteAsync(await GetSegmentAsync(playlist.Segments[i], cancellationToken).ConfigureAwait(false), cancellationToken)
                .ConfigureAwait(false);
            progress?.Report((double)(i + 1) / playlist.Segments.Count);
        }
    }

    private static async Task<byte[]> GetSegmentAsync(Uri uri, CancellationToken cancellationToken)
    {
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                return await SharedHttpClient.GetByteArrayAsync(uri, cancellationToken).ConfigureAwait(false);
            }
            catch (HttpRequestException) when (attempt < SegmentAttempts)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(400 * attempt), cancellationToken).ConfigureAwait(false);
            }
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

            var trimmed = buffer.TrimStart(' ').TrimEnd(". ");
            if (trimmed.IsEmpty)
            {
                return fallback;
            }

            string result = new string(trimmed);
            string baseName = result.Split('.', 2)[0].TrimEnd(' ');
            return ReservedWindowsNames.Contains(baseName) ? $"_{result}" : result;
        }
        finally
        {
            if (rented is not null)
            {
                ArrayPool<char>.Shared.Return(rented);
            }
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _initLock.Dispose();
    }

    private sealed class ThrottledProgress(IProgress<double> inner) : IProgress<double>
    {
        private readonly Lock _gate = new();
        private double _lastReported = -1.0;
        private long _lastReportedTicks;

        public void Report(double value)
        {
            if (double.IsNaN(value) || double.IsInfinity(value))
            {
                return;
            }

            double clamped = Math.Clamp(value, 0.0, 1.0);
            long now = Environment.TickCount64;
            lock (_gate)
            {
                if (clamped is > 0.0 and < 1.0 && _lastReported >= 0.0 &&
                    (clamped - _lastReported < 0.01 || now - _lastReportedTicks < 50))
                {
                    return;
                }

                _lastReported = clamped;
                _lastReportedTicks = now;
            }

            inner.Report(clamped);
        }
    }
}
