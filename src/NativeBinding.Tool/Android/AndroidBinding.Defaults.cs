using System.Text.Json.Nodes;

namespace NativeBinding.Tool.Android;

/// <summary>The binding's part for the shortened forms of Kotlin default arguments (<see cref="DefaultArgsOverloads"/>):
/// Additions/NBDefaults.g.cs, the R8 keep rules of the helpers it calls, its compile fallback and its report entries.</summary>
public sealed partial class AndroidBinding
{
    DefaultArgsOverloads.Result? defaults;
    bool defaultsWritten;
    string? defaultsOff;
    readonly HashSet<string> defaultSkips = new(StringComparer.Ordinal);
    readonly List<string> defaultDrops = new();
    List<(int start, int end, string signature)> defaultLines = new();

    /// <summary>After the first build that compiled: the overloads from the generated code. True when Additions changed
    /// (another build round is needed).</summary>
    bool DefaultsStep(JsonObject census)
    {
        if (defaultsWritten) return false;
        defaultsWritten = true;
        if (!o.Facades.Contains("defaults")) { defaultsOff = "the shape \"defaults\" is switched off (NativeBindingAndroidFacades)"; return false; }
        // a binder that records Kotlin default helpers itself (dotnet/android#13582, net12.0-android) generates these overloads:
        // ours would collide with its
        var apiXml = Path.Combine(Obj, "api.xml");
        if (System.IO.File.Exists(apiXml) && System.IO.File.ReadAllText(apiXml).Contains("kotlin-default-jni-signature", StringComparison.Ordinal))
        { defaultsOff = "the installed binder generates the shortened forms itself (api.xml carries kotlin-default-jni-signature)"; return false; }
        defaults = Regenerate(census);
        if (defaults.Overloads.Count == 0) return false;
        WriteDefaults();
        Say($"NativeBinding: {Id}: {defaults.Overloads.Count} shortened-form overloads for {defaults.Overloads.Select(x => x.Key).Distinct().Count()} members with default arguments");
        return true;
    }

