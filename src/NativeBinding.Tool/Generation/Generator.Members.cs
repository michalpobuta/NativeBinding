using System.Text.RegularExpressions;
using NativeBinding.Tool.Api;

namespace NativeBinding.Tool.Generation;

public sealed partial class Generator
{
    sealed class Owner
    {
        public TypeInfo? Type;
        public string Module = "";
        public string SwiftClass = "";       // Swift type that receives the members
        public bool IsExtension;             // members go into an extension of the library class
        public string Inst = "inner";        // instance receiver
        public string Stat = "";             // static receiver ("" = global function, no receiver)
        public bool MainActor, Actor, StaticOnly, StructLike;
        public string SelPrefix = "";
        public string CsClass = "";
        public readonly HashSet<string> InstSel = new(StringComparer.Ordinal), StatSel = new(StringComparer.Ordinal);
        public readonly HashSet<string> SwiftNames = new(StringComparer.Ordinal);
        public readonly HashSet<string> PropertyNames = new(StringComparer.Ordinal);
        /// <summary>C# member names of this owner, resolved together once every member is known (ResolveNames).</summary>
        public readonly List<NameSlot> Slots = new();
        public bool Resolved;
        /// <summary>C# constructor signatures shared by two or more initializers: none of them becomes the constructor.</summary>
        public readonly HashSet<string> CollidingCtorKeys = new(StringComparer.Ordinal);
        public readonly HashSet<string> CtorKeys = new(StringComparer.Ordinal);
        /// <summary>(name, labels) of every default-argument-reduced variant -> declarations producing it.</summary>
        public readonly Dictionary<string, HashSet<string>> VariantKeys = new(StringComparer.Ordinal);
    }

    sealed record P(TypeNode Type, string Label, string Internal, SymParam? Sym, int Index);

    List<P> Params(Decl d, int first)
    {
        var labels = d.Labels;
        var list = new List<P>();
        var n = d.Types.Count - first;
        var sym = d.Sym?.Params;
        for (int i = 0; i < n; i++)
        {
            var label = i < labels.Count ? labels[i] : "_";
            var sp = sym != null && sym.Count == n ? sym[i] : null;
            // a parameter without a name (`_ _: T`) gets one from its type, not argN
            var internalName = sp?.Internal is { Length: > 0 } s && s != "_" ? s : (label != "_" ? label : ApiReader.NameFromType(d.Types[first + i]));
            list.Add(new P(d.Types[first + i], label, internalName, sp, i));
        }
        return list;
    }

    static string VariantKey(Decl d, List<P> vps) =>
        (d.IsStatic ? "static " : "") + d.Kind + " " + d.Name + "(" + string.Concat(vps.Select(p => p.Label + ":")) + ")";

    /// <summary>Called once per owner: records the label sets of all variants of all overloads.</summary>
    void IndexVariants(Owner o, IEnumerable<Decl> decls)
    {
        foreach (var d in decls)
        {
            if (d.Kind == "Var") o.PropertyNames.Add((d.IsStatic ? "static " : "") + d.Name);
            if (d.Kind is not ("Function" or "Constructor")) continue;
            // Swift prefers a non-generic overload over a generic one, so generic overloads do not make a call ambiguous
            if (d.GenericSig != null && Regex.IsMatch(d.GenericSig, @"<(?!Self\b)")) continue;
            foreach (var vps in Variants(Params(d, 1)))
            {
                var k = VariantKey(d, vps);
                if (!o.VariantKeys.TryGetValue(k, out var set)) o.VariantKeys[k] = set = new HashSet<string>(StringComparer.Ordinal);
                set.Add(d.Usr);
            }
        }
    }

    /// <summary>A reduced variant whose call would name the same labels as another overload is ambiguous in Swift.</summary>
    static bool AmbiguousVariant(Owner o, Decl d, List<P> vps) =>
        o.VariantKeys.TryGetValue(VariantKey(d, vps), out var set) && set.Count > 1;

    static IEnumerable<List<P>> Variants(List<P> ps)
    {
        var defs = ps.Where(p => p.Type.HasDefaultArg).Select(p => p.Index).ToList();
        for (int k = defs.Count; k >= 0; k--)
            yield return ps.Where(p => !p.Type.HasDefaultArg || defs.IndexOf(p.Index) < k).ToList();
    }

    bool IsMainActor(Owner o, Decl d) =>
        (d.Sym?.IsMainActor == true || o.MainActor) && d.Sym?.IsNonisolated != true;

    string? Availability(Decl d)
    {
        if (d.IntroIOS == null) return null;
        return CompareVersion(d.IntroIOS, opt.MinIOS) > 0 ? $"@available(iOS {d.IntroIOS}, *)" : null;
    }

    /// <summary>
    /// Availability of a box type: its own, else the nearest enclosing type's. A nested type has no @available of its own
    /// when its parent has one (Firebase Auth's AuthStateChangesSequence.Iterator inside an iOS 18 type), but its box is a
    /// top-level class in the wrapper and needs the parent's.
    /// </summary>
    string? TypeAvailability(Decl d) => TypeAvailability(d, opt.MinIOS);

    internal static string? TypeAvailability(Decl d, string minIOS)
    {
        for (var x = d; x != null && x.Kind == "TypeDecl"; x = x.Parent)
            if (x.IntroIOS != null && CompareVersion(x.IntroIOS, minIOS) > 0) return $"@available(iOS {x.IntroIOS}, *)";
        return null;
    }

    static int CompareVersion(string a, string b)
    {
        var pa = a.Split('.').Select(x => int.TryParse(x, out var v) ? v : 0).ToArray();
        var pb = b.Split('.').Select(x => int.TryParse(x, out var v) ? v : 0).ToArray();
        for (int i = 0; i < Math.Max(pa.Length, pb.Length); i++)
        {
            var x = i < pa.Length ? pa[i] : 0; var y = i < pb.Length ? pb[i] : 0;
            if (x != y) return x.CompareTo(y);
        }
        return 0;
    }

    // ------------------------------------------------------------------ selectors and names

    string Selector(Owner o, string baseName, List<P> ps, bool async, bool throws, bool isInit, bool isStatic, string? prefixOverride = null)
    {
        var prefix = prefixOverride ?? o.SelPrefix;
        // a member of an extension of another module (SwiftAdditions): selectors of their own, so they never take or shift
        // a selector of the library's members (Unique), here or in a subclass box that inherits this box's selectors
        if (extMode) prefix = ExtPrefix + prefix;
        var b = baseName;
        if (!isInit && prefix.Length == 0 && Naming.IsReservedSelectorPiece(b)) b = "nb_" + b;
        else if (prefix.Length > 0) b = prefix + b;
        string sel;
        if (ps.Count == 0)
            sel = async ? b + "WithCompletion:" : throws ? b + "AndReturnError:" : b;
        else
        {
            var pieces = new List<string>();
            var p0 = ps[0];
            pieces.Add(b + (p0.Label != "_" ? (Prepositions.Contains(p0.Label) && !isInit ? "" : "With") + Naming.Cap(p0.Label) : isInit ? "With" + Naming.Cap(p0.Internal) : ""));
            for (int i = 1; i < ps.Count; i++) pieces.Add(ps[i].Label != "_" ? ps[i].Label : ps[i].Internal);
            if (async) pieces.Add("completion");
            else if (throws) pieces.Add("error");
            sel = string.Concat(pieces.Select(p => p + ":"));
        }
        return Unique(isStatic ? o.StatSel : o.InstSel, sel);
    }

