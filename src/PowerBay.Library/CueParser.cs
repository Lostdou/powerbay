using System.Globalization;
using System.Text.RegularExpressions;

namespace PowerBay.Library;

public sealed record CueTrack(int Number, string? Title, string? Performer, long StartMs);
public sealed record CueFile(string AudioFileName, string? AlbumTitle, string? AlbumPerformer, IReadOnlyList<CueTrack> Tracks);

/// <summary>Parser mínimo de .cue: FILE / TRACK / TITLE / PERFORMER / INDEX 01 (75 frames por segundo).</summary>
public static partial class CueParser
{
    [GeneratedRegex(@"^\s*(\w+)\s+(?:""([^""]*)""|(\S+))(?:\s+(.*))?$")]
    private static partial Regex Line();

    public static IReadOnlyList<CueFile> Parse(string text)
    {
        var files = new List<CueFile>();
        string? albumTitle = null, albumPerformer = null, curFile = null;
        var tracks = new List<CueTrack>();
        int? num = null; string? tTitle = null, tPerf = null; long? start = null;

        void FlushTrack()
        {
            if (num is { } n && start is { } s) tracks.Add(new CueTrack(n, tTitle, tPerf ?? albumPerformer, s));
            num = null; tTitle = null; tPerf = null; start = null;
        }
        void FlushFile()
        {
            FlushTrack();
            if (curFile != null && tracks.Count > 0) files.Add(new CueFile(curFile, albumTitle, albumPerformer, tracks.ToList()));
            tracks.Clear();
        }

        foreach (var raw in text.Split('\n'))
        {
            var m = Line().Match(raw.TrimEnd('\r'));
            if (!m.Success) continue;
            var key = m.Groups[1].Value.ToUpperInvariant();
            var val = m.Groups[2].Success ? m.Groups[2].Value : m.Groups[3].Value;
            var rest = m.Groups[4].Value;
            switch (key)
            {
                case "FILE": FlushFile(); curFile = val; break;
                case "TRACK": FlushTrack(); num = int.TryParse(val, out var n) ? n : 0; break;
                case "TITLE": if (num is null) albumTitle = val; else tTitle = val; break;
                case "PERFORMER": if (num is null) albumPerformer = val; else tPerf = val; break;
                case "INDEX":
                    if (val == "01" && num is not null) start = ParseMsf(rest.Trim());
                    break;
            }
        }
        FlushFile();
        return files;
    }

    internal static long? ParseMsf(string s)
    {
        var p = s.Split(':');
        if (p.Length != 3 || !int.TryParse(p[0], NumberStyles.None, CultureInfo.InvariantCulture, out var mm)
            || !int.TryParse(p[1], NumberStyles.None, CultureInfo.InvariantCulture, out var ss)
            || !int.TryParse(p[2], NumberStyles.None, CultureInfo.InvariantCulture, out var ff)) return null;
        return (mm * 60L + ss) * 1000 + ff * 1000L / 75;
    }
}
