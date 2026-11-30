using System.Text.RegularExpressions;
using NativeBinding.Tool.Api;

namespace NativeBinding.Tool.Generation;

/// <summary>
/// Protocols the library already declares @objc. They exist in the Objective-C runtime under the name in their USR
/// (c:@M@Module@objc(pl)Name), and every requirement's USR ends with its Objective-C selector ((im)sel / (py)name),
/// so they are bound directly: no wrapper protocol, no adapter, no proxy. A .NET class implementing the C# model is
/// handed to the library as is, and a library object is seen through the C# interface.
/// </summary>
public sealed partial class Generator
{
    /// <summary>
    /// C# type of a Swift type as it appears in an Objective-C signature of the library itself. Only types whose
    /// wrapper mapping is the identity (the same object or scalar on both sides) qualify, plus collections of them
    /// (bridged to NSArray / NSDictionary / NSSet by Swift) and @objc enums whose values are known.
    /// </summary>
    Mapped ObjcRep(TypeNode t)
    {
        if (t.Kind == "TypeNameAlias") return t.Children.Count > 0 ? ObjcRep(t.Children[0]) : throw new MapException("type alias without target");
        if (t.Kind == "TypeFunc") return ObjcRepFunc(t);
        if (t.Name == "Void" || t.PrintedName == "()") return new Mapped { Swift = "Void", Cs = "void", IsVoid = true };
        if (t.Name is "Optional" or "ImplicitlyUnwrappedOptional")
        {
            var inner = ObjcRep(t.Children.Count > 0 ? t.Children[0] : throw new MapException("optional without type"));
            if (!inner.Obj) throw new MapException("optional " + StripModule(t.Children[0].PrintedName) + " in an Objective-C signature");
            var r = new Mapped { Cs = inner.Cs, CsNullable = true, Obj = true, IsObjcProtocol = inner.IsObjcProtocol, IsClosure = inner.IsClosure };
            r.Deps.UnionWith(inner.Deps);
            return r;
        }
        if (t.Name is "Array" or "Dictionary" or "Set")
        {
            var r = new Mapped { Obj = true };
            foreach (var c in t.Children)
            {
                var e = ObjcRep(c);
                if (!e.Obj && e.NumberAccessor == null) throw new MapException($"{t.Name.ToLowerInvariant()} element {StripModule(c.PrintedName)} has no object representation");
                if (e.IsClosure) throw new MapException("collection of closures");
                r.Deps.UnionWith(e.Deps);
                if (t.Name == "Array") r.Cs = e.NumberAccessor != null ? "global::Foundation.NSNumber[]" : e.Cs + "[]";
            }
            if (t.Name == "Dictionary") r.Cs = "global::Foundation.NSDictionary";
            if (t.Name == "Set") r.Cs = "global::Foundation.NSSet";
            if (r.Cs.Length == 0) throw new MapException("collection without element type");
            return r;
        }
        var bare = t.PrintedName.StartsWith("any ", StringComparison.Ordinal) ? t.PrintedName[4..] : t.PrintedName;
        if (bare is "Swift.Error" or "Error") return new Mapped { Cs = "global::Foundation.NSError", Obj = true };
        if (t.Usr != null && types.TryGetValue(t.Usr, out var info) && info.Kind == TKind.SimpleEnum)
        {
            if (opt.DroppedSwift.Contains(info.Usr)) throw new MapException($"depends on type {info.Decl.QualifiedPath} dropped by the compile fallback", cascade: true);
            if (info.EnumValues == null)
                throw new MapException($"values of enum {info.Decl.QualifiedPath} in Objective-C are unknown (not an @objc enum, or no generated header)");
            var r = new Mapped { Cs = info.CsName, Obj = false };
            r.Deps.Add(info.Usr);
            return r;
        }
        var m = Map(t, new MapCtx());
        if (!(m.IdentityIn && m.IdentityOut) || m.IsSimpleEnum || m.StructBox != null || m.Protocol != null || m.IsClosure)
            throw new MapException($"type {StripModule(t.PrintedName)} has a different representation in the wrapper");
        return m;
    }

