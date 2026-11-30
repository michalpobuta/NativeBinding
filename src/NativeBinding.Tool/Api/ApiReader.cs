using NativeBinding.Tool.Generation;
using System.Text;
using System.Text.Json;

namespace NativeBinding.Tool.Api;

/// <summary>
/// Reads a swift-api-digester -dump-sdk file (structured types) and joins it on USR with the
/// swift-symbolgraph-extract output (async flag, actor isolation, parameter names, library spelling).
/// </summary>
public static class ApiReader
{
    public static ApiModule Read(string moduleName, string digesterJson, string? symbolGraphJson, string? objcHeader = null, string? cEnumValuesJson = null)
    {
        using var doc = JsonDocument.Parse(digesterJson);
        var root = doc.RootElement.GetProperty("ABIRoot");
        var module = new ApiModule { Name = moduleName };
        var symbols = symbolGraphJson is null ? new Dictionary<string, SymbolInfo>() : ReadSymbols(symbolGraphJson, moduleName);
        if (root.TryGetProperty("children", out var kids))
            foreach (var k in kids.EnumerateArray())
            {
                var d = ReadDecl(k, null, symbols);
                if (d != null) module.Decls.Add(d);
            }
        if (objcHeader != null) module.ObjcEnumValues = ReadObjcEnumValues(objcHeader);
        if (cEnumValuesJson != null)
            foreach (var p in JsonDocument.Parse(cEnumValuesJson).RootElement.EnumerateObject())
                module.CEnumValues[p.Name] = p.Value.GetInt64();
        ResolveAsyncTwins(module.Decls);
        FillClangSymbols(module.Decls);
        return module;
    }

    static bool IsClangUsr(string usr) =>
        usr.StartsWith("c:", StringComparison.Ordinal) && !usr.StartsWith("c:@M@", StringComparison.Ordinal) && !usr.StartsWith("c:@CM@", StringComparison.Ordinal);

    /// <summary>
    /// swift-symbolgraph-extract leaves out some declarations of clang modules (BinPkg: the C function BKStaticVersion
    /// of a submodule) or lists parameters that do not match the digester's. For such an Objective-C/C callable the
    /// symbol is built from the digester, which
    /// imported the same header: nothing in it can be async, labels come from the Swift name.
    /// </summary>
    static void FillClangSymbols(List<Decl> decls)
    {
        foreach (var d in decls)
        {
            // no symbol, or one whose parameters do not match the declaration (AppsFlyer logAndOpenStore:…:openStore:)
            if (d.Kind is "Function" or "Constructor" && IsClangUsr(d.Usr) && (d.Sym == null || d.Sym.Params.Count != d.Types.Count - 1))
                d.Sym = SymbolFromDigester(d, d.Sym);
            if (d.Members.Count > 0) FillClangSymbols(d.Members);
        }
    }

    /// <summary>A symbol for a clang declaration built from its digester entry: labels from the Swift name, block
    /// parameters escaping (Objective-C blocks are escaping unless NS_NOESCAPE, and an escaping wrapper closure is accepted
    /// either way), not async; actor attributes kept from the symbol graph's entry when there is one.</summary>
    internal static SymbolInfo SymbolFromDigester(Decl d, SymbolInfo? from)
    {
        var n = d.Types.Count - 1;
        var labels = d.Labels;
        var sym = new SymbolInfo
        {
            Kind = from?.Kind ?? (d.Kind == "Constructor" ? "swift.init" : d.Parent == null ? "swift.func" : d.IsStatic ? "swift.type.method" : "swift.method"),
            DeclText = from?.DeclText ?? "", IsMainActor = from?.IsMainActor ?? false, IsNonisolated = from?.IsNonisolated ?? false,
            PathComponents = from?.PathComponents ?? new List<string>(),
        };
        var used = new HashSet<string>(StringComparer.Ordinal);
        for (int i = 0; i < n; i++)
        {
            var t = d.Types[i + 1];
            while (t.Kind == "TypeNameAlias" && t.Children.Count > 0) t = t.Children[0];
            var label = i < labels.Count ? labels[i] : "_";
            // the parameter's real name: the symbol graph's entry for the same label (or the same unlabeled position: the
            // async twin drops only the trailing completion), else the label, else one derived from the type
            string? name = null;
            if (from != null)
            {
                var same = label != "_" ? from.Params.FirstOrDefault(p => p.Label == label) : i < from.Params.Count && from.Params[i].Label == "_" ? from.Params[i] : null;
                if (same != null && same.Internal.Length > 0 && same.Internal != "_" && !same.Internal.StartsWith("arg", StringComparison.Ordinal)) name = same.Internal;
            }
            name ??= label != "_" ? label : NameFromType(d.Types[i + 1]);
            var b = name; int k = 2;
            while (!used.Add(name)) name = b + k++;
            sym.Params.Add(new SymParam { Label = label, Internal = name, TypeText = d.Types[i + 1].PrintedName, Escaping = t.Kind == "TypeFunc" });
        }
        return sym;
    }