    static readonly HashSet<string> Prepositions = new(StringComparer.Ordinal)
    {
        "for", "with", "from", "to", "in", "at", "on", "by", "of", "using", "into", "as", "after", "before", "like", "via", "within", "without", "over", "under",
    };

    static string Unique(HashSet<string> set, string sel)
    {
        var s = sel;
        int n = 2;
        while (set.Contains(s))
        {
            var colon = sel.IndexOf(':');
            s = colon < 0 ? sel + "_" + n : sel[..colon] + "_" + n + sel[colon..];
            n++;
        }
        set.Add(s);
        return s;
    }

    /// <summary>
    /// One C# member name. Names are not chosen while members are generated (that made them depend on declaration
    /// order: Alamofire `Request`, `Request2`, `Request3`); every member gets a slot, and ResolveNames picks the names
    /// of an owner once all its members are known (see there).
    /// </summary>
    internal sealed class NameSlot
    {
        public int Id;
        public string Base = "";        // name when it is unambiguous
        public string Qualifier = "";   // appended when the base name is ambiguous (argument labels)
        public string TypeQualifier = ""; // appended when the labels do not tell members apart (Swift parameter types)
        public string Types = "";       // C# parameter types (methods)
        public bool IsProp, IsStatic;
        public string Order = "";       // member id: deterministic tie-break of the last resort
        public string? Resolved;
        /// <summary>A member of an extension of another module (GenOptions.ExtensionModules): named after the type's own
        /// members, never changing them (ResolveNames, ExtensionNameClashes).</summary>
        public bool Ext;
    }

    /// <summary>Wrapper selector / Swift name prefix of the members of an extension of another module (SwiftAdditions).
    /// The library's members get nb_ / nbs_ or none, so a name with this prefix is never one of theirs.</summary>
    const string ExtPrefix = "nbx_";

    /// <summary>True while the members of an extension of another module are generated (GenOptions.ExtensionModules).</summary>
    bool extMode;
    /// <summary>The declaration (USR) whose generation created each extension member's name slot.</summary>
    readonly Dictionary<int, string> extSlotUsr = new();
    string extUsr = "";
    /// <summary>Name slots of methods with a bgen [Async] twin (name + "Async").</summary>
    readonly HashSet<int> asyncSlots = new();

    /// <summary>Wrapper (Swift) name prefix of a generated function or property: nb_ / nbs_, nbx_ / nbxs_ in extMode.</summary>
    string Fn(bool isStatic) => extMode ? (isStatic ? "nbxs_" : ExtPrefix) : (isStatic ? "nbs_" : "nb_");

    int slotSeq;
    readonly Dictionary<int, NameSlot> allSlots = new();

    static string SanitizeMember(Owner o, string baseName, bool prop)
    {
        var b = baseName;
        if (Naming.CSharpReservedMembers.Contains(b) || (o.IsExtension && Naming.CSharpReservedOnViews.Contains(b))) b = "Swift" + b;
        if (b == o.CsClass) b += prop ? "Value" : "Method";
        return b;
    }

    /// <summary>A method name placeholder, resolved by ResolveNames. qualifier: the argument labels (Pascal case).</summary>
    string CsMethodName(Owner o, string baseName, IEnumerable<string> csParamTypes, string qualifier, string order, bool isStatic = false, string typeQualifier = "")
    {
        var slot = new NameSlot { Id = ++slotSeq, Base = SanitizeMember(o, baseName, false), Qualifier = qualifier, TypeQualifier = typeQualifier, Types = string.Join(",", csParamTypes), Order = order, IsStatic = isStatic, Ext = extMode };
        if (extMode) extSlotUsr[slot.Id] = extUsr;
        o.Slots.Add(slot);
        allSlots[slot.Id] = slot;
        slotOwners[slot.Id] = o;
        return "\u0002" + slot.Id + "\u0002";
    }

    string CsPropName(Owner o, string baseName, string order, bool isStatic = false)
    {
        var slot = new NameSlot { Id = ++slotSeq, Base = SanitizeMember(o, baseName, true), IsProp = true, Order = order, IsStatic = isStatic, Ext = extMode };
        if (extMode) extSlotUsr[slot.Id] = extUsr;
        o.Slots.Add(slot);
        allSlots[slot.Id] = slot;
        slotOwners[slot.Id] = o;
        return "\u0002" + slot.Id + "\u0002";
    }

    /// <summary>The argument labels of a call as a name suffix: route(_:didStart:) -> DidStart. Without labels, the
    /// parameter names (authorization(_ value:) -> Value).</summary>
    static string LabelQualifier(IEnumerable<P> ps, string prefix = "", string baseName = "")
    {
        var list = ps.ToList();
        // a label that is only a preposition says nothing alone (maximumLength(for:) -> MaximumLengthFor): the parameter
        // name follows it (MaximumLengthForField); when that name only repeats the base name
        // (overrideDisplayInformation(ofStoredPaymentMethod:with displayInformation:)), the piece is left out
        string Piece(P p)
        {
            if (!Prepositions.Contains(p.Label) || p.Internal == p.Label || p.Internal == "_" || p.Internal.StartsWith("arg", StringComparison.Ordinal))
                return Naming.Pascal(p.Label);
            var name = Naming.Pascal(p.Internal);
            return baseName.Length > 0 && baseName.Contains(name, StringComparison.Ordinal) ? "" : Naming.Pascal(p.Label) + name;
        }
        var labelledPs = list.Where(p => p.Label != "_").ToList();
        var labelled = string.Concat(labelledPs.Select(Piece));
        // every labelled piece left out: the bare labels (updateEmail(to email:) -> UpdateEmailTo)
        if (labelled.Length == 0 && labelledPs.Count > 0) labelled = string.Concat(labelledPs.Select(p => Naming.Pascal(p.Label)));
        // no labels: the parameter names, except one the base name already ends with (applyActionCode(_ code:) adds nothing)
        if (labelled.Length == 0) labelled = string.Concat(list.Select(p => Naming.Pascal(p.Internal)).Where(n => baseName.Length == 0 || !baseName.EndsWith(n, StringComparison.Ordinal)));
        // a factory named by a preposition label needs no "With" (init(for:) -> CreateForX, not CreateWithForX)
        if (labelledPs.Count > 0 && Prepositions.Contains(labelledPs[0].Label)) prefix = "";
        return labelled.Length == 0 ? "" : prefix + labelled;
    }

    /// <summary>The Swift parameter types as a name suffix: set(property:value:) with [Int] -> ArrayOfInt.</summary>
    static string TypeQualifier(IEnumerable<P> ps) =>
        string.Concat(ps.Select(p => Naming.Pascal(StripModule(Unalias(p.Type).PrintedName).Replace("?", "Optional").Replace("[", "ArrayOf").Replace(":", "To"))));

    static bool IsProtocolOwner(Owner o) => o.Type?.Kind is TKind.Protocol or TKind.ObjcProtocol;

    /// <summary>
    /// C# names of one owner, independent of declaration order:
    /// - a property keeps its name; a static property with the name of an instance property gets the suffix Static;
    /// - a method keeps its name unless another method of the owner has the same name and the same C# parameter types,
    ///   or a property has that name (or, on a protocol, the name is Get/Set + a property name: bgen's accessors);
    ///   then every member of that group is named with its argument labels (RequestDidResumeTask). A library that adds
    ///   a colliding overload therefore renames the existing member (a compile error in the app) instead of silently
    ///   moving the old name to the new overload;
    /// - what still collides gets a numeric suffix in the order of the member ids (USRs), not of the declarations.
    /// </summary>
    void ResolveNames(Owner o)
    {
        if (o.Resolved) return;
        o.Resolved = true;
        // the type's own members first and alone, exactly as without extension members; then the members of extensions of
        // other modules among themselves (a name the type's own members hold is refused later: ExtensionNameClashes)
        ResolveGroup(o, o.Slots.Where(s => !s.Ext).ToList());
        var ext = o.Slots.Where(s => s.Ext).ToList();
        if (ext.Count > 0) ResolveGroup(o, ext);
    }

