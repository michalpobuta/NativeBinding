using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace NativeBinding.Tool.Android;

/// <summary>One dependency edge as declared by a POM or a Gradle module variant.</summary>
public sealed record MavenDep(string Group, string Artifact, string? Version, IReadOnlyList<string> Excludes, bool Strict = false)
{
    /// <summary>Versions or ranges the edge rejects (Gradle module metadata "rejects").</summary>
    public IReadOnlyList<string> Rejects { get; init; } = Array.Empty<string>();
}

/// <summary>A POM with its parent chain, properties and dependencyManagement (BOM imports included).</summary>
public sealed class Pom
{
    public string Group = "", Artifact = "", Version = "", Packaging = "jar";
    public bool PublishedWithGradleMetadata;
    public MavenRepository? Repo;
    public Pom? Parent;
    public readonly Dictionary<string, string> Props = new(StringComparer.Ordinal);
    public readonly Dictionary<string, string> Managed = new(StringComparer.Ordinal);
    XElement root = null!;
    XNamespace ns = XNamespace.None;

    public static Pom Load(IMavenSource src, string g, string a, string v, int depth = 0)
    {
        var (repo, text) = src.GetText(MavenRepository.RelPath(g, a, v, "pom"));
        if (text == null) throw new LookupException($"no POM for {g}:{a}:{v} in any repository");
        XDocument doc;
        try { doc = XDocument.Parse(Regex.Replace(text, @"^﻿", "")); }
        catch (Exception e) { throw new LookupException($"POM of {g}:{a}:{v} is not XML: {e.Message}"); }
        var p = new Pom { Repo = repo, root = doc.Root!, ns = doc.Root!.Name.Namespace };
        p.PublishedWithGradleMetadata = text.Contains("published-with-gradle-metadata", StringComparison.Ordinal);
        var pe = p.El(p.root, "parent");
        if (pe != null && depth < 20)
        {
            string? pg = p.Text(pe, "groupId"), pa = p.Text(pe, "artifactId"), pv = p.Text(pe, "version");
            MavenNames.Check(pg, pa, pv ?? "", $"the POM of {g}:{a}:{v} names a parent with an invalid coordinate");
            p.Parent = Load(src, pg!, pa!, pv!, depth + 1);
        }
        p.Group = p.Text(p.root, "groupId") ?? p.Parent?.Group ?? g;
        p.Artifact = p.Text(p.root, "artifactId") ?? a;
        p.Version = p.Text(p.root, "version") ?? p.Parent?.Version ?? v;
        p.Packaging = p.Text(p.root, "packaging") ?? "jar";
        if (p.Parent != null) foreach (var (k, val) in p.Parent.Props) p.Props[k] = val;
        var props = p.El(p.root, "properties");
        if (props != null) foreach (var e in props.Elements()) p.Props[e.Name.LocalName] = e.Value.Trim();
        p.Props["project.groupId"] = p.Group; p.Props["project.artifactId"] = p.Artifact; p.Props["project.version"] = p.Version;
        p.Props["pom.version"] = p.Version; p.Props["version"] = p.Version; p.Props["groupId"] = p.Group;
        p.Props["project.parent.version"] = p.Parent?.Version ?? p.Version;
        p.Props["project.parent.groupId"] = p.Parent?.Group ?? p.Group;
        if (p.Parent != null) foreach (var (k, val) in p.Parent.Managed) p.Managed[k] = val;
        var dm = p.El(p.root, "dependencyManagement");
        if (dm != null)
            foreach (var d in dm.Descendants(p.ns + "dependency"))
            {
                var dg = p.Interp(p.Text(d, "groupId")); var da = p.Interp(p.Text(d, "artifactId")); var dv = p.Interp(p.Text(d, "version"));
                if (dg == null || da == null) continue;
                if (p.Text(d, "scope") == "import" && p.Text(d, "type") == "pom" && dv != null)
                {
                    MavenNames.Check(dg, da, dv, $"the POM of {g}:{a}:{v} imports a BOM with an invalid coordinate");
                    try { foreach (var (k, val) in Load(src, dg, da, dv, depth + 1).Managed) p.Managed[k] = val; }
                    catch (InvalidMetadataException) { throw; }
                    catch (LookupException) { /* an unreadable BOM leaves its versions unmanaged; dependencies without a version are reported */ }
                    continue;
                }
                if (dv != null) p.Managed[$"{dg}:{da}"] = dv;
            }
        return p;
    }

    XElement? El(XElement parent, string name) => parent.Element(ns + name);
    string? Text(XElement parent, string name) => parent.Element(ns + name)?.Value.Trim();