    /// <summary>A parameter name from its type when the declaration gives none: UIKit.UIImage -> image, Swift.String ->
    /// value, a closure -> handler. Deterministic; used only for Objective-C parameters the symbol graph does not list.</summary>
    internal static string NameFromType(TypeNode t)
    {
        while ((t.Kind == "TypeNameAlias" || t.Name is "Optional" or "ImplicitlyUnwrappedOptional") && t.Children.Count > 0)
        {
            if (t.Kind == "TypeNameAlias" && Naming.IsAsciiIdentifier(t.Name)) break;
            t = t.Children[0];
        }
        if (t.Kind == "TypeFunc") return "handler";
        var n = t.Name;
        if (n is "String" or "Int" or "Bool" or "Double" or "Float" or "UInt" or "Int32" or "Int64" or "CGFloat" or "Any" or "AnyObject" or "Array" or "Dictionary" or "Set") return "value";
        // drop an Objective-C class prefix (two or more capitals followed by a capitalized word): GMSMarker -> marker
        var m = System.Text.RegularExpressions.Regex.Match(n, @"^[A-Z]{2,}([A-Z][a-z].*)$");
        if (m.Success) n = m.Groups[1].Value;
        if (!Naming.IsAsciiIdentifier(n)) return "value";
        return char.ToLowerInvariant(n[0]) + n[1..];
    }

    static readonly System.Text.RegularExpressions.Regex SelectorUsr =
        new(@"\((?:im|cm)\)([A-Za-z0-9_:]+)$", System.Text.RegularExpressions.RegexOptions.Compiled);

    /// <summary>
    /// Swift imports an Objective-C method with a completion handler twice: as itself and as an `async` twin, both with
    /// the method's USR (AppsFlyer `logEvent(name:values:completionHandler:)` / `logEvent(name:values:) async throws`).
    /// The symbol graph keeps one entry per USR, so the twins shared one symbol and the generator called the completion
    /// form with `await` (compile error). Rule: among sibling functions with the same USR the one whose parameter count
    /// matches the selector's arguments (a trailing `error:` counted for a throwing one) is kept, the other is dropped
    /// (the completion form is bound and gets its own [Async] C# variant); when the shared symbol is the async twin's,
    /// the kept declaration gets a symbol built from the digester: labels from its name, block parameters escaping
    /// (Objective-C blocks are escaping unless NS_NOESCAPE, and an escaping wrapper closure is accepted either way).
    /// </summary>
    internal static void ResolveAsyncTwins(List<Decl> decls)
    {
        foreach (var g in decls.Where(d => d.Kind == "Function" && d.Usr.Length > 0).GroupBy(d => d.Usr).Where(g => g.Count() > 1).ToList())
        {
            var m = SelectorUsr.Match(g.Key);
            if (!m.Success) continue;
            var args = m.Groups[1].Value.Count(c => c == ':');
            var keep = g.FirstOrDefault(d => d.Types.Count - 1 == args || (d.Throwing && d.Types.Count == args && m.Groups[1].Value.EndsWith("error:", StringComparison.Ordinal)));
            if (keep == null) continue;
            foreach (var other in g.Where(d => !ReferenceEquals(d, keep))) decls.Remove(other);
            var n = keep.Types.Count - 1;
            if (keep.Sym != null && (keep.Sym.IsAsync || keep.Sym.Params.Count != n)) keep.Sym = SymbolFromDigester(keep, keep.Sym);
        }
        foreach (var d in decls) if (d.Members.Count > 0) ResolveAsyncTwins(d.Members);
    }