    void ResolveGroup(Owner o, List<NameSlot> slots)
    {
        var props = slots.Where(s => s.IsProp).ToList();
        var methods = slots.Where(s => !s.IsProp).ToList();
        var propNames = new HashSet<string>(StringComparer.Ordinal);
        foreach (var g in props.GroupBy(p => p.Base).OrderBy(g => g.Key, StringComparer.Ordinal))
        {
            var many = g.Select(x => x.IsStatic).Distinct().Count() > 1;
            foreach (var p in g.OrderBy(x => x.IsStatic).ThenBy(x => x.Order, StringComparer.Ordinal))
            {
                var n = many && p.IsStatic ? p.Base + "Static" : p.Base;
                var b = n; int k = 2;
                while (!propNames.Add(n)) n = b + k++;
                p.Resolved = n;
            }
        }
        bool Clash(string name) =>
            propNames.Contains(name) || IsProtocolOwner(o) && name.Length > 3 && (name.StartsWith("Get", StringComparison.Ordinal) || name.StartsWith("Set", StringComparison.Ordinal)) && propNames.Contains(name[3..]);
        foreach (var m in methods)
        {
            var ambiguous = Clash(m.Base) || methods.Any(x => x != m && x.Base == m.Base && x.Types == m.Types);
            if (!ambiguous) { m.Resolved = m.Base; continue; }
            // a qualifier that repeats the base name adds nothing (interceptor(_ interceptor:) -> not InterceptorInterceptor)
            var q = m.Qualifier;
            if (q.StartsWith(m.Base, StringComparison.Ordinal)) q = q[m.Base.Length..];
            // nothing left and a property of that name exists: the builder-style method that sets it gets With
            // (Request.interceptor property and interceptor(_:) -> Interceptor and WithInterceptor)
            m.Resolved = q.Length > 0 ? m.Base + q : Clash(m.Base) ? "With" + m.Base : m.Base + "Method";
        }
        // the labels did not tell them apart (the same labels, Swift types that meet in one C# type): add the Swift types
        foreach (var m in methods.Where(m => methods.Any(x => x != m && x.Resolved == m.Resolved && x.Types == m.Types)).ToList())
            if (m.TypeQualifier.Length > 0) m.Resolved += m.TypeQualifier;
        var taken = new HashSet<string>(StringComparer.Ordinal);
        foreach (var m in methods.OrderBy(x => x.Order, StringComparer.Ordinal).ThenBy(x => x.Types, StringComparer.Ordinal).ThenBy(x => x.Base, StringComparer.Ordinal))
        {
            var n = m.Resolved!;
            var b = n; int k = 2;
            while (Clash(n) || !taken.Add(n + "(" + m.Types + ")")) n = b + k++;
            m.Resolved = n;
        }
        // propNames also blocks methods; a property never yields to a method
    }

    /// <summary>Replaces the name placeholders of resolved owners; drops an [Async] marker whose XAsync name is taken.</summary>
    string ApplyNames(string line)
    {
        if (line.StartsWith('\u0003'))
        {
            // \u0003<slot>\u0003[Async]: bgen adds <Name>Async; leave it out when the owner already has that name
            var end = line.IndexOf('\u0003', 1);
            var slot = allSlots[int.Parse(line[1..end])];
            var name = slot.Resolved!;
            var owner = slotOwners[slot.Id];
            // the type's own members are judged among themselves only (as without extension members)
            if (owner.Slots.Any(x => (slot.Ext || !x.Ext) && x.Resolved == name + "Async")) return "";
            line = line[(end + 1)..];
        }
        int i;
        while ((i = line.IndexOf('\u0002')) >= 0)
        {
            var j = line.IndexOf('\u0002', i + 1);
            var id = int.Parse(line[(i + 1)..j]);
            line = line[..i] + allSlots[id].Resolved + line[(j + 1)..];
        }
        return line;
    }

    readonly Dictionary<int, Owner> slotOwners = new();

    /// <summary>Name of the trailing out NSError parameter that does not collide with a library parameter.</summary>
    static string ErrorName(List<string> csParams)
    {
        var names = csParams.Select(p => p.Split(' ').Last()).ToHashSet(StringComparer.Ordinal);
        var n = "error";
        while (names.Contains(n)) n = "out" + Naming.Cap(n);
        return n;
    }

    /// <summary>Name of the generated completion parameter that does not collide with a library parameter (Firebase
    /// Messaging `subscribe(toTopic:completion:)` as an async twin got two parameters named completion: CS0100).</summary>
    internal static string CompletionName(List<string> csParams)
    {
        var names = csParams.Select(p => p.Split(' ').Last()).ToHashSet(StringComparer.Ordinal);
        var n = "completion";
        while (names.Contains(n)) n = "nb" + Naming.Cap(n);
        return n;
    }

    static string ParamAttrs(Mapped m)
    {
        var a = new List<string>();
        if (m.CsNullable) a.Add("NullAllowed");
        if (m.BindAs != null) a.Add($"BindAs (typeof ({m.BindAs}))");
        return a.Count == 0 ? "" : "[" + string.Join(", ", a) + "] ";
    }

    static string ReturnAttrs(Mapped m, bool nullable)
    {
        var a = new List<string>();
        if (nullable) a.Add("NullAllowed");
        if (m.BindAs != null) a.Add($"BindAs (typeof ({m.BindAs}))");
        return a.Count == 0 ? "" : "[return: " + string.Join(", ", a) + "]";
    }

    static List<string> CsParams(List<P> ps, List<Mapped> ms)
    {
        var used = new HashSet<string>(StringComparer.Ordinal);
        var r = new List<string>();
        for (int i = 0; i < ps.Count; i++)
        {
            var n = Naming.Camel(ps[i].Internal);
            var b = n;
            int k = 2;
            while (!used.Add(n)) n = b + k++;
            r.Add(ParamAttrs(ms[i]) + ms[i].Cs + " " + Naming.CsId(n));
        }
        return r;
    }

    string SwiftParamDecl(List<P> ps, List<Mapped> ms) =>
        string.Join(", ", ps.Select((p, i) => $"{(p.Label == "_" ? "_" : Naming.SwiftLabel(p.Label))} a{i}: {ms[i].Swift}"));

    static string CallArgs(List<P> ps, List<Mapped> ms) =>
        string.Join(", ", ps.Select((p, i) => (p.Label == "_" ? "" : Naming.SwiftLabel(p.Label) + ": ") + ms[i].In!("a" + i)));

    string Recv(Owner o, Decl d) => d.IsStatic || o.Type == null ? o.Stat : o.Inst;

    string CallTarget(Owner o, Decl d)
    {
        var r = Recv(o, d);
        return r.Length == 0 ? Naming.SwiftId(d.Name) : r + "." + Naming.SwiftId(d.Name);
    }