    public string? Interp(string? s, int n = 0)
    {
        if (s == null) return null;
        var o = Regex.Replace(s.Trim(), @"\$\{([^}]+)\}", m => Props.TryGetValue(m.Groups[1].Value, out var v) ? v : m.Value);
        return o.Contains("${") && o != s && n < 10 ? Interp(o, n + 1) : o;
    }

    /// <summary>Runtime dependencies: scopes compile and runtime; test, provided, system and optional ones are not part
    /// of an app's runtime closure.</summary>
    public List<MavenDep> RuntimeDeps(string? module = null)
    {
        var list = new List<MavenDep>();
        var ds = El(root, "dependencies");
        if (ds == null) return list;
        foreach (var d in ds.Elements(ns + "dependency"))
        {
            var scope = Interp(Text(d, "scope")) ?? "compile";
            var optional = (Interp(Text(d, "optional")) ?? "false") == "true";
            if (scope is not ("compile" or "runtime") || optional) continue;
            var g = Interp(Text(d, "groupId")); var a = Interp(Text(d, "artifactId"));
            if (g == null || a == null) continue;
            var v = Interp(Text(d, "version"));
            if (v == null && Managed.TryGetValue($"{g}:{a}", out var mv)) v = mv;
            // names from downloaded metadata become cache paths and URLs: checked here (a version range is resolved
            // later, against maven-metadata.xml, and the version found is checked when it is used)
            MavenNames.Check(g, a, v == null || MavenVersion.IsRange(v) ? null : v, $"the POM of {module ?? $"{Group}:{Artifact}:{Version}"} lists a dependency with an invalid coordinate");
            var ex = d.Descendants(ns + "exclusion").Select(e => $"{Interp(Text(e, "groupId")) ?? "*"}:{Interp(Text(e, "artifactId")) ?? "*"}")
                .OrderBy(x => x, StringComparer.Ordinal).ToList();
            list.Add(new MavenDep(g, a, v, ex));
        }
        return list;
    }
}

public class LookupException(string message) : Exception(message);

/// <summary>Variant selection in Gradle module metadata (.module files).</summary>
public static class GradleModule
{
    /// <summary>
    /// The runtime variant an Android app consumes: usage java-runtime (or undeclared), category library (or undeclared),
    /// Kotlin platform androidJvm before jvm before undeclared, JVM environment android before standard-jvm before
    /// undeclared, Android build type release before undeclared before any other (debug): what a release build of an app
    /// consumes. A declared attribute with another value makes the variant incompatible (Gradle's rule: undeclared
    /// attributes are compatible). Two best variants with different attributes are ambiguous: Gradle fails, so does this
    /// (<paramref name="tie"/>); listing order never decides.
    /// </summary>
    public static JsonObject? PickVariant(JsonObject module, out string? tie)
    {
        tie = null;
        JsonObject? best = null; (int, int, int, int) bestScore = default;
        var tied = new List<JsonObject>();
        foreach (var v in module["variants"]?.AsArray() ?? new JsonArray())
        {
            if (v is not JsonObject vo) continue;
            var at = vo["attributes"] as JsonObject ?? new JsonObject();
            string? A(string k) => at[k]?.ToString();
            int us = A("org.gradle.usage") switch { "java-runtime" => 2, null => 1, _ => -1 };
            if (us < 0 || (A("org.gradle.category") ?? "library") != "library") continue;
            int ps = A("org.jetbrains.kotlin.platform.type") switch { "androidJvm" => 3, "jvm" => 2, null => 1, _ => -1 };
            int es = A("org.gradle.jvm.environment") switch { "android" => 3, "standard-jvm" => 2, null => 1, _ => -1 };
            int bs = A("com.android.build.api.attributes.BuildTypeAttr") switch { "release" => 2, null => 1, _ => 0 };
            if (ps < 0 || es < 0) continue;
            var score = (us, ps, es, bs);
            if (best == null || score.CompareTo(bestScore) > 0) { best = vo; bestScore = score; tied.Clear(); }
            else if (score.CompareTo(bestScore) == 0) tied.Add(vo);
        }
        if (best != null && tied.Count > 0)
        {
            string Attrs(JsonObject x) => (x["attributes"] as JsonObject)?.ToJsonString() ?? "{}";
            var others = tied.Where(t => Attrs(t) != Attrs(best)).ToList();
            if (others.Count > 0)
                tie = $"Gradle module metadata has {others.Count + 1} equally good runtime variants ({string.Join(", ", new[] { best }.Concat(others).Select(x => x["name"]?.ToString()))}); Gradle fails on such an ambiguity, so the module is not guessed";
        }
        return best;
    }

    public static JsonObject? PickVariant(JsonObject module) => PickVariant(module, out _);
}