    /// <summary>
    /// Case values of `typedef SWIFT_ENUM(NSInteger, Name, open) { NameCase = 0, ... };` blocks of a Swift module's
    /// generated Objective-C header. The digester and the symbol graph do not carry raw values; this header is the
    /// compiler's own statement of the Objective-C representation. The first definition of a constant wins (the
    /// header repeats its content per architecture).
    /// </summary>
    public static Dictionary<string, long> ReadObjcEnumValues(string header)
    {
        var r = new Dictionary<string, long>(StringComparer.Ordinal);
        bool inEnum = false;
        foreach (var raw in header.Split('\n'))
        {
            var line = raw.Trim();
            if (line.StartsWith("typedef SWIFT_ENUM", StringComparison.Ordinal)) { inEnum = true; continue; }
            if (!inEnum) continue;
            if (line.StartsWith("};", StringComparison.Ordinal)) { inEnum = false; continue; }
            var m = System.Text.RegularExpressions.Regex.Match(line, @"^([A-Za-z_][A-Za-z0-9_]*)\s*=\s*(-?[0-9]+)\s*,?$");
            if (m.Success && !r.ContainsKey(m.Groups[1].Value)) r[m.Groups[1].Value] = long.Parse(m.Groups[2].Value, System.Globalization.CultureInfo.InvariantCulture);
        }
        return r;
    }

    static bool IsTypeKind(string kind) => kind is "TypeNominal" or "TypeFunc" or "TypeNameAlias";

    static Decl? ReadDecl(JsonElement e, Decl? parent, Dictionary<string, SymbolInfo> symbols)
    {
        var kind = Str(e, "kind") ?? "";
        if (IsTypeKind(kind)) return null;
        var d = new Decl
        {
            Kind = kind,
            DeclKind = Str(e, "declKind") ?? "",
            Name = Str(e, "name") ?? "",
            PrintedName = Str(e, "printedName") ?? "",
            Usr = Str(e, "usr") ?? "",
            Module = Str(e, "moduleName") ?? "",
            IsStatic = Bool(e, "static"),
            Throwing = Bool(e, "throwing"),
            Implicit = Bool(e, "implicit"),
            IsInternal = Bool(e, "isInternal"),
            IsOpen = Bool(e, "isOpen"),
            IsLet = Bool(e, "isLet"),
            ProtocolReq = Bool(e, "protocolReq"),
            Overriding = Bool(e, "overriding"),
            IsExternal = Bool(e, "isExternal"),
            IsEnumExhaustive = Bool(e, "isEnumExhaustive"),
            GenericSig = Str(e, "genericSig"),
            ObjcName = Str(e, "objc_name"),
            SuperclassUsr = Str(e, "superclassUsr"),
            EnumRawTypeName = Str(e, "enumRawTypeName"),
            IntroIOS = Str(e, "intro_iOS"),
            InitKind = Str(e, "init_kind"),
            Parent = parent,
        };
        if (e.TryGetProperty("ownership", out var own) && own.ValueKind == JsonValueKind.Number) d.Ownership = own.GetInt32();
        d.SuperclassNames = StrList(e, "superclassNames");
        d.Attributes = StrList(e, "declAttributes");
        d.SpiGroups = StrList(e, "spi_group_names");
        if (e.TryGetProperty("conformances", out var conf))
            foreach (var c in conf.EnumerateArray())
                d.Conformances.Add(Str(c, "printedName") ?? "");
        if (e.TryGetProperty("accessors", out var acc))
            foreach (var a in acc.EnumerateArray())
            {
                var ak = Str(a, "accessorKind");
                if (ak == "set") d.HasSetter = true;
                if (ak == "get")
                {
                    d.HasGetter = true;
                    if (a.TryGetProperty("children", out var ac) && ac.GetArrayLength() > 0) d.AccessorType = ReadType(ac[0]);
                    // a property of a constrained extension (KingfisherWrapper `where Base: PHLivePhotoView`) carries its
                    // generic signature only on its accessors: without it the constraint was invisible
                    if (d.Kind == "Var" && d.GenericSig == null) d.GenericSig = Str(a, "genericSig");
                }
            }
        if (e.TryGetProperty("children", out var kids))
            foreach (var k in kids.EnumerateArray())
            {
                var kk = Str(k, "kind") ?? "";
                if (IsTypeKind(kk)) d.Types.Add(ReadType(k));
                else
                {
                    var m = ReadDecl(k, d, symbols);
                    if (m != null) d.Members.Add(m);
                }
            }
        if (symbols.TryGetValue(d.Usr, out var sym)) d.Sym = sym;
        return d;
    }

    static TypeNode ReadType(JsonElement e)
    {
        var t = new TypeNode
        {
            Kind = Str(e, "kind") ?? "",
            Name = Str(e, "name") ?? "",
            PrintedName = Str(e, "printedName") ?? "",
            Usr = Str(e, "usr"),
            HasDefaultArg = Bool(e, "hasDefaultArg"),
            ParamValueOwnership = Str(e, "paramValueOwnership"),
        };
        if (e.TryGetProperty("children", out var kids))
            foreach (var k in kids.EnumerateArray()) t.Children.Add(ReadType(k));
        return t;
    }

