using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace PowerBay.Streaming;

/// <summary>
/// Elige entre los resultados de una búsqueda el que más se parece a la pista original. Reglas, de más a menos peso:
/// duración (descarta lo que difiere mucho), canal "Artista - Topic" (audio oficial de la discográfica), título y artista presentes,
/// y castigo a versiones que la pista original no es (en vivo, cover, remix, karaoke, acelerada, videoclip...).
/// </summary>
public static partial class StreamMatcher
{
    public const double MinScore = 45;

    private static readonly string[] Unwanted =
    [
        "live", "en vivo", "cover", "remix", "karaoke", "instrumental", "sped up", "slowed", "nightcore", "8d", "reverb", "mashup", "reaction",
        "tutorial", "full album", "acoustic", "acustico", "version", "edit", "bass boosted", "tiktok", "loop", "1 hour", "extended",
    ];
    private static readonly string[] Mild = ["official video", "music video", "videoclip", "video oficial", "lyric", "lyrics", "letra", "visualizer", "clip"];

    public static string Normalize(string s)
    {
        var d = s.Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(d.Length);
        foreach (var ch in d)
        {
            var cat = CharUnicodeInfo.GetUnicodeCategory(ch);
            if (cat == UnicodeCategory.NonSpacingMark) continue;
            sb.Append(char.IsLetterOrDigit(ch) ? char.ToLowerInvariant(ch) : ' ');
        }
        return Spaces().Replace(sb.ToString(), " ").Trim();
    }

    /// <summary>Quita "(feat. X)", "- Remastered 2011", etc. del título de referencia para comparar solo lo esencial.</summary>
    public static string CoreTitle(string title)
    {
        var t = Brackets().Replace(title, " ");
        t = Remaster().Replace(t, " ");
        return Normalize(t);
    }

    public static double Score(RemoteTrack t, Candidate c)
    {
        var tt = CoreTitle(t.Title);
        var ta = Normalize(t.PrimaryArtist);
        var ct = Normalize(c.Title);
        var cc = Normalize(c.Channel.Replace(" - Topic", "", StringComparison.OrdinalIgnoreCase));
        var topic = c.Channel.EndsWith(" - Topic", StringComparison.OrdinalIgnoreCase);

        double score = 0;
        if (t.DurationMs > 0 && c.DurationMs > 0)
        {
            var diff = Math.Abs(t.DurationMs - c.DurationMs);
            if (diff > Math.Max(6000, t.DurationMs * 0.05)) return double.NegativeInfinity;   // otra versión o un video con intro
            score += 30 - diff / 1000.0 * 4;
        }
        if (topic) score += 40;
        else if (c.Channel.Contains("vevo", StringComparison.OrdinalIgnoreCase)) score += 8;
        if (ta.Length > 0 && (cc.Contains(ta) || ta.Contains(cc) && cc.Length > 2)) score += 15;
        if (tt.Length > 0 && ContainsWords(ct, tt)) score += 25; else return double.NegativeInfinity;   // sin el título no es la canción
        var firstArtist = ta.Split(' ', 2)[0];
        if (ta.Length > 0 && (ContainsWords(ct, ta) || (firstArtist.Length > 2 && ct.Contains(firstArtist)) || topic)) score += 8;

        var original = $" {Normalize(t.Title)} {ta} ";
        foreach (var w in Unwanted)
            if (ContainsWords(ct, w) && !original.Contains($" {w} ")) score -= 35;
        foreach (var w in Mild)
            if (ContainsWords(ct, w) && !original.Contains($" {w} ")) score -= 6;
        return score;
    }

    /// <summary>El mejor candidato que supere <see cref="MinScore"/>, o null.</summary>
    public static Candidate? Best(RemoteTrack t, IEnumerable<Candidate> candidates)
    {
        Candidate? best = null; var bs = MinScore;
        foreach (var c in candidates)
        {
            var s = Score(t, c);
            if (s > bs) { bs = s; best = c; }
        }
        return best;
    }

    private static bool ContainsWords(string haystack, string needle)
    {
        if (needle.Length == 0) return true;
        var h = $" {haystack} ";
        return h.Contains($" {needle} ") || needle.Split(' ').All(w => h.Contains($" {w} "));
    }

    [GeneratedRegex(@"\s+")] private static partial Regex Spaces();
    [GeneratedRegex(@"[\(\[][^\)\]]*[\)\]]")] private static partial Regex Brackets();
    [GeneratedRegex(@"\s-\s.*(remaster|mono|stereo|version|edit|live).*$", RegexOptions.IgnoreCase)] private static partial Regex Remaster();
}