    Mapped ObjcRepFunc(TypeNode t)
    {
        var pn = t.PrintedName;
        var arrow = ApiReader.TopLevelIndex(pn, " -> ");
        var head = arrow >= 0 ? pn[..arrow] : pn;
        if (Regex.IsMatch(head, @"\)\s*async\b")) throw new MapException("async closure");
        if (Regex.IsMatch(head, @"\)\s*(throws|rethrows)\b")) throw new MapException("throwing closure");
        if (t.Children.Count == 0) throw new MapException("closure without signature");
        var pList = new List<TypeNode>();
        if (t.Children.Count > 1)
        {
            var p = t.Children[1];
            if (p.Name == "Void" || p.PrintedName == "()") { }
            else if (p.Name == "Tuple") pList.AddRange(p.Children);
            else if (p.Name == "Paren" && p.Children.Count > 0) pList.Add(p.Children[0]);
            else pList.Add(p);
        }
        var ps = pList.Select(p => Unalias(p).Kind == "TypeFunc" ? throw new MapException("closure taking a closure") : ObjcRep(p)).ToList();
        var ret = ObjcRep(t.Children[0]);
        if (ret.IsClosure) throw new MapException("closure returning a closure");
        if (ret.Cs == "string[]") throw new MapException("closure returning an array of strings (no rule in bgen trampolines)");
        // bgen's block trampolines cannot convert protocol interfaces (CS1503 in Trampolines.g.cs, seen with Nuke)
        if (ps.Any(p => p.IsObjcProtocol) || ret.IsObjcProtocol) throw new MapException("closure with a protocol-typed parameter or result (no rule in bgen trampolines)");
        var r = new Mapped { Obj = true, IsClosure = true };
        foreach (var p in ps) r.Deps.UnionWith(p.Deps);
        r.Deps.UnionWith(ret.Deps);
        var args = ps.Select(p => p.Cs).ToList();
        if (ret.IsVoid) r.Cs = args.Count == 0 ? "global::System.Action" : $"global::System.Action<{string.Join(", ", args)}>";
        else { args.Add(ret.Cs); r.Cs = $"global::System.Func<{string.Join(", ", args)}>"; }
        return r;
    }

    ProtocolCode BuildObjcProtocol(TypeInfo t)
    {
        var d = t.Decl;
        var pc = new ProtocolCode();
        var o = new Owner { Type = t, Module = d.Module, CsClass = t.CsName };
        pc.Owner = o;
        foreach (var r in d.Members.Where(m => m.ProtocolReq && !m.IsType && m.Kind is not ("AssociatedType" or "TypeAlias")))
        {
            fresh = 0;
            bool optional = r.Attributes.Contains("Optional");
            var lines = new List<string>();
            try
            {
                var sm = Regex.Match(r.Usr, @"\((im|py|cm|cpy)\)([A-Za-z0-9_:]+)$");
                if (!sm.Success) throw new MapException("no Objective-C selector in the USR");
                if (sm.Groups[1].Value is "cm" or "cpy" || r.IsStatic) throw new MapException("static requirement (no rule)");
                if (r.Sym?.IsAsync == true) throw new MapException("async requirement (no rule)");
                if (r.Throwing) throw new MapException("throwing requirement (no rule)");
                var sel = sm.Groups[2].Value;
                if (r.Kind == "Function")
                {
                    var ps = Params(r, 1);
                    if (sel.Count(ch => ch == ':') != ps.Count) throw new MapException("selector does not match the parameters");
                    var ms = ps.Select(p => p.Sym?.InOut == true ? throw new MapException("inout parameter") : ObjcRep(p.Type)).ToList();
                    var ret = ObjcRep(r.Types[0]);
                    foreach (var m in ms) pc.Deps.UnionWith(m.Deps);
                    pc.Deps.UnionWith(ret.Deps);
                    if (!optional) lines.Add("[Abstract]");
                    lines.Add($"[Export (\"{sel}\")]");
                    if (!ret.IsVoid && ret.CsNullable) lines.Add("[return: NullAllowed]");
                    lines.Add($"{(ret.IsVoid ? "void" : ret.Cs)} {CsMethodName(o, ObjcMethodName(r, sel), ms.Select(m => m.Cs), LabelQualifier(ps), r.Usr)} ({string.Join(", ", CsParams(ps, ms))});");
                }
                else if (r.Kind == "Var")
                {
                    if (sm.Groups[1].Value != "py") throw new MapException("property without an Objective-C property name");
                    var m = ObjcRep(VarType(r));
                    if (m.IsVoid) throw new MapException("Void property");
                    pc.Deps.UnionWith(m.Deps);
                    if (!optional) lines.Add("[Abstract]");
                    lines.Add($"[{(m.CsNullable ? "NullAllowed, " : "")}Export (\"{sel}\")]");
                    lines.Add($"{m.Cs} {CsPropName(o, Naming.Pascal(r.Name), r.Usr)} {{ get; {(r.HasSetter ? "set; " : "")}}}");
                }
                else throw new MapException("unsupported requirement kind " + r.Kind);
                selectorIds[t.CsName + "|" + sel] = r.Usr + "#0";
                pc.Cs.Add("\u0001" + r.Usr + "#0");
                pc.Cs.AddRange(DocLines(r));
                pc.Cs.AddRange(lines);
                pc.Reqs.Add((r, null));
            }
            catch (MapException e)
            {
                // a required member the .NET side cannot implement would make every .NET implementation incomplete
                if (!optional) throw new MapException($"requirement {r.PrintedName}: {e.Message}", e.Cascade);
                pc.Reqs.Add((r, "optional requirement: " + e.Message));
            }
        }
        return pc;
    }