    List<Mapped> MapParams(List<P> ps, MapCtx ctx)
    {
        var ms = new List<Mapped>();
        foreach (var p in ps)
        {
            if (p.Sym?.InOut == true || p.Type.ParamValueOwnership == "InOut") throw new MapException("inout parameter");
            if (p.Sym?.Variadic == true) throw new MapException("variadic parameter");
            var t = Unalias(p.Type);
            if (p.Sym?.TypeText.Contains("@autoclosure") == true && t.Kind == "TypeFunc" && t.Children.Count > 0)
            {
                // @autoclosure () -> T: the wrapper takes a T; the argument expression becomes the autoclosure
                var am = Map(t.Children[0], ctx.With(false));
                if (am.In == null || am.IsVoid) throw new MapException("autoclosure value cannot be converted");
                ms.Add(am);
                continue;
            }
            bool isClosure = t.Kind == "TypeFunc";
            if (isClosure && p.Sym == null) throw new MapException("closure parameter without symbol-graph information");
            var m = Map(p.Type, ctx.With(isClosure && p.Sym!.Escaping));
            if (m.In == null) throw new MapException($"parameter type {StripModule(p.Type.PrintedName)} cannot be converted into the library type");
            if (m.IsVoid) throw new MapException("Void parameter");
            ms.Add(m);
        }
        return ms;
    }

    MapCtx CtxFor(Decl d)
    {
        var ctx = new MapCtx();
        var sig = d.GenericSig;
        if (sig == null) return ctx;
        // <Key where Key : Swift.Hashable>  -> Key erased to AnyHashable
        var m = Regex.Match(sig, @"^<(.*?)(?: where (.*))?>$");
        if (!m.Success) throw new MapException("generic method");
        // parameters of the enclosing generic type are fixed by the instantiation being generated (subst)
        var names = m.Groups[1].Value.Split(',').Select(x => x.Trim()).Where(x => x.Length > 0 && x != "Self" && !(subst?.ContainsKey(x) ?? false)).ToList();
        if (names.Count == 0) return ctx;
        var reqs = m.Groups[2].Success ? m.Groups[2].Value.Split(',').Select(x => x.Trim()).ToList() : new List<string>();
        foreach (var n in names)
        {
            var mine = reqs.Where(r => r.StartsWith(n + " :", StringComparison.Ordinal)).ToList();
            if (mine.Count != 1 || mine[0] != n + " : Swift.Hashable") throw new MapException("generic method");
            ctx.Erasable.Add(n);
        }
        if (reqs.Any(r => !names.Any(n => r.StartsWith(n + " :", StringComparison.Ordinal)) && !r.StartsWith("Self", StringComparison.Ordinal)
                          && !(subst?.Keys.Any(k => r.StartsWith(k + " ", StringComparison.Ordinal) || r.StartsWith(k + ".", StringComparison.Ordinal)) ?? false)))
            throw new MapException("generic method");
        return ctx;
    }

    // ------------------------------------------------------------------ functions

    List<SwiftMember> GenFunction(Owner o, Decl d, List<string> reasons)
    {
        var res = new List<SwiftMember>();
        if (d.Sym == null) { reasons.Add("no symbol-graph entry"); return res; }
        if (o.StaticOnly && !d.IsStatic) { reasons.Add("instance member of a payload-free enum (no rule)"); return res; }
        if (o.Type?.Kind == TKind.GenericAncestorClass && !d.IsStatic) { reasons.Add("instance member of a class with a generic ancestor (no rule)"); return res; }
        bool async = d.Sym.IsAsync || (o.Actor && !d.IsStatic && !d.Sym.IsNonisolated);
        int vi = 0;
        foreach (var vps in Variants(Params(d, 1)))
        {
            var id = d.Usr + "#" + vi++;
            if (opt.DroppedSwift.Contains(id)) continue;
            if (vi > 1 && AmbiguousVariant(o, d, vps)) { reasons.Add("ambiguous with another overload once default arguments are omitted"); continue; }
            if (vi > 1 && vps.Count == 0 && o.PropertyNames.Contains((d.IsStatic ? "static " : "") + d.Name)) { reasons.Add("zero-argument variant has the name of a property"); continue; }
            fresh = 0;
            try
            {
                var ctx = CtxFor(d);
                var ms = MapParams(vps, ctx);
                var retCtx = new MapCtx();
                var ret = Map(d.Types[0], retCtx);
                res.Add(async ? AsyncMethod(o, d, id, vps, ms, ret) : SyncMethod(o, d, id, vps, ms, ret));
            }
            catch (MapException e) { reasons.Add(e.Message); if (e.Cascade) cascadeIds.Add(id); }
        }
        return res;
    }

    readonly HashSet<string> cascadeIds = new(StringComparer.Ordinal);

    SwiftMember SyncMethod(Owner o, Decl d, string id, List<P> vps, List<Mapped> ms, Mapped ret)
    {
        bool isStatic = d.IsStatic || o.Type == null;
        if (ret.Out == null) throw new MapException($"return type {StripModule(d.Types[0].PrintedName)} cannot be converted");
        // a checked parameter conversion can fail: the wrapper then throws before the library is called
        bool throws = d.Throwing || ms.Any(x => x.InThrows);
        // nil is the Objective-C error signal, so a throwing function with an optional result reports its error
        // through an explicit NSError out-parameter instead (nil + no error = a legal nil result)
        bool explicitError = throws && Unalias(d.Types[0]).Name is "Optional" or "ImplicitlyUnwrappedOptional";
        var r = ret;
        if (throws && !explicitError && !ret.IsVoid && !ret.Obj)
        {
            if (ret.NumberAccessor == null) throw new MapException("throwing function returning a non-object value");
            var sw = ret.ScalarSwift;
            r = new Mapped { Swift = "NSNumber", Cs = "global::Foundation.NSNumber", Obj = true, BindAs = ret.Cs + "?", Out = e => sw == "CGFloat" ? $"NSNumber(value: Double({e}))" : $"NSNumber(value: {e})" };
        }
        var sel = Selector(o, d.Name, vps, false, throws, false, isStatic);
        var m = new SwiftMember { Id = id, Usr = d.Usr, Selector = sel };
        foreach (var x in ms) m.Deps.UnionWith(x.Deps);
        m.Deps.UnionWith(r.Deps);
        var ma = IsMainActor(o, d) ? "@MainActor " : "";
        var av = Availability(d);
        if (av != null) m.Swift.Add(av);
        var name = SwiftFuncName(o, Fn(isStatic) + d.Name, isStatic, SwiftParamDecl(vps, ms));
        // [Async] only for a trailing escaping closure named like a completion handler, and that closure is guarded so
        // that a second call is ignored: bgen completes its Task with SetResult, which throws inside a native callback
        // when the library calls the closure again (Amplitude `apply(closure:)` calls it once per plugin)
        bool asyncable = r.IsVoid && !throws && vps.Count > 0 && ms[^1].IsClosure && IsAsyncableBlock(ms[^1]) && ms[^1].In != null
                         && ms[^1].Swift.StartsWith("@escaping", StringComparison.Ordinal) && IsCompletionParam(vps[^1]) && LibArity(vps[^1].Type) is >= 0 and <= 2;
        if (asyncable)
        {
            usesOnce = true;
            var last = ms[^1];
            var arity = LibArity(vps[^1].Type);
            ms = ms.Take(ms.Count - 1).Append(new Mapped
            {
                Swift = last.Swift, Cs = last.Cs, Obj = last.Obj, IsClosure = true, CsNullable = last.CsNullable,
                In = x => $"nbOnce{arity}({last.In!(x)})", Out = last.Out,
            }).ToList();
        }
        var call = $"{CallTarget(o, d)}({CallArgs(vps, ms)})";
        var tryKw = d.Throwing ? "try " : "";
        if (explicitError)
        {
            var pdecl = SwiftParamDecl(vps, ms);
            m.Swift.Add($"@objc({sel}) {ma}public {(isStatic ? "static " : "")}func {name}({pdecl}{(pdecl.Length > 0 ? ", " : "")}error nbError: NSErrorPointer) -> {r.Swift} {{");
            m.Swift.Add($"    do {{ let nbr = {tryKw}{call}; return {r.Out!("nbr")} }}");
            m.Swift.Add("    catch { nbError?.pointee = error as NSError; return nil }");
            m.Swift.Add("}");
        }
        else
        {
            m.Swift.Add($"@objc({sel}) {ma}public {(isStatic ? "static " : "")}func {name}({SwiftParamDecl(vps, ms)}){(throws ? " throws" : "")}{(r.IsVoid ? "" : " -> " + r.Swift)} {{");
            if (r.IsVoid) m.Swift.Add($"    {tryKw}{call}");
            else
            {
                m.Swift.Add($"    let nbr = {tryKw}{call}");
                m.Swift.Add($"    return {r.Out!("nbr")}");
            }
            m.Swift.Add("}");
        }

        // C#
        var csParams = CsParams(vps, ms);
        var csTypes = ms.Select(x => x.Cs).ToList();
        if (throws) { csParams.Add($"out global::Foundation.NSError {ErrorName(csParams)}"); csTypes.Add("out NSError"); }
        var baseName = Naming.Pascal(d.Name);
        if (o.Type?.Kind == TKind.Protocol) baseName = ProtocolMethodName(d);
        var csName = CsMethodName(o, baseName, csTypes, LabelQualifier(vps, "", baseName), id, isStatic, TypeQualifier(vps));
        if (isStatic) m.Cs.Add("[Static]");
        var csRet = r.IsVoid ? (throws ? "bool" : "void") : r.Cs;
        if (asyncable) { m.Cs.Add("\u0003" + SlotId(csName) + "\u0003[Async]"); asyncSlots.Add(SlotId(csName)); }
        m.Cs.Add($"[Export (\"{sel}\")]");
        if (!r.IsVoid && ReturnAttrs(r, r.CsNullable || throws) is { Length: > 0 } ra) m.Cs.Add(ra);
        m.Cs.Add($"{csRet} {csName} ({string.Join(", ", csParams)});");
        return m;
    }

