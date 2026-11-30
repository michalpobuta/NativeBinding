using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace NativeBinding.Tool.Build;

/// <summary>
/// &lt;Module&gt;.cenums.json: the values of the C enum constants (NS_ENUM, NS_CLOSED_ENUM, NS_OPTIONS) a clang module declares,
/// read by ApiReader (the generator then binds such an enum by its raw values, docs/research/hardening-ios-generator.md,
/// R2.1). Neither swift-api-digester nor the symbol graph carries them, so clang evaluates them: a translation unit imports
/// the module and defines one enumerator per constant (`nb_3 = (long long)(OKColorBlue)`); clang's JSON AST dump of that
/// one declaration holds each value as the compiler computed it, implicit values included.
/// The file holds only constant names and integers (no paths), in ordinal order, so it is deterministic. Fail closed per
/// enum: when the whole module does not evaluate, each enum is tried alone, and an enum clang cannot evaluate is left out
/// (the generator falls back to its case-by-case conversion for that enum).
/// Based on the generator agent's proposal (pipeline-cenums-proposal.cs).
/// </summary>
public sealed partial class Pipeline
{
    /// <summary>C enums the module itself declares (USR c:@E@Name, not external) with their constant names, from the digester dump.</summary>
    internal static SortedDictionary<string, List<string>> CEnumConstants(string digesterJson)
    {
        var enums = new SortedDictionary<string, List<string>>(StringComparer.Ordinal);
        void Walk(JsonNode? n)
        {
            if (n == null) return;
            var usr = n["usr"]?.GetValue<string>() ?? "";
            if (n["kind"]?.GetValue<string>() == "TypeDecl" && n["declKind"]?.GetValue<string>() == "Enum"
                && usr.StartsWith("c:@E@", StringComparison.Ordinal) && n["isExternal"]?.GetValue<bool>() != true)
            {
                var consts = (n["children"]?.AsArray() ?? new JsonArray())
                    .Where(c => c?["declKind"]?.GetValue<string>() == "EnumElement")
                    .Select(c => c!["usr"]?.GetValue<string>() ?? "")
                    .Where(u => u.StartsWith(usr + "@", StringComparison.Ordinal))
                    .Select(u => u[(u.LastIndexOf('@') + 1)..])
                    .Where(c => c.Length > 0).Distinct().ToList();
                if (consts.Count > 0) enums[usr] = consts;
            }
            foreach (var c in n["children"]?.AsArray() ?? new JsonArray()) Walk(c);
        }
        Walk(JsonNode.Parse(digesterJson)?["ABIRoot"]);
        return enums;
    }

    /// <summary>The translation unit that makes clang compute the constants' values.</summary>
    internal static string CEnumTranslationUnit(string module, IReadOnlyList<string> consts)
    {
        var tu = new StringBuilder();
        tu.Append("@import ").Append(module).Append(";\nenum nb_enum_values : long long {\n");
        for (int i = 0; i < consts.Count; i++) tu.Append("    nb_").Append(i).Append(" = (long long)(").Append(consts[i]).Append("),\n");
        tu.Append("};\n");
        return tu.ToString();
    }

    /// <summary>
    /// Values of <paramref name="consts"/> from clang's JSON AST dump of `nb_enum_values`; null unless every constant has
    /// an integer value (an enum is taken whole or not at all).
    /// </summary>
    internal static Dictionary<string, long>? ParseCEnumValues(string clangOutput, IReadOnlyList<string> consts)
    {
        var start = clangOutput.IndexOf('{');
        if (start < 0) return null;
        JsonElement root;
        try
        {
            var reader = new Utf8JsonReader(Encoding.UTF8.GetBytes(clangOutput[start..]));
            root = JsonElement.ParseValue(ref reader);
        }
        catch (JsonException) { return null; }
        if (!root.TryGetProperty("inner", out var inner) || inner.ValueKind != JsonValueKind.Array) return null;
        var got = new Dictionary<string, long>(StringComparer.Ordinal);
        foreach (var c in inner.EnumerateArray())
        {
            var name = c.TryGetProperty("name", out var nm) ? nm.GetString() ?? "" : "";
            if (!name.StartsWith("nb_", StringComparison.Ordinal) || !int.TryParse(name[3..], out var idx) || idx < 0 || idx >= consts.Count) continue;
            if (!c.TryGetProperty("inner", out var ci) || ci.ValueKind != JsonValueKind.Array) continue;
            foreach (var e in ci.EnumerateArray())
                if (e.TryGetProperty("value", out var v) && v.ValueKind == JsonValueKind.String && long.TryParse(v.GetString(), out var lv)) { got[consts[idx]] = lv; break; }
        }
        return got.Count == consts.Count ? got : null;
    }

