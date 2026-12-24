using System;
using System.Collections.Generic;

namespace soundcloud_tool.Services;

/// <summary>조각 스트림(HLS) 재생 목록. 앞머리(init)와 조각을 순서대로 이어 붙이면 온전한 음원 파일이 된다.</summary>
public sealed record HlsPlaylist(Uri? Init, IReadOnlyList<Uri> Segments)
{
    /// <summary>
    /// m3u8 본문을 읽는다. 상대 주소는 <paramref name="source"/> 기준으로 푼다.
    /// 암호화된 목록은 풀지 않고 <see cref="NotSupportedException"/>을 던진다.
    /// </summary>
    public static HlsPlaylist Parse(string text, Uri source)
    {
        Uri? init = null;
        var segments = new List<Uri>();
        bool sawHeader = false;

        foreach (string raw in text.Split('\n'))
        {
            string line = raw.Trim();
            if (line.Length == 0)
            {
                continue;
            }

            if (line.StartsWith("#EXTM3U", StringComparison.Ordinal))
            {
                sawHeader = true;
            }
            else if (line.StartsWith("#EXT-X-KEY", StringComparison.Ordinal) && !line.Contains("METHOD=NONE", StringComparison.Ordinal))
            {
                throw new NotSupportedException("보호(암호화)된 음원이라 저장할 수 없습니다.");
            }
            else if (line.StartsWith("#EXT-X-MAP:", StringComparison.Ordinal))
            {
                init = new Uri(source, QuotedAttribute(line, "URI=")
                    ?? throw new FormatException("재생 목록의 앞머리 주소를 읽지 못했습니다."));
            }
            else if (line[0] != '#')
            {
                segments.Add(new Uri(source, line));
            }
        }

        if (!sawHeader || segments.Count == 0)
        {
            throw new FormatException("재생 목록에 음원 조각이 없습니다.");
        }

        return new HlsPlaylist(init, segments);
    }

    private static string? QuotedAttribute(string line, string name)
    {
        int start = line.IndexOf(name + '"', StringComparison.Ordinal);
        if (start < 0)
        {
            return null;
        }

        start += name.Length + 1;
        int end = line.IndexOf('"', start);
        return end < 0 ? null : line[start..end];
    }
}