    // ------------------------------------------------------------------ symbol graph

    public static Dictionary<string, SymbolInfo> ReadSymbols(string json, string? module = null)
    {
        var result = new Dictionary<string, SymbolInfo>(StringComparer.Ordinal);
        using var doc = JsonDocument.Parse(json);
        foreach (var s in doc.RootElement.GetProperty("symbols").EnumerateArray())
        {
            var id = s.GetProperty("identifier").GetProperty("precise").GetString() ?? "";
            if (id.Contains("::SYNTHESIZED::")) continue;
            var frags = new List<Frag>();
            if (s.TryGetProperty("declarationFragments", out var df))
                foreach (var f in df.EnumerateArray())
                    frags.Add(new Frag(Str(f, "kind") ?? "", Str(f, "spelling") ?? ""));
            var info = new SymbolInfo
            {
                Kind = s.GetProperty("kind").GetProperty("identifier").GetString() ?? "",
                DeclText = string.Concat(frags.Select(f => f.Spelling)),
            };
            if (s.TryGetProperty("pathComponents", out var pc))
                foreach (var p in pc.EnumerateArray()) info.PathComponents.Add(p.GetString() ?? "");
            Analyze(info, frags);
            // a doc comment is kept only when it was written in this module (the symbol graph also carries comments a
            // declaration inherits, for example from the standard library)
            if (s.TryGetProperty("docComment", out var dc) && dc.TryGetProperty("lines", out var lines)
                && (module == null || !dc.TryGetProperty("module", out var dm) || dm.GetString() == module))
            {
                var text = string.Join("\n", lines.EnumerateArray().Select(l => Str(l, "text") ?? "")).Trim();
                if (text.Length > 0) info.Doc = text;
            }
            result[id] = info;
        }
        return result;
    }

    public readonly record struct Frag(string Kind, string Spelling);