    static readonly HashSet<string> CompletionNames = new(StringComparer.Ordinal) { "completion", "completionHandler" };

    /// <summary>Swift's naming convention for a callback that is called exactly once (the API design guidelines and
    /// Apple's own async translation use completion / completionHandler). Other trailing closures (handlers, observers,
    /// `apply(closure:)`) may be called any number of times and get no [Async] variant.</summary>
    static bool IsCompletionParam(P p) => CompletionNames.Contains(p.Label) || CompletionNames.Contains(p.Internal);

    /// <summary>Number of parameters of a library closure type (-1 when it is not a closure).</summary>
    static int LibArity(TypeNode t)
    {
        t = Unalias(t);
        if (t.Kind != "TypeFunc") return -1;
        if (t.Children.Count < 2) return 0;
        var p = t.Children[1];
        if (p.Name == "Void" || p.PrintedName == "()") return 0;
        if (p.Name == "Tuple") return p.Children.Count;
        return 1;
    }

    /// <summary>Wrapper function name, unique per Swift signature: two library overloads can meet in one wrapper signature
    /// once their parameters are checked collections (Amplitude set(property:value:) for [Int] and [Double], both [Any]).</summary>
    static string SwiftFuncName(Owner o, string name, bool isStatic, string pdecl)
    {
        var n = name;
        int k = 2;
        while (!o.SwiftNames.Add((isStatic ? "static " : "") + n + "(" + pdecl + ")")) n = name + "_" + k++;
        return n;
    }

    static int SlotId(string token) => int.Parse(token.Trim('\u0002'));

    bool usesOnce, usesOnMain, usesResume, usesReleased;

    static bool IsAsyncableBlock(Mapped m)
    {
        if (!m.Cs.StartsWith("global::System.Action", StringComparison.Ordinal) || m.CsNullable) return false;
        var lt = m.Cs.IndexOf('<');
        if (lt < 0) return true;
        var args = SplitTopLevel(m.Cs[(lt + 1)..^1]);
        return args.Count <= 1 || (args.Count == 2 && args[1] == "global::Foundation.NSError");
    }

    static List<string> SplitTopLevel(string s)
    {
        var r = new List<string>();
        int depth = 0, start = 0;
        for (int i = 0; i < s.Length; i++)
        {
            if (s[i] == '<') depth++;
            else if (s[i] == '>') depth--;
            else if (s[i] == ',' && depth == 0) { r.Add(s[start..i].Trim()); start = i + 1; }
        }
        r.Add(s[start..].Trim());
        return r;
    }

    SwiftMember AsyncMethod(Owner o, Decl d, string id, List<P> vps, List<Mapped> ms, Mapped ret)
    {
        bool isStatic = d.IsStatic || o.Type == null;
        bool throws = d.Throwing;
        if (!throws && ms.Any(x => x.InThrows)) throw new MapException("checked collection parameter of a non-throwing async function (no rule)");
        Mapped? rv = null;
        if (!ret.IsVoid)
        {
            rv = throws ? MapOptional(d.Types[0], new MapCtx()) : ret;
            if (rv.Out == null) throw new MapException("async result cannot be converted");
        }
        string compSwift, compCs;
        if (throws)
        {
            compSwift = rv != null ? $"@escaping ({rv.Swift}, NSError?) -> Void" : "@escaping (NSError?) -> Void";
            compCs = rv != null ? $"global::System.Action<{rv.Cs}, global::Foundation.NSError>" : "global::System.Action<global::Foundation.NSError>";
        }
        else
        {
            compSwift = rv != null ? $"@escaping ({rv.Swift}) -> Void" : "@escaping () -> Void";
            compCs = rv != null ? $"global::System.Action<{rv.Cs}>" : "global::System.Action";
        }
        var sel = Selector(o, d.Name, vps, true, throws, false, isStatic);
        var m = new SwiftMember { Id = id, Usr = d.Usr, Selector = sel };
        foreach (var x in ms) m.Deps.UnionWith(x.Deps);
        if (rv != null) m.Deps.UnionWith(rv.Deps);
        var av = Availability(d);
        if (av != null) m.Swift.Add(av);
        var name = SwiftFuncName(o, Fn(isStatic) + d.Name, isStatic, SwiftParamDecl(vps, ms));
        var pdecl = SwiftParamDecl(vps, ms);
        m.Swift.Add($"@objc({sel}) public {(isStatic ? "static " : "")}func {name}({pdecl}{(pdecl.Length > 0 ? ", " : "")}nbCompletion: {compSwift}) {{");
        var call = $"{CallTarget(o, d)}({CallArgs(vps, ms)})";
        m.Swift.Add("    Task {");
        if (throws)
        {
            m.Swift.Add("        do {");
            if (rv != null)
            {
                m.Swift.Add($"            let nbr = try await {call}");
                m.Swift.Add($"            nbCompletion({rv.Out!("Optional(nbr)")}, nil)");
                m.Swift.Add("        } catch { nbCompletion(nil, error as NSError) }");
            }
            else
            {
                m.Swift.Add($"            try await {call}");
                m.Swift.Add("            nbCompletion(nil)");
                m.Swift.Add("        } catch { nbCompletion(error as NSError) }");
            }
        }
        else if (rv != null)
        {
            m.Swift.Add($"        let nbr = await {call}");
            m.Swift.Add($"        nbCompletion({rv.Out!("nbr")})");
        }
        else
        {
            m.Swift.Add($"        await {call}");
            m.Swift.Add("        nbCompletion()");
        }
        m.Swift.Add("    }");
        m.Swift.Add("}");

        var csParams = CsParams(vps, ms);
        csParams.Add(compCs + " " + CompletionName(csParams));
        var csName = CsMethodName(o, Naming.Pascal(d.Name), ms.Select(x => x.Cs).Append(compCs), LabelQualifier(vps, "", Naming.Pascal(d.Name)), id, isStatic, TypeQualifier(vps));
        if (isStatic) m.Cs.Add("[Static]");
        m.Cs.Add("\u0003" + SlotId(csName) + "\u0003[Async]");
        asyncSlots.Add(SlotId(csName));
        m.Cs.Add($"[Export (\"{sel}\")]");
        m.Cs.Add($"void {csName} ({string.Join(", ", csParams)});");
        return m;
    }

