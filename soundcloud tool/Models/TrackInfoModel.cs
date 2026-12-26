using System;
using System.Globalization;

namespace soundcloud_tool.Models;

public sealed class TrackInfoModel
{
    public string Title { get; set; } = string.Empty;
    public string Artist { get; set; } = string.Empty;
    public TimeSpan? Duration { get; set; }
    public string ArtworkUrl { get; set; } = string.Empty;
    public string Url { get; set; } = string.Empty;
    public string Genre { get; set; } = string.Empty;
    public bool IsPlaylist { get; set; }
    public int TrackCount { get; set; }

    public string DurationFormatted => Duration is { } d
        ? (d.TotalHours >= 1
            ? d.ToString(@"hh\:mm\:ss", CultureInfo.InvariantCulture)
            : d.ToString(@"mm\:ss", CultureInfo.InvariantCulture))
        : "--:--";
}