    /// <summary>Splits declaration fragments into attributes, parameters and the effects/return part.</summary>
    public static void Analyze(SymbolInfo info, List<Frag> frags)
    {
        // head: everything before the declaring keyword
        int keywordIdx = frags.FindIndex(f => f.Kind == "keyword" &&
            f.Spelling is "func" or "init" or "subscript" or "var" or "let" or "class" or "struct" or "enum"
                or "protocol" or "actor" or "case" or "typealias");
        if (keywordIdx < 0) keywordIdx = frags.Count;
        for (int i = 0; i < keywordIdx; i++)
        {
            var f = frags[i];
            if (f.Kind == "keyword" && f.Spelling == "nonisolated") info.IsNonisolated = true;
            if (f.Kind == "keyword" && f.Spelling == "weak") info.IsWeak = true;
        }
        var head = string.Concat(frags.Take(keywordIdx).Select(f => f.Spelling));
        if (System.Text.RegularExpressions.Regex.IsMatch(head, @"@MainActor\b")) info.IsMainActor = true;
        if (keywordIdx < frags.Count && frags[keywordIdx].Spelling == "actor") info.IsActor = true;

        var kw = keywordIdx < frags.Count ? frags[keywordIdx].Spelling : "";
        if (kw is "var" or "let")
        {
            var text = string.Concat(frags.Skip(keywordIdx + 1).Select(f => f.Spelling));
            var colon = text.IndexOf(':');
            if (colon >= 0)
            {
                var t = text[(colon + 1)..];
                var brace = TopLevelIndex(t, " {");
                if (brace >= 0) t = t[..brace];
                info.PropertyTypeText = t.Trim();
            }
            if (text.Contains("async")) info.IsAsync = text.Contains("get async");
            return;
        }
        if (kw is not ("func" or "init" or "subscript")) return;

        // find the opening paren of the parameter list
        int i0 = keywordIdx + 1, depth = 0, openIdx = -1;
        for (int i = i0; i < frags.Count && openIdx < 0; i++)
        {
            if (frags[i].Kind != "text") continue;
            int angle = 0;
            foreach (var ch in frags[i].Spelling)
            {
                if (ch == '<') angle++;
                else if (ch == '>') angle--;
                else if (ch == '(' && angle == 0) { openIdx = i; break; }
            }
        }
        if (openIdx < 0) return;

        // walk the parameter list, collecting per-parameter text
        var segs = new List<(List<Frag> frags, StringBuilder text)>();
        int closeIdx = -1, closeChar = -1;
        depth = 0;
        for (int i = openIdx; i < frags.Count && closeIdx < 0; i++)
        {
            var f = frags[i];
            if (f.Kind == "externalParam" && depth == 1)
                segs.Add((new List<Frag>(), new StringBuilder()));
            else if (f.Kind == "internalParam" && depth == 1 && (segs.Count == 0 || segs[^1].text.Length > 0 && segs[^1].frags.Any(x => x.Kind == "internalParam")))
                segs.Add((new List<Frag>(), new StringBuilder())); // subscript-style param without external label
            if (f.Kind == "text")
            {
                var sp = f.Spelling;
                var start = i == openIdx ? sp.IndexOf('(') + 1 : 0;
                if (i == openIdx) depth = 1;
                var sb = new StringBuilder();
                for (int c = start; c < sp.Length; c++)
                {
                    var ch = sp[c];
                    if (ch is '(' or '[') depth++;
                    if (ch is ')' or ']') { depth--; if (depth == 0) { closeIdx = i; closeChar = c; break; } }
                    sb.Append(ch);
                }
                if (segs.Count > 0) { segs[^1].frags.Add(new Frag("text", sb.ToString())); segs[^1].text.Append(sb); }
            }
            else if (segs.Count > 0)
            {
                segs[^1].frags.Add(f);
                segs[^1].text.Append(f.Spelling);
            }
        }
        foreach (var (sf, _) in segs)
        {
            var p = new SymParam();
            var ext = sf.FirstOrDefault(x => x.Kind == "externalParam");
            var intl = sf.FirstOrDefault(x => x.Kind == "internalParam");
            p.Label = ext.Spelling ?? "_";
            if (string.IsNullOrEmpty(p.Label)) p.Label = "_";
            p.Internal = !string.IsNullOrEmpty(intl.Spelling) ? intl.Spelling : p.Label;
            p.Escaping = sf.Any(x => x.Kind == "attribute" && x.Spelling.Contains("@escaping"));
            p.InOut = sf.Any(x => x.Kind == "keyword" && x.Spelling == "inout");
            // type text: after the first top-level ':'
            var txt = string.Concat(sf.Select(x => x.Spelling));
            var colon = txt.IndexOf(':');
            var type = colon >= 0 ? txt[(colon + 1)..] : txt;
            var eq = TopLevelIndex(type, " = ");
            if (eq >= 0) type = type[..eq];
            type = type.Trim().TrimEnd(',').Trim();
            p.Variadic = type.EndsWith("...");
            p.Async = System.Text.RegularExpressions.Regex.IsMatch(type, @"\)\s*async\b");
            p.TypeText = type;
            info.Params.Add(p);
        }
        if (closeIdx >= 0)
        {
            var rest = new StringBuilder();
            rest.Append(frags[closeIdx].Spelling[(closeChar + 1)..]);
            for (int i = closeIdx + 1; i < frags.Count; i++)
            {
                if (frags[i].Kind == "keyword" && frags[i].Spelling == "async") info.IsAsync = true;
                rest.Append(frags[i].Spelling);
            }
            var r = rest.ToString();
            var arrow = r.IndexOf("->", StringComparison.Ordinal);
            if (arrow >= 0)
            {
                var ret = r[(arrow + 2)..];
                var where = TopLevelIndex(ret, " where ");
                if (where >= 0) ret = ret[..where];
                var brace = TopLevelIndex(ret, " {");
                if (brace >= 0) ret = ret[..brace];
                info.ReturnText = ret.Trim();
            }
        }
    }

    /// <summary>Index of <paramref name="needle"/> outside of (), [] and &lt;&gt;.</summary>
    public static int TopLevelIndex(string s, string needle)
    {
        int depth = 0;
        for (int i = 0; i < s.Length; i++)
        {
            var ch = s[i];
            if (ch is '(' or '[' or '<') depth++;
            else if (ch is ')' or ']' or '>') { if (!(ch == '>' && i > 0 && s[i - 1] == '-')) depth--; }
            if (depth == 0 && string.CompareOrdinal(s, i, needle, 0, needle.Length) == 0) return i;
        }
        return -1;
    }

    static string? Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    static bool Bool(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;

    static List<string> StrList(JsonElement e, string name)
    {
        var l = new List<string>();
        if (e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Array)
            foreach (var x in v.EnumerateArray())
                if (x.ValueKind == JsonValueKind.String) l.Add(x.GetString() ?? "");
        return l;
    }
}