    // ------------------------------------------------------------------ properties

    TypeNode VarType(Decl d)
    {
        var t = d.Types.Count > 0 ? d.Types[0] : null;
        if (t == null || t.Name is "WeakStorage" or "UnownedStorage")
            return d.AccessorType ?? throw new MapException("property without type");
        return t;
    }

    List<SwiftMember> GenProperty(Owner o, Decl d, List<string> reasons)
    {
        var res = new List<SwiftMember>();
        var id = d.Usr + "#0";
        if (opt.DroppedSwift.Contains(id)) return res;
        fresh = 0;
        try
        {
            bool isStatic = d.IsStatic || o.Type == null;
            if (o.StaticOnly && !isStatic) throw new MapException("instance member of a payload-free enum (no rule)");
            if (o.Type?.Kind == TKind.GenericAncestorClass && !isStatic) throw new MapException("instance member of a class with a generic ancestor (no rule)");
            if (d.Sym?.IsAsync == true) throw new MapException("async property");
            if (o.Actor && !isStatic && d.Sym?.IsNonisolated != true) throw new MapException("actor-isolated property");
            var t = VarType(d);
            var m = Map(t, new MapCtx());
            if (m.Out == null) throw new MapException($"property type {StripModule(t.PrintedName)} cannot be converted");
            if (m.IsVoid) throw new MapException("Void property");
            bool settable = d.HasSetter && !d.IsLet;
            // a property setter cannot report a failed check: the property is read-only in C# and a checked setter
            // method SetX(value, out NSError) is generated instead
            bool checkedSetter = settable && m.In != null && m.InThrows && m.Protocol == null;
            if (settable && (m.In == null || m.InThrows)) settable = false;
            bool mainActor = IsMainActor(o, d);
            var recv = Recv(o, d);
            var target = recv.Length == 0 ? Naming.SwiftId(d.Name) : recv + "." + Naming.SwiftId(d.Name);
            var getter = (extMode ? ExtPrefix + o.SelPrefix : o.SelPrefix.Length > 0 ? o.SelPrefix : Naming.IsReservedSelectorPiece(d.Name) ? "nb_" : "") + d.Name;
            var set = isStatic ? o.StatSel : o.InstSel;
            getter = Unique(set, getter);
            if (settable) set.Add("set" + Naming.Cap(getter) + ":");
            var sm = new SwiftMember { Id = id, Usr = d.Usr, Selector = getter };
            sm.Deps.UnionWith(m.Deps);
            var av = Availability(d);
            if (av != null) sm.Swift.Add(av);
            var name = Fn(isStatic) + d.Name;
            var ma = mainActor ? "@MainActor " : "";
            var st = isStatic ? "static " : "";
            if (m.Protocol != null && settable)
            {
                if (isStatic) throw new MapException("static protocol-typed property (no rule)");
                // weak / unowned in the library: the adapter belongs to the .NET object (nbIn_P), so the library sees nil
                // once that object is released instead of calling an adapter whose target is gone (A1)
                bool weak = d.Ownership is 1 or 2 || d.Sym?.IsWeak == true;
                sm.Swift.Add($"@objc({getter}) {ma}public {st}var {name}: {m.Swift} {{");
                sm.Swift.Add($"    get {{ {m.Out("" + target)} }}");
                var conv = m.OptionalProtocol
                    ? $"newValue.map {{ nbv in nbIn_{m.Protocol.SwiftName}(nbv, weak: {(weak ? "true" : "false")}) }}"
                    : $"nbIn_{m.Protocol.SwiftName}(newValue, weak: {(weak ? "true" : "false")})";
                sm.Swift.Add($"    set {{ {target} = {conv} }}");
                sm.Swift.Add("}");
            }
            else if (m.StructBox != null && settable)
            {
                // nested struct: the child box reads and writes through this property (write-back); on a main-actor
                // owner the box's reads and writes run on the main actor (synchronously, hopping there if needed), so
                // `x.Config.Title = "a"` changes x as it does on other owners (A9)
                var cap = isStatic ? "" : "[self] ";
                var selfTarget = isStatic ? target : (o.IsExtension ? "self." : o.Inst + ".") + Naming.SwiftId(d.Name);
                sm.Swift.Add($"@objc({getter}) {ma}public {st}var {name}: {m.Swift} {{");
                if (mainActor)
                {
                    usesOnMain = true;
                    var getMain = isStatic ? $"{{ nbOnMainGet {{ {selfTarget} }} }}" : $"{{ {cap}in nbOnMainGet {{ {selfTarget} }} }}";
                    sm.Swift.Add($"    get {{ {m.StructBox.SwiftName}(nbGet: {getMain}, nbSet: {{ {cap}nbv in nbOnMain {{ {selfTarget} = nbv }} }}) }}");
                }
                else
                {
                    var getClosure = isStatic ? $"{{ {selfTarget} }}" : $"{{ {cap}in {selfTarget} }}";
                    sm.Swift.Add($"    get {{ {m.StructBox.SwiftName}(nbGet: {getClosure}, nbSet: {{ {cap}nbv in {selfTarget} = nbv }}) }}");
                }
                sm.Swift.Add($"    set {{ {target} = {m.In!("newValue")} }}");
                sm.Swift.Add("}");
            }
            else
            {
                sm.Swift.Add($"@objc({getter}) {ma}public {st}var {name}: {m.Swift} {{");
                sm.Swift.Add($"    get {{ {m.Out(target)} }}");
                if (settable) sm.Swift.Add($"    set {{ {target} = {m.In!("newValue")} }}");
                sm.Swift.Add("}");
            }
            var csName = CsPropName(o, Naming.Pascal(d.Name), id, isStatic);
            var attrs = new List<string>();
            if (isStatic) attrs.Add("Static");
            if (m.CsNullable) attrs.Add("NullAllowed");
            if (m.BindAs != null) attrs.Add($"BindAs (typeof ({m.BindAs}))");
            var sem = m.Protocol != null || m.IsObjcProtocol ? (d.Ownership == 1 || d.Sym?.IsWeak == true ? ", ArgumentSemantic.Weak" : ", ArgumentSemantic.Strong") : "";
            attrs.Add($"Export (\"{getter}\"{sem})");
            sm.Cs.Add($"[{string.Join(", ", attrs)}]");
            sm.Cs.Add($"{m.Cs} {csName} {{ get; {(settable ? "set; " : "")}}}");
            if (checkedSetter)
            {
                var setSel = Unique(set, (extMode ? ExtPrefix : "") + (o.SelPrefix.Length > 0 ? o.SelPrefix : "") + "setChecked" + Naming.Cap(d.Name) + ":error:");
                sm.Swift.Add($"@objc({setSel}) {ma}public {st}func {Fn(isStatic)}setChecked_{d.Name}(_ nbv: {m.Swift}) throws {{ {target} = {m.In!("nbv")} }}");
                if (isStatic) sm.Cs.Add("[Static]");
                sm.Cs.Add($"[Export (\"{setSel}\")]");
                sm.Cs.Add($"bool {CsMethodName(o, "Set" + Naming.Pascal(d.Name), new[] { m.Cs, "out NSError" }, "", id + "set", isStatic)} ({ParamAttrs(m)}{m.Cs} value, out global::Foundation.NSError error);");
            }
            res.Add(sm);
        }
        catch (MapException e) { reasons.Add(e.Message); if (e.Cascade) cascadeIds.Add(id); }
        return res;
    }