    /// <summary>floatingPanel:layoutForTraitCollection: -> FloatingPanelLayoutForTraitCollection (delegate style);
    /// otherwise the first selector piece, as for other protocols.</summary>
    static string ObjcMethodName(Decl r, string sel)
    {
        var pieces = sel.Split(':', StringSplitOptions.RemoveEmptyEntries);
        if (pieces.Length >= 2 && pieces[0] == r.Name) return Naming.Pascal(pieces[0]) + Naming.Pascal(pieces[1]);
        return Naming.Pascal(pieces.Length > 0 ? pieces[0] : r.Name);
    }

    void EmitObjcProtocol(TypeInfo t)
    {
        var d = t.Decl;
        var pc = protocolCode[t.Usr];
        var id = t.Usr;
        Entry(d, "emitted", null);
        foreach (var (r, reason) in pc.Reqs)
        {
            if (reason == null && opt.DroppedCs.Contains(r.Usr + "#0")) Entry(r, "dropped", "binding (C#) compile fallback", error: opt.DropErrors.GetValueOrDefault(r.Usr + "#0"));
            else Entry(r, reason == null ? "emitted" : "skipped", reason, reason == null ? 1 : 0);
        }
        foreach (var m in d.Members)
        {
            if (m.IsType || m.Kind is "AssociatedType" or "TypeAlias" or "Import" or "OperatorDecl" or "Macro") continue;
            if (m.ProtocolReq) continue;
            var ex = ExclusionReason(m);
            Entry(m, ex != null ? "excluded" : "skipped", ex ?? "protocol extension member (no rule)");
        }
        if (opt.DroppedCs.Contains(t.Usr) || pc.Deps.Any(x => x != t.Usr && opt.DroppedCs.Contains(x))) return;
        cs.Add("", id);
        cs.Add($"\tinterface I{t.CsName} {{ }}", id);
        cs.Add("", id);
        foreach (var l in DocLines(d)) cs.Add("\t" + l, id);
        cs.Add($"\t[Protocol (Name = \"{t.ObjcName}\"), Model]", id);
        cs.Add("\t[BaseType (typeof (global::Foundation.NSObject))]", id);
        cs.Add($"\tinterface {t.CsName}", id);
        cs.Add("\t{", id);
        ResolveNames(pc.Owner);
        string cur = id;
        foreach (var l in pc.Cs)
        {
            if (l.StartsWith('\u0001')) { cur = l[1..]; continue; }
            if (opt.DroppedCs.Contains(cur)) continue;
            var line = ApplyNames(l);
            if (line.Length > 0) cs.Add("\t\t" + line, cur);
        }
        cs.Add("\t}", id);
    }
}
