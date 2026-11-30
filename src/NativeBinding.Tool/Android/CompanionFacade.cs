using System.Text;
using System.Text.Json.Nodes;

namespace NativeBinding.Tool.Android;

/// <summary>
/// Java facade for Kotlin companion objects (and the same shape written in Java). Microsoft's generator binds the nested <c>Companion</c> class but skips
/// the static <c>Companion</c> field of the outer class (BG8401 "duplicate nested type name", measured on every Kotlin
/// library), so companion members without <c>@JvmStatic</c> are bound but unreachable from C#. For each such companion
/// the facade is a Java class <c>&lt;Outer&gt;Companion</c> in the outer class's package with one static method per
/// public companion method, calling <c>Outer.Companion.m(…)</c>. Types are written erased (from the JVM descriptor):
/// a generic companion member is reachable with raw types.
/// </summary>
public static class CompanionFacade
{
    /// <summary>A facade method: the member it calls (<paramref name="CompanionJvm"/> is the declaring class, the companion
    /// class for a companion facade), the facade class, the facade method's own descriptor when it differs from the
    /// member's (an instance member called through a static method takes the receiver first) and its line in the source
    /// (a javac error on that line drops exactly this method, review F9).</summary>
    public sealed record Method(string CompanionJvm, string Name, string Descriptor, string FacadeJni, string FacadeClass)
    {
        public string? FacadeDescriptor { get; init; }
        public int Line { get; init; }
        public string OwnDescriptor => FacadeDescriptor ?? Descriptor;
    }

    public sealed record Result(string Source, string FileName, List<Method> Methods);

    static readonly HashSet<string> JavaKeywords = new(StringComparer.Ordinal)
    {
        "abstract","assert","boolean","break","byte","case","catch","char","class","const","continue","default","do","double","else",
        "enum","extends","final","finally","float","for","goto","if","implements","import","instanceof","int","interface","long",
        "native","new","package","private","protected","public","return","short","static","strictfp","super","switch","synchronized",
        "this","throw","throws","transient","try","void","volatile","while","true","false","null","_",
    };

    public static bool IsJavaKeyword(string s) => JavaKeywords.Contains(s);

    internal static bool ValidIdent(string s) => s.Length > 0 && (char.IsLetter(s[0]) || s[0] == '_') && s.All(c => char.IsLetterOrDigit(c) || c == '_') && !JavaKeywords.Contains(s);

