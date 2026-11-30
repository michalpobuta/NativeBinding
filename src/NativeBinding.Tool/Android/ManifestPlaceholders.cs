using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace NativeBinding.Tool.Android;

/// <summary>A bundled archive nbtool cannot read (not a zip, or an AndroidManifest.xml that is not well-formed XML):
/// NB2019, never an archive that silently reports nothing.</summary>
public sealed class BundledArchiveException(string coordinate, string file, string reason)
    : Exception($"the bundled {coordinate} ({file}) cannot be read: {reason}")
{
    public string Coordinate { get; } = coordinate;
    public string FileName { get; } = file;
    public string Reason { get; } = reason;
}

/// <summary>
/// Manifest placeholders (<c>${name}</c>) in the AndroidManifest.xml of bundled .aar files
/// (docs/research/android-manifest-placeholders.md, option D). The values come only from the app's own
/// <c>AndroidManifestPlaceholders</c> property, which the .NET for Android SDK passes to its manifest merger together with
/// the library manifests (measured: Auth0 4.3.1 builds with it). nbtool sees only the names that have a non-empty value
/// there (the targets strip the values before nbtool runs), checks that every placeholder of a bundled manifest is one of
/// them (<c>applicationId</c> is built in) and otherwise stops with NB2018 before the merger's late XAAMM0000.
/// </summary>
public static class ManifestPlaceholders
{
    /// <summary>Placeholders the manifest merger fills in by itself. Only applicationId is proven (fixtures r8bait and
    /// placeholder: the merged value is the app's ApplicationId); packageName stays a name the app must give.</summary>
    public static readonly IReadOnlySet<string> BuiltIn = new HashSet<string>(StringComparer.Ordinal) { "applicationId" };

    static readonly Regex Ref = new(@"\$\{([^{}]*)\}");

    public sealed record Use(string Name, string Location);

    static readonly XNamespace AndroidNs = "http://schemas.android.com/apk/res/android";
    static readonly string[] Components = { "activity", "activity-alias", "service", "receiver", "provider" };

    /// <summary>
    /// Every placeholder of a manifest with where it is used, sorted by name and location (ordinal). Names: every
    /// <c>${name}</c> of the raw text (a superset: nothing hides in a comment or a text node, which then reads "not in an
    /// attribute"); locations from the parsed document: "&lt;component&gt;, &lt;element&gt;@&lt;attribute&gt;", the component
    /// being the enclosing activity/service/receiver/provider with its android:name, else "application" or "manifest".
    /// </summary>
    public static List<Use> Scan(XDocument doc, string text)
    {
        var uses = new SortedSet<(string name, string loc)>();
        foreach (var el in doc.Descendants())
            foreach (var at in el.Attributes())
                foreach (Match m in Ref.Matches(at.Value))
                    uses.Add((m.Groups[1].Value, Location(el, at)));
        var named = uses.Select(u => u.name).ToHashSet(StringComparer.Ordinal);
        foreach (Match m in Ref.Matches(text))
            if (named.Add(m.Groups[1].Value)) uses.Add((m.Groups[1].Value, "not in an attribute"));
        return uses.OrderBy(u => u.name, StringComparer.Ordinal).ThenBy(u => u.loc, StringComparer.Ordinal).Select(u => new Use(u.name, u.loc)).ToList();
    }

    static string Location(XElement el, XAttribute at)
    {
        var comp = el.AncestorsAndSelf().FirstOrDefault(x => Components.Contains(x.Name.LocalName));
        var where = comp != null ? $"{comp.Name.LocalName} {comp.Attribute(AndroidNs + "name")?.Value ?? "?"}"
            : el.AncestorsAndSelf().Any(x => x.Name.LocalName == "application") ? "application" : "manifest";
        return $"{where}, {el.Name.LocalName}@{at.Name.LocalName}";
    }

    /// <summary>The reason text of a manifest that does not parse (the parser's message has line and position).</summary>
    public static string NotWellFormed(System.Xml.XmlException e) => "its AndroidManifest.xml is not well-formed XML (" + e.Message + ")";

    /// <summary>The names the app gives a value for, from <c>--manifest-placeholder-names</c>: ';'-separated, already
    /// reduced by the targets to the keys of the pairs of $(AndroidManifestPlaceholders) that have a non-empty value
    /// (split as the SDK splits it: on unescaped ';', then at the first '='). Names are compared ordinal, untrimmed.</summary>
    public static IReadOnlySet<string> SuppliedNames(string? names) =>
        (names ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries).ToHashSet(StringComparer.Ordinal);

    /// <summary>The placeholders of the given modules that are neither built in nor supplied, per module (ordinal order).</summary>
    public static List<(string module, List<Use> uses)> Missing(IEnumerable<(string module, List<Use> uses)> scans, IReadOnlySet<string> supplied) =>
        scans.Select(s => (s.module, uses: s.uses.Where(u => !BuiltIn.Contains(u.Name) && !supplied.Contains(u.Name)).ToList()))
            .Where(s => s.uses.Count > 0).OrderBy(s => s.module, StringComparer.Ordinal).ToList();

    /// <summary>NB2018's text (no ';': the build's error helper would turn it into ','). One message per declaration.</summary>
    public static string ErrorText(string id, List<(string module, List<Use> uses)> missing)
    {
        string Names(List<Use> uses) => string.Join(", ", uses.GroupBy(u => u.Name, StringComparer.Ordinal)
            .Select(g => $"{g.Key} ({string.Join(" and ", g.Select(u => u.Location))})"));
        var parts = missing.Select(m => $"{m.module} uses manifest placeholders that the app does not give a value for: {Names(m.uses)}.");
        var example = missing.SelectMany(m => m.uses.Select(u => u.Name)).Distinct(StringComparer.Ordinal).Take(2).Select(n => n + "=…");
        return $"{id}: {string.Join(" ", parts)} The Android manifest merger needs a value for each: set the property AndroidManifestPlaceholders " +
               $"in the app project to name=value pairs separated by semicolons (for example {string.Join(" and ", example)}). " +
               "The values are the library's configuration, described in its documentation. NativeBinding does not choose them.";
    }
}