    // ------------------------------------------------------------------ subscripts

    List<SwiftMember> GenSubscript(Owner o, Decl d, List<string> reasons)
    {
        var res = new List<SwiftMember>();
        var id = d.Usr + "#0";
        if (opt.DroppedSwift.Contains(id)) return res;
        fresh = 0;
        try
        {
            if (o.Type == null || o.StaticOnly || o.Type.Kind == TKind.GenericAncestorClass) throw new MapException("subscript on a static holder");
            if (d.GenericSig != null) throw new MapException("generic subscript");
            if (o.Actor) throw new MapException("actor-isolated subscript");
            bool isStatic = d.IsStatic;
            var ps = Params(d, 1);
            var ms = MapParams(ps, new MapCtx());
            if (ms.Any(x => x.InThrows)) throw new MapException("checked collection subscript index (no rule)");
            var ret = Map(d.Types[0], new MapCtx());
            if (ret.Out == null || ret.IsVoid) throw new MapException("subscript type cannot be converted");
            bool settable = d.HasSetter && ret.In != null && !ret.InThrows;
            var sel = Selector(o, "subscript", ps, false, false, false, isStatic);
            var sm = new SwiftMember { Id = id, Usr = d.Usr, Selector = sel };
            foreach (var x in ms) sm.Deps.UnionWith(x.Deps);
            sm.Deps.UnionWith(ret.Deps);
            var recv = Recv(o, d);
            var args = CallArgs(ps, ms);
            var ma = IsMainActor(o, d) ? "@MainActor " : "";
            var st = isStatic ? "static " : "";
            sm.Swift.Add($"@objc({sel}) {ma}public {st}func {(extMode ? ExtPrefix : "nb_")}subscript({SwiftParamDecl(ps, ms)}) -> {ret.Swift} {{");
            sm.Swift.Add($"    return {ret.Out($"{recv}[{args}]")}");
            sm.Swift.Add("}");
            var csParams = CsParams(ps, ms);
            if (isStatic) sm.Cs.Add("[Static]");
            sm.Cs.Add($"[Export (\"{sel}\")]");
            if (ReturnAttrs(ret, ret.CsNullable) is { Length: > 0 } ra) sm.Cs.Add(ra);
            sm.Cs.Add($"{ret.Cs} {CsMethodName(o, "GetItem", ms.Select(x => x.Cs), LabelQualifier(ps), id, isStatic)} ({string.Join(", ", csParams)});");
            if (settable)
            {
                var setSel = Selector(o, "setSubscript", ps.Append(new P(d.Types[0], "value", "value", null, ps.Count)).ToList(), false, false, false, isStatic);
                sm.Swift.Add($"@objc({setSel}) {ma}public {st}func {(extMode ? ExtPrefix : "nb_")}setSubscript({SwiftParamDecl(ps, ms)}{(ps.Count > 0 ? ", " : "")}value nbValue: {ret.Swift}) {{");
                sm.Swift.Add($"    {recv}[{args}] = {ret.In!("nbValue")}");
                sm.Swift.Add("}");
                var csp = CsParams(ps, ms);
                csp.Add(ParamAttrs(ret) + ret.Cs + " value");
                if (isStatic) sm.Cs.Add("[Static]");
                sm.Cs.Add($"[Export (\"{setSel}\")]");
                sm.Cs.Add($"void {CsMethodName(o, "SetItem", ms.Select(x => x.Cs).Append(ret.Cs), LabelQualifier(ps), id + "set", isStatic)} ({string.Join(", ", csp)});");
            }
            res.Add(sm);
        }
        catch (MapException e) { reasons.Add(e.Message); if (e.Cascade) cascadeIds.Add(id); }
        return res;
    }

    // ------------------------------------------------------------------ initializers

    List<SwiftMember> GenConstructor(Owner o, Decl d, List<string> reasons)
    {
        var res = new List<SwiftMember>();
        var t = o.Type;
        if (t == null || o.StaticOnly) { reasons.Add("initializer of a payload-free enum (no rule)"); return res; }
        if (d.Sym?.IsAsync == true) { reasons.Add("async initializer"); return res; }
        if (t.Kind is TKind.Protocol or TKind.ProtoBox) { reasons.Add("protocol initializer requirement"); return res; }
        bool failable = d.Types.Count > 0 && d.Types[0].Name is "Optional" or "ImplicitlyUnwrappedOptional";
        int vi = 0;
        foreach (var vps in Variants(Params(d, 1)))
        {
            var id = d.Usr + "#" + vi++;
            if (opt.DroppedSwift.Contains(id)) continue;
            if (vi > 1 && AmbiguousVariant(o, d, vps)) { reasons.Add("ambiguous with another overload once default arguments are omitted"); continue; }
            fresh = 0;
            try
            {
                var ms = MapParams(vps, CtxFor(d));
                // a throwing init() cannot override NSObject.init(): it becomes a factory like a failable one. An initializer
                // of an extension of another module (SwiftAdditions) is always a factory: an `init` of the box could take
                // the constructor signature or the init selector of the type's own initializers, or of a subclass box's
                bool factory = extMode || t.Kind is TKind.ObjcClass or TKind.GenericAncestorClass || failable || (vps.Count == 0 && d.Throwing);
                var sm = factory ? Factory(o, d, id, vps, ms, failable) : BoxInit(o, d, id, vps, ms);
                res.Add(sm);
            }
            catch (MapException e) { reasons.Add(e.Message); if (e.Cascade) cascadeIds.Add(id); }
        }
        return res;
    }