    /// <summary>One facade source per package (sorted), from the census of the bound modules. <paramref name="skip"/>
    /// holds "companionJvm#name+descriptor" keys the compile fallback removed in an earlier round.</summary>
    public static List<Result> Generate(JsonObject census, ISet<string> skip)
    {
        var classes = census["classes"]!.AsArray().Select(c => c!.AsObject()).ToList();
        var byJvm = classes.ToDictionary(c => c["jvm"]!.ToString(), StringComparer.Ordinal);
        var existing = new HashSet<string>(classes.Select(c => c["jvm"]!.ToString()), StringComparer.Ordinal);
        var results = new List<Result>();
        foreach (var comp in classes)
        {
            // the shape that hides the instance: a public static field of the outer class whose name equals the simple
            // name of the nested class it holds (Kotlin's companion object, or the same shape written in Java); the
            // generator skips that field because the nested type has the same name (BG8401)
            if (comp["excluded"] != null) continue;
            var jvm = comp["jvm"]!.ToString();
            var cut = jvm.LastIndexOf('$');
            if (cut < 0) continue;
            var outerJvm = jvm[..cut];
            var field = jvm[(cut + 1)..];
            if (!byJvm.TryGetValue(outerJvm, out var outer) || outer["excluded"] != null) continue;
            // the outer class must expose the companion instance as a public static field of the companion type
            var fieldRow = outer["members"]!.AsArray().FirstOrDefault(m => m!["kind"]?.ToString() == "field" && m["jvm"]!.ToString() == $"{field}:L{jvm};"
                && m["tags"]!.AsArray().Any(t => t!.ToString() == "static"));
            if (fieldRow == null || fieldRow["disposition"]?.ToString() == "excluded") continue;
            var outerStatics = new HashSet<string>(outer["members"]!.AsArray().Where(m => m!["tags"]!.AsArray().Any(t => t!.ToString() == "static"))
                .Select(m => m!["jvm"]!.ToString()), StringComparer.Ordinal);
            var pkgSlash = outerJvm.Contains('/') ? outerJvm[..outerJvm.LastIndexOf('/')] : "";
            var pkg = pkgSlash.Replace('/', '.');
            var simpleChain = outerJvm[(pkgSlash.Length == 0 ? 0 : pkgSlash.Length + 1)..].Split('$');
            if (!simpleChain.All(ValidIdent) || !ValidIdent(field)) continue;
            var facadeName = string.Join("_", simpleChain) + field;
            var facadeJni = (pkgSlash.Length > 0 ? pkgSlash + "/" : "") + facadeName;
            while (existing.Contains(facadeJni)) { facadeName += "_NB"; facadeJni = (pkgSlash.Length > 0 ? pkgSlash + "/" : "") + facadeName; }
            var outerJava = (pkg.Length > 0 ? pkg + "." : "") + string.Join(".", simpleChain);
            var sb = new StringBuilder();
            var methods = new List<Method>();
            // the source starts with these lines; the methods follow (Line is the 1-based line of each method)
            var header = "// Generated by NativeBinding. Do not edit.\n" + (pkg.Length > 0 ? $"package {pkg};\n" : "") +
                         $"\n/** Static access to the companion object of {outerJava}. */\n" +
                         $"public final class {facadeName} {{\n    private {facadeName}() {{}}\n";
            int line = header.Count(c => c == '\n');
            foreach (var m in comp["members"]!.AsArray().Select(x => x!.AsObject()))
            {
                if (m["kind"]?.ToString() != "method") continue;
                var disp = m["disposition"]?.ToString();
                if (disp is "excluded" or "no-mapping") continue;
                var tags = m["tags"]!.AsArray().Select(t => t!.ToString()).ToHashSet(StringComparer.Ordinal);
                if (tags.Contains("static") || tags.Contains("jvm-synthetic")) continue;   // javac cannot call a synthetic member
                var jvmSig = m["jvm"]!.ToString();
                var name = jvmSig[..jvmSig.IndexOf('(')];
                var desc = jvmSig[jvmSig.IndexOf('(')..];
                if (!ValidIdent(name) || skip.Contains(jvm + "#" + jvmSig)) continue;
                if (outerStatics.Contains(jvmSig)) continue;     // @JvmStatic: already a static of the outer class
                if (!TryJava(desc, out var ps, out var ret)) continue;
                var args = string.Join(", ", ps.Select((p, i) => $"{p} p{i}"));
                var call = $"{outerJava}.{field}.{name}({string.Join(", ", ps.Select((_, i) => "p" + i))})";
                sb.Append($"    /** Kotlin: {outerJava}.{field}.{name} (companion member). */\n");
                sb.Append($"    public static {ret} {name}({args}) {{ {(ret == "void" ? "" : "return ")}{call}; }}\n");
                line += 2;
                methods.Add(new Method(jvm, name, desc, facadeJni, facadeName) { Line = line });
            }
            if (methods.Count == 0) continue;
            var src = header + sb + "}\n";
            results.Add(new Result(src, (pkg.Length > 0 ? pkg.Replace('.', '/') + "/" : "") + facadeName + ".java", methods));
        }
        return results.OrderBy(r => r.FileName, StringComparer.Ordinal).ToList();
    }

    /// <summary>Java source types of a descriptor's parameters and result, erased; false for types Java cannot name.</summary>
    internal static bool TryJava(string desc, out List<string> ps, out string ret)
    {
        ps = new List<string>(); ret = "";
        int i = 1;
        try
        {
            while (desc[i] != ')') { var t = Type(desc, ref i); if (t == null) return false; ps.Add(t); }
            i++;
            var r = Type(desc, ref i);
            if (r == null) return false;
            ret = r;
            return true;
        }
        catch (Exception) { return false; }
    }

    static string? Type(string d, ref int i)
    {
        int dims = 0;
        while (d[i] == '[') { dims++; i++; }
        string t;
        switch (d[i])
        {
            case 'L':
                var end = d.IndexOf(';', i);
                var name = d[(i + 1)..end];
                i = end + 1;
                var parts = name.Split('/');
                var simple = parts[^1].Split('$');
                if (!simple.All(ValidIdent) || !parts[..^1].All(ValidIdent)) return null;   // anonymous or synthetic names
                t = string.Join(".", parts[..^1].Concat(simple));
                break;
            case 'Z': t = "boolean"; i++; break;
            case 'B': t = "byte"; i++; break;
            case 'C': t = "char"; i++; break;
            case 'S': t = "short"; i++; break;
            case 'I': t = "int"; i++; break;
            case 'J': t = "long"; i++; break;
            case 'F': t = "float"; i++; break;
            case 'D': t = "double"; i++; break;
            case 'V': t = "void"; i++; break;
            default: return null;
        }
        return t + string.Concat(Enumerable.Repeat("[]", dims));
    }
}