    DefaultArgsOverloads.Result Regenerate(JsonObject census)
    {
        var supers = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var c in census["classes"]!.AsArray())
            supers[c!["jvm"]!.ToString()] = new[] { c["super"]?.ToString() }.Concat(c["interfaces"]!.AsArray().Select(i => i!.ToString())).Where(x => x != null).Select(x => x!).ToList();
        var src = Path.Combine(Obj, "generated", "src");
        // the superclass chain from class files: the bundled archives, the restored packages' archives, android.jar (a chain
        // that leaves them is unreadable, and its class gets no forms)
        var directSuper = census["classes"]!.AsArray().ToDictionary(c => c!["jvm"]!.ToString(), c => c!["super"]?.ToString(), StringComparer.Ordinal);
        var platformJar = o.PlatformJar ?? AndroidHost.PlatformJar(Environment.GetEnvironmentVariable("ANDROID_HOME") ?? Environment.GetEnvironmentVariable("ANDROID_SDK_ROOT"));
        var archives = bindItems.Select(i => i.file).Concat(PackageArchives(Path.Combine(Proj, "obj", "project.assets.json")));
        if (platformJar != null) archives = archives.Append(platformJar);
        using var cp = new JvmClassPath(archives.ToList());
        return DefaultArgsOverloads.Generate(DefaultArgsOverloads.Candidates(census), DefaultArgsOverloads.Parse(src), supers, defaultSkips,
            (owner, name, arity) => cp.Lookup(directSuper.GetValueOrDefault(owner), name, arity));
    }

    IEnumerable<DefaultArgsOverloads.Overload> LiveOverloads() =>
        defaults?.Overloads.Where(x => !defaultSkips.Contains(x.Signature)) ?? Enumerable.Empty<DefaultArgsOverloads.Overload>();

    void WriteDefaults()
    {
        var (text, lines) = DefaultArgsOverloads.Source(LiveOverloads());
        defaultLines = lines;
        Directory.CreateDirectory(Path.Combine(Proj, "Additions"));
        System.IO.File.WriteAllText(Path.Combine(Proj, "Additions", "NBDefaults.g.cs"), text);
    }

    string DefaultsKeepRules() => defaultsWritten ? DefaultArgsOverloads.KeepRules(LiveOverloads()) : "";

    /// <summary>A C# error in NBDefaults.g.cs drops the overload on that line.</summary>
    bool DefaultsFallback(int line, string code, string msg)
    {
        var hit = defaultLines.FirstOrDefault(x => line >= x.start && line <= x.end);
        if (hit.signature == null || !defaultSkips.Add(hit.signature)) return false;
        defaultDrops.Add($"{hit.signature}: {code}: {msg}");
        return true;
    }

    int DefaultsFormsFor(string key) => LiveOverloads().Count(x => x.Key == key);

    string DefaultsReason(string key, int forms)
    {
        var o = LiveOverloads().First(x => x.Key == key);
        var kept = string.Join(", ", LiveOverloads().Where(x => x.Key == key).Select(x => x.Kept));
        return $"default arguments: the full parameter list and {forms} shortened form{(forms > 1 ? "s" : "")} (keeping {kept} value parameter{(forms > 1 || o.Kept != 1 ? "s" : "")}), which call {(o.Helper == "<init>" ? "the synthetic constructor" : o.Helper)} through JNI";
    }

    string DefaultsWhyNot(string key, bool microsoftPackage)
    {
        if (microsoftPackage) return "";
        if (defaultsOff != null) return " (" + defaultsOff + ")";
        if (defaults == null) return "";
        if (defaults.Skipped.TryGetValue(key, out var why)) return " (" + why + ")";
        var dropped = defaults.Overloads.Where(x => x.Key == key && defaultSkips.Contains(x.Signature)).ToList();
        return dropped.Count > 0 ? " (dropped by the compile fallback: " + (defaultDrops.FirstOrDefault(d => d.StartsWith(dropped[0].Signature + ":", StringComparison.Ordinal)) ?? dropped[0].Signature) + ")" : "";
    }

    JsonObject DefaultsReport(bool microsoftPackage)
    {
        var live = LiveOverloads().ToList();
        var skipped = new SortedDictionary<string, int>(StringComparer.Ordinal);
        if (defaults != null)
            foreach (var why in defaults.Skipped.Values)
            {
                // the reason class: without the member-specific descriptor
                var k = System.Text.RegularExpressions.Regex.Replace(why, @"(\$default|<init>)\([^)]*\)\S*", "$1(…)");
                k = string.Join("; ", System.Text.RegularExpressions.Regex.Replace(k, @"form with \d+ parameters", "a form").Split("; ").Distinct(StringComparer.Ordinal));
                skipped[k] = skipped.GetValueOrDefault(k) + 1;
            }
        return new JsonObject
        {
            ["enabled"] = !microsoftPackage && defaultsOff == null && o.Facades.Contains("defaults"),
            ["off"] = defaultsOff,
            ["overloads"] = live.Count,
            ["members"] = live.Select(x => x.Key).Distinct().Count(),
            ["constructorOverloads"] = live.Count(x => x.Helper == "<init>"),
            ["helpersKept"] = live.Select(x => x.OwnerJvm + "#" + x.Helper + x.HelperDescriptor).Distinct().Count(),
            ["skippedByReason"] = new JsonObject(skipped.OrderByDescending(kv => kv.Value).ThenBy(kv => kv.Key, StringComparer.Ordinal)
                .Select(kv => KeyValuePair.Create(kv.Key, (JsonNode?)kv.Value))),
            ["compileFallbackDrops"] = new JsonArray(defaultDrops.Select(d => (JsonNode)d).ToArray()),
            // what the fail-closed rules of 2026-11-29 (review) left out
            ["superclassRule"] = new JsonObject
            {
                ["formsLeftOut"] = defaults?.SuperclassClashForms ?? 0,
                ["membersAffected"] = defaults?.SuperclassClashMembers.Count ?? 0,
                ["membersWithoutAnyForm"] = defaults?.SuperclassClashMembers.Count(k => !live.Any(x => x.Key == k)) ?? 0,
                ["unreadableSuperclassClasses"] = defaults?.UnreadableSuperclassClasses.Count ?? 0,
                ["unreadableSuperclassFormsLeftOut"] = defaults?.UnreadableSuperclassForms ?? 0,
                ["unreadableExamples"] = new JsonArray((defaults?.UnreadableSuperclassClasses ?? new SortedSet<string>()).Take(10).Select(x => (JsonNode)x).ToArray()),
            },
            ["innerClassConstructors"] = defaults?.Skipped.Values.Count(v => v.StartsWith("constructor of an inner class", StringComparison.Ordinal)) ?? 0,
            ["ambiguousNameArityMatches"] = defaults?.Skipped.Values.Count(v => v.StartsWith("the Kotlin function was matched by JVM name and arity", StringComparison.Ordinal)) ?? 0,
        };
    }
}
