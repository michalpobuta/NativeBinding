using System.Text.RegularExpressions;

namespace NativeBinding.Tool.Android;

/// <summary>
/// Maven/Gradle version ordering (the subset Gradle documents: numeric parts compare numerically, qualifiers
/// dev &lt; alpha &lt; beta &lt; milestone &lt; rc &lt; snapshot &lt; release &lt; final/ga &lt; sp; a release sorts after its own
/// pre-releases) and version ranges ("[1.0,2.0)", "[2.10.0]").
/// </summary>
public static class MavenVersion
{
    static readonly Dictionary<string, int> Qualifiers = new(StringComparer.Ordinal)
    {
        ["dev"] = 0, ["alpha"] = 1, ["a"] = 1, ["beta"] = 2, ["b"] = 2, ["milestone"] = 3, ["m"] = 3, ["rc"] = 4, ["cr"] = 4,
        ["snapshot"] = 5, [""] = 6, ["final"] = 7, ["ga"] = 7, ["release"] = 7, ["sp"] = 8,
    };

    static List<(int kind, long num, int q, string text)> Key(string v)
    {
        var key = new List<(int, long, int, string)>();
        foreach (var part in Regex.Split(v, @"[.\-_+]"))
            foreach (Match m in Regex.Matches(part, @"\d+|[A-Za-z]+"))
            {
                var tok = m.Value;
                if (char.IsDigit(tok[0])) key.Add((2, long.TryParse(tok, out var n) ? n : long.MaxValue, 0, ""));
                else
                {
                    var t = tok.ToLowerInvariant();
                    key.Add((1, 0, Qualifiers.TryGetValue(t, out var q) ? q : -1, t));
                }
            }
        key.Add((1, 0, Qualifiers[""], ""));
        return key;
    }

    public static int Compare(string a, string b)
    {
        var ka = Key(a); var kb = Key(b);
        for (int i = 0; i < Math.Min(ka.Count, kb.Count); i++)
        {
            var c = ka[i].kind.CompareTo(kb[i].kind);
            if (c == 0) c = ka[i].num.CompareTo(kb[i].num);
            if (c == 0) c = ka[i].q.CompareTo(kb[i].q);
            if (c == 0) c = string.CompareOrdinal(ka[i].text, kb[i].text);
            if (c != 0) return c;
        }
        return ka.Count.CompareTo(kb.Count);
    }

    public static string Max(string a, string b) => Compare(a, b) >= 0 ? a : b;

    public static bool IsRange(string spec) => spec.StartsWith('[') || spec.StartsWith('(');

    /// <summary>Whether <paramref name="v"/> is in the range; a bare version is a soft requirement (always "in range").</summary>
    public static bool InRange(string v, string spec)
    {
        var m = Regex.Match(spec.Trim(), @"^([\[(])([^,]*)(,([^\])]*))?([\])])$");
        if (!m.Success) return v == spec;
        bool loInc = m.Groups[1].Value == "[", hiInc = m.Groups[5].Value == "]";
        var lo = m.Groups[2].Value.Trim();
        var hi = m.Groups[3].Success ? m.Groups[4].Value.Trim() : lo;   // "[2.10.0]" is exactly 2.10.0
        if (lo.Length > 0) { var c = Compare(v, lo); if (c < 0 || (c == 0 && !loInc)) return false; }
        if (hi.Length > 0) { var c = Compare(v, hi); if (c > 0 || (c == 0 && !hiInc)) return false; }
        return true;
    }

    /// <summary>"same", "newer", "older", with "-major" when the first component differs.</summary>
    public static string Relation(string offered, string wanted)
    {
        var c = Compare(offered, wanted);
        if (c == 0) return "same";
        var major = offered.Split('.')[0] != wanted.Split('.')[0];
        return (c > 0 ? "newer" : "older") + (major ? "-major" : "");
    }
}