    /// <summary>
    /// Before the initializers of a box are generated: the C# constructor signatures that two or more of them would
    /// share (Ticket `init(token:)` / `init(secret:)`, both (string)). Uses the same filters and mapping as GenConstructor.
    /// </summary>
    void PlanConstructors(Owner o, IEnumerable<Decl> members)
    {
        var t = o.Type;
        if (t == null || o.StaticOnly || t.Kind is not (TKind.ClassBox or TKind.StructBox or TKind.PayloadEnum)) return;
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var d in members)
        {
            if (d.Kind != "Constructor" || ExclusionReason(d) != null || d.Sym?.IsAsync == true) continue;
            if (d.Types.Count > 0 && d.Types[0].Name is "Optional" or "ImplicitlyUnwrappedOptional") continue;
            int vi = 0;
            foreach (var vps in Variants(Params(d, 1)))
            {
                var id = d.Usr + "#" + vi++;
                if (opt.DroppedSwift.Contains(id)) continue;
                if (vi > 1 && AmbiguousVariant(o, d, vps)) continue;
                fresh = 0;
                try
                {
                    var ms = MapParams(vps, CtxFor(d));
                    bool throws = d.Throwing || ms.Any(x => x.InThrows);
                    if (vps.Count == 0) continue;   // init() / init() throws: the default constructor or a factory
                    var key = "Constructor(" + string.Join(",", ms.Select(x => x.Cs).Concat(throws ? new[] { "out NSError" } : Array.Empty<string>())) + ")";
                    counts[key] = counts.GetValueOrDefault(key) + 1;
                }
                catch (MapException) { }
            }
        }
        foreach (var (k, n) in counts) if (n > 1) o.CollidingCtorKeys.Add(k);
    }

    SwiftMember BoxInit(Owner o, Decl d, string id, List<P> vps, List<Mapped> ms)
    {
        var t = o.Type!;
        var call = $"{t.LibName}({CallArgs(vps, ms)})";
        var tryKw = d.Throwing ? "try " : "";
        bool throws = d.Throwing || ms.Any(x => x.InThrows);
        var sm = new SwiftMember { Id = id, Usr = d.Usr };
        foreach (var x in ms) sm.Deps.UnionWith(x.Deps);
        var av = Availability(d);
        if (av != null) sm.Swift.Add(av);
        var ma = IsMainActor(o, d) ? "@MainActor " : "";
        var body = t.Kind == TKind.ClassBox ? $"self.init(nbInner: {tryKw}{call}); {t.SwiftName}.nbRegister(self)" : $"self.init(nbValue: {tryKw}{call})";
        if (vps.Count == 0 && !throws)
        {
            if (!o.InstSel.Add("init")) throw new MapException("duplicate default initializer");
            sm.Selector = "init";
            // a subclass box's base has no designated init() to override (its designated initializer is init(nbInner:))
            sm.Swift.Add($"@objc {ma}public {(t.BoxBase == null ? "override " : "")}convenience init() {{ {body} }}");
            t.HasDefaultInit = true;
            return sm;   // the C# default constructor is generated by bgen
        }
        var csParams = CsParams(vps, ms);
        var csTypes = ms.Select(x => x.Cs).ToList();
        if (throws) { csParams.Add($"out global::Foundation.NSError {ErrorName(csParams)}"); csTypes.Add("out NSError"); }
        var key = "Constructor(" + string.Join(",", csTypes) + ")";
        // C# constructors overload by parameter types only (Swift also by labels): when two initializers share the C#
        // parameter types, none of them is the constructor (which one got it used to depend on declaration order, so a
        // library adding an initializer could silently rebind `new T(x)`); they become factories named by their labels
        if (o.CollidingCtorKeys.Contains(key) || !o.CtorKeys.Add(key)) return Factory(o, d, id, vps, ms, false);
        var sel = Selector(o, "init", vps, false, throws, true, false, prefixOverride: "");
        sm.Selector = sel;
        sm.Swift.Add($"@objc({sel}) {ma}public convenience init({SwiftParamDecl(vps, ms)}){(throws ? " throws" : "")} {{ {body} }}");
        sm.Cs.Add($"[Export (\"{sel}\")]");
        sm.Cs.Add($"global::ObjCRuntime.NativeHandle Constructor ({string.Join(", ", csParams)});");
        return sm;
    }

    SwiftMember Factory(Owner o, Decl d, string id, List<P> vps, List<Mapped> ms, bool failable)
    {
        var t = o.Type!;
        var self = Map(new TypeNode { Kind = "TypeNominal", Name = t.Decl.Name, PrintedName = t.Decl.Module + "." + t.Decl.QualifiedPath, Usr = t.Usr }, new MapCtx());
        var call = $"{t.LibName}({CallArgs(vps, ms)})";
        var tryKw = d.Throwing ? "try " : "";
        bool throws = d.Throwing || ms.Any(x => x.InThrows);
        // factories of Objective-C classes of a clang module are static methods in extensions: a subclass's factory with
        // the same Swift name or selector as its superclass's would override it (Google Maps: GMSMarker / GMSOverlay
        // `init()`, 63 compile errors), so they carry the class name
        var clang = Regex.IsMatch(t.Decl.Usr, @"^c:(@M@\w+@)?objc\(cs\)\w+$");
        var sel = Selector(o, "create", vps, false, throws, false, true, prefixOverride: clang ? "nb_" + t.Decl.Name + "_" : null);
        var sm = new SwiftMember { Id = id, Usr = d.Usr, Selector = sel };
        foreach (var x in ms) sm.Deps.UnionWith(x.Deps);
        var av = Availability(d);
        if (av != null) sm.Swift.Add(av);
        var ma = IsMainActor(o, d) ? "@MainActor " : "";
        var retSwift = self.Swift + (failable ? "?" : "");
        if (failable && throws)
        {
            // nil is the Objective-C error signal: a failable initializer that can also throw (a checked argument)
            // reports its error through an explicit NSError out-parameter (nil + no error = the initializer failed)
            var pdecl = SwiftParamDecl(vps, ms);
            sm.Swift.Add($"@objc({sel}) {ma}public static func {Fn(true)}create{(clang ? "_" + t.Decl.Name : "")}({pdecl}{(pdecl.Length > 0 ? ", " : "")}error nbError: NSErrorPointer) -> {retSwift} {{");
            sm.Swift.Add($"    do {{ guard let nbr = try {call} else {{ return nil }}; return {self.Out!("nbr")} }}");
            sm.Swift.Add("    catch { nbError?.pointee = error as NSError; return nil }");
        }
        else
        {
        sm.Swift.Add($"@objc({sel}) {ma}public static func {Fn(true)}create{(clang ? "_" + t.Decl.Name : "")}({SwiftParamDecl(vps, ms)}){(throws ? " throws" : "")} -> {retSwift} {{");
        if (failable)
        {
            sm.Swift.Add($"    guard let nbr = {tryKw}{call} else {{ return nil }}");
            sm.Swift.Add($"    return {self.Out!("nbr")}");
        }
        else
        {
            sm.Swift.Add($"    let nbr = {tryKw}{call}");
            sm.Swift.Add($"    return {self.Out!("nbr")}");
        }
        }
        sm.Swift.Add("}");
        var csParams = CsParams(vps, ms);
        var csTypes = ms.Select(x => x.Cs).ToList();
        if (throws) { csParams.Add($"out global::Foundation.NSError {ErrorName(csParams)}"); csTypes.Add("out NSError"); }
        var csName = CsMethodName(o, "Create", csTypes, LabelQualifier(vps, "With"), id, true, TypeQualifier(vps));
        sm.Cs.Add("[Static]");
        sm.Cs.Add($"[Export (\"{sel}\")]");
        if (failable || throws) sm.Cs.Add("[return: NullAllowed]");
        sm.Cs.Add($"{self.Cs} {csName} ({string.Join(", ", csParams)});");
        return sm;
    }

    // ------------------------------------------------------------------ protocol naming

    /// <summary>Delegate-style requirement pipeline(_:didFinish:bytes:) becomes PipelineDidFinish.</summary>
    static string ProtocolMethodName(Decl d)
    {
        var labels = d.Labels;
        var ps = d.Sym?.Params;
        var b = Naming.Pascal(d.Name);
        if (labels.Count >= 2 && labels[0] == "_" && ps != null && ps.Count == labels.Count && ps[0].Internal == d.Name && labels[1] != "_")
            b += Naming.Pascal(labels[1]);
        return b;
    }
}