    /// <summary>The file's text: constant -> value, ordinal order.</summary>
    internal static string CEnumValuesJson(IEnumerable<KeyValuePair<string, long>> values)
    {
        var json = new JsonObject();
        foreach (var (k, v) in values.OrderBy(x => x.Key, StringComparer.Ordinal)) json[k] = v;
        return json.ToJsonString(new JsonSerializerOptions { WriteIndented = true }) + "\n";
    }

    /// <summary>clang options from the digester's arguments: SDK, target, search paths, module maps.</summary>
    internal static List<string> ClangArgsFromSwift(IReadOnlyList<string> swiftArgs, string moduleCache)
    {
        var clangArgs = new List<string> { "-x", "objective-c", "-fmodules", "-fsyntax-only", "-fmodules-cache-path=" + moduleCache };
        for (int i = 0; i < swiftArgs.Count; i++)
        {
            var a = swiftArgs[i];
            if (a == "-sdk" && i + 1 < swiftArgs.Count) { clangArgs.AddRange(new[] { "-isysroot", swiftArgs[++i] }); continue; }
            if (a is "-target" or "-I" or "-F" && i + 1 < swiftArgs.Count) { clangArgs.AddRange(new[] { a, swiftArgs[++i] }); continue; }
            if (a == "-Xcc" && i + 1 < swiftArgs.Count) { clangArgs.Add(swiftArgs[++i]); continue; }
        }
        return clangArgs;
    }

    /// <summary>Writes apiDir/&lt;module&gt;.cenums.json for a clang or binary module (nothing when it declares no C enum).</summary>
    void DumpCEnumValues(string module, string digesterFile, List<string> swiftArgs, string apiDir)
    {
        var enums = CEnumConstants(File.ReadAllText(digesterFile));
        if (enums.Count == 0) return;
        var clangArgs = ClangArgsFromSwift(swiftArgs, Path.Combine(o.WorkDir, "clang-module-cache"));
        var dir = Path.Combine(o.WorkDir, "cenums-" + module);
        Directory.CreateDirectory(dir);
        var values = new SortedDictionary<string, long>(StringComparer.Ordinal);
        var missing = new List<string>();
        var all = enums.Values.SelectMany(x => x).Distinct().ToList();
        if (Evaluate(all, "all") is { } everything) foreach (var (k, v) in everything) values[k] = v;
        else
            foreach (var (usr, consts) in enums)
                if (Evaluate(consts, usr[5..]) is { } one) foreach (var (k, v) in one) values[k] = v;
                else missing.Add(usr[5..]);
        File.WriteAllText(Path.Combine(apiDir, module + ".cenums.json"), CEnumValuesJson(values));
        status["cEnumValues"] ??= new JsonObject();
        ((JsonObject)status["cEnumValues"]!)[module] = new JsonObject
        {
            ["enums"] = enums.Count - missing.Count,
            ["withoutValues"] = new JsonArray(missing.Select(m => (JsonNode)m).ToArray()),
        };

        Dictionary<string, long>? Evaluate(List<string> consts, string tag)
        {
            var src = Path.Combine(dir, "values-" + tag + ".m");
            File.WriteAllText(src, CEnumTranslationUnit(module, consts));
            var args = new List<string> { "clang" };
            args.AddRange(clangArgs);
            args.AddRange(new[] { "-Xclang", "-ast-dump=json", "-Xclang", "-ast-dump-filter=nb_enum_values", src });
            var r = ProcessRunner.Run("xcrun", args, timeout: TimeSpan.FromMinutes(10), logPath: Path.Combine(Logs, $"cenums-{module}-{tag}.log"));
            return r.ExitCode == 0 ? ParseCEnumValues(r.Output, consts) : null;
        }
    }
}
