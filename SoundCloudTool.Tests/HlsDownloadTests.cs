using SoundCloudExplode.Tracks;
using soundcloud_tool.Services;
using Xunit;

namespace SoundCloudTool.Tests;

public class HlsDownloadTests
{
    private static readonly Uri Source = new("https://cdn.test/a/playlist.m3u8?sig=1");

    [Fact]
    public void Parse_KeepsInitFirstAndSegmentOrder_AndResolvesRelativeUris()
    {
        var playlist = HlsPlaylist.Parse(
            "#EXTM3U\r\n#EXT-X-VERSION:7\r\n#EXT-X-MAP:URI=\"https://cdn.test/a/init.mp4?sig=2\"\r\n" +
            "#EXTINF:10.0,\r\nhttps://cdn.test/a/data000.m4s?sig=3\r\n#EXTINF:4.2,\r\ndata001.m4s?sig=4\r\n#EXT-X-ENDLIST\r\n", Source);

        Assert.Equal("https://cdn.test/a/init.mp4?sig=2", playlist.Init?.ToString());
        Assert.Equal(["https://cdn.test/a/data000.m4s?sig=3", "https://cdn.test/a/data001.m4s?sig=4"], playlist.Segments.Select(s => s.ToString()));
    }

    [Fact]
    public void Parse_RefusesEncryptedPlaylists()
    {
        const string text = "#EXTM3U\n#EXT-X-KEY:METHOD=SAMPLE-AES,URI=\"skd://x\"\n#EXTINF:1,\na.m4s\n";
        Assert.Throws<NotSupportedException>(() => HlsPlaylist.Parse(text, Source));
    }

    [Theory]
    [InlineData("")]
    [InlineData("#EXTM3U\n#EXT-X-ENDLIST\n")]
    [InlineData("<html>error</html>")]
    public void Parse_RejectsListsWithoutSegments(string text) =>
        Assert.Throws<FormatException>(() => HlsPlaylist.Parse(text, Source));

    [Fact]
    public void Rank_PrefersMp3ThenStandardAac_AndSkipsPreviewsAndUnknownFormats()
    {
        static Transcoding T(string preset, string mime, string quality, bool snipped = false, string protocol = "hls") => new()
        {
            Preset = preset,
            Url = new Uri("https://api.test/" + preset),
            Quality = quality,
            Snipped = snipped,
            Format = new Format { Protocol = protocol, MimeType = mime },
        };

        var ranked = SoundCloudService.RankHlsTranscodings(
        [
            T("abr", "audio/mpegurl", "sq"),
            T("aac_96k", "audio/mp4; codecs=\"mp4a.40.2\"", "lq"),
            T("aac_160k", "audio/mp4; codecs=\"mp4a.40.2\"", "sq"),
            T("preview", "audio/mpeg", "sq", snipped: true),
            T("direct", "audio/mpeg", "sq", protocol: "progressive"),
            T("mp3", "audio/mpeg", "sq"),
        ]);

        Assert.Equal(["mp3", "aac_160k", "aac_96k"], ranked.Select(t => t.Preset));
        Assert.Empty(SoundCloudService.RankHlsTranscodings(null));
    }

    [Theory]
    [InlineData("CON", "_CON")]
    [InlineData("con.mp3", "_con.mp3")]
    [InlineData("CONIN$", "_CONIN$")]
    [InlineData("conout$.txt", "_conout$.txt")]
    [InlineData("LPT9 . ", "_LPT9")]
    [InlineData("  track.name..  ", "track.name")]
    [InlineData("a/b\\c:d*e?f\"g<h>i|j", "a_b_c_d_e_f_g_h_i_j")]
    [InlineData(" . . ", "untitled")]
    public void SanitizeFileName_HandlesReservedNamesAndInvalidChars(string input, string expected)
    {
        Assert.Equal(expected, SoundCloudService.SanitizeFileName(input));
    }
}
