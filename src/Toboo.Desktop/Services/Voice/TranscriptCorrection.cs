using System.Text;
using System.Text.RegularExpressions;

namespace Toboo.Desktop.Services;

internal static class TranscriptCorrection
{
    internal static string? RestoreKnownReadingRequest(string text) =>
        string.Concat(text.Where(c => !char.IsWhiteSpace(c) && !char.IsPunctuation(c))) switch
    {
        "浪独幸运春雪" or "浪独庆元春雪" => "朗读《沁园春·雪》。",
        _ => null
    };

    public static string NormalizeTerms(string text)
    {
        text = text.Trim().Normalize(NormalizationForm.FormKC);
        foreach (var (pattern, replacement) in new[] {
            (@"\bdeep\s*seek\b", "DeepSeek"), (@"\bar\s*u\s*co\b", "ArUco"),
            (@"\besp\s*32\b", "ESP32"), (@"\bics\s*43432\b", "ICS43432"), (@"\bsg\s*90\b", "SG90") })
            text = Regex.Replace(text, pattern, replacement, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        return text;
    }

    // A small edit distance cannot distinguish a spelling fix from a changed instruction.
    private static readonly (string Source, string Target)[] KnownCorrections =
        [("心晴", "心情"), ("浪读", "朗读"), ("根随", "跟随"), ("跟水", "跟随"), ("唤新", "唤醒")];

    public static bool IsConservative(string original, string corrected)
    {
        if (string.IsNullOrWhiteSpace(corrected) || corrected.Length > 4000 ||
            corrected.Length > Math.Max(40, original.Length * 1.4) || corrected.Length < original.Length * 0.6) return false;
        // Keep question marks, signs, decimal separators, times, units and word boundaries significant.
        static string Compact(string text) => NormalizeTerms(text).TrimEnd('。', '!', '.')
            .Replace("《", "").Replace("》", "");
        var source = Compact(original);
        var target = Compact(corrected);
        if (target.Length == 0) return false;
        if (source == target) return true;
        return KnownCorrections.Any(pair => source.Replace(pair.Source, pair.Target, StringComparison.Ordinal) == target);
    }
}
