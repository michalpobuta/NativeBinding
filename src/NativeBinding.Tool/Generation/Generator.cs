using System.Text.RegularExpressions;
using NativeBinding.Tool.Api;
using NativeBinding.Tool.Platform;

namespace NativeBinding.Tool.Generation;

public sealed class MapException(string reason, bool cascade = false) : Exception(reason)
{
    public bool Cascade { get; } = cascade;
}

/// <summary>
/// Turns the API model of the library modules into Wrapper.swift + ApiDefinition.cs + StructsAndEnums.cs.
/// Pure function of (modules, options, platform types): no clock, no environment, no hashing of pointers.
/// </summary>
public sealed partial class Generator
{
    readonly List<ApiModule> modules;
    readonly GenOptions opt;
    readonly PlatformTypes platform;
    readonly Dictionary<string, TypeInfo> types = new(StringComparer.Ordinal);       // by USR
    readonly Dictionary<string, TypeInfo> typesByPath = new(StringComparer.Ordinal); // by Module.Path
    readonly List<TypeInfo> typeOrder = new();
    readonly HashSet<string> selfNamedModules = new(StringComparer.Ordinal);
    readonly List<ReportEntry> entries = new();
    int fresh;
    TypeInfo? selfType;     // type whose members are being generated: `Self` in a result means this type

    public Generator(List<ApiModule> modules, GenOptions opt, PlatformTypes platform)
    {
        this.modules = modules;
        this.opt = opt;
        this.platform = platform;
    }

    static readonly HashSet<string> Boilerplate = new(StringComparer.Ordinal)
    {
        "hash(into:)", "hashValue", "encode(to:)", "init(from:)", "description", "debugDescription",
        "customMirror", "init(coder:)", "init(stringLiteral:)", "init(integerLiteral:)",
        "init(floatLiteral:)", "init(booleanLiteral:)", "init(arrayLiteral:)",
        "init(dictionaryLiteral:)", "init(nilLiteral:)", "init(extendedGraphemeClusterLiteral:)",
        "init(unicodeScalarLiteral:)", "init(stringInterpolation:)", "unownedExecutor", "body",
        "init(rawValue:)", "rawValue", "allCases", "errorDescription", "localizedDescription",
    };

    static readonly HashSet<string> SwiftUIHelpers = new(StringComparer.Ordinal)
    {
        "View", "ViewModifier", "ButtonStyle", "Shape", "PreviewProvider", "LabelStyle", "ToggleStyle",
        "PrimitiveButtonStyle", "TextFieldStyle", "EnvironmentKey", "PreferenceKey", "DynamicProperty", "Layout",
        "Scene", "App", "Commands", "ToolbarContent", "Transition", "ShapeStyle", "InsettableShape", "Animatable",
        "GeometryEffect", "ProgressViewStyle", "UIViewRepresentable", "UIViewControllerRepresentable",
    };

    static readonly HashSet<string> MarkerProtocols = new(StringComparer.Ordinal)
    {
        "Copyable", "Escapable", "Sendable", "AnyObject", "SendableMetatype", "BitwiseCopyable",
    };

    /// <summary>Why a declaration is not part of the public callable surface at all (null = it is).</summary>
    public static string? ExclusionReason(Decl d)
    {
        // an Objective-C class of a clang module inherits its superclass's initializers (OKCounterView: UIView's
        // initWithFrame:); Swift lists them as implicit overrides, and they are the only way to create such an object
        // the same for an @objc class written in Swift (c:@M@Module@objc(cs)Name, Facebook FBLoginButton: its only
        // initializer is `override init(frame:)`): the overriding or inherited initializer is the way to create one
        bool clangInit = d.Kind == "Constructor" && d.Parent is { DeclKind: "Class" } pc
                         && (pc.Usr.StartsWith("c:", StringComparison.Ordinal) || (pc.SuperclassUsr?.StartsWith("c:", StringComparison.Ordinal) ?? false)
                             || pc.SuperclassNames.Contains("ObjectiveC.NSObject"));
        // an Objective-C class written in Swift inherits its superclass's initializers only when it declares no designated
        // initializer of its own, and the dump does not show internal ones (Amplitude ObjCStorage: an inherited init()
        // listed, an internal designated one hidden): for such a class only explicit (overriding) initializers count
        bool swiftClass = clangInit && !d.Parent!.Usr.StartsWith("c:objc(cs)", StringComparison.Ordinal);
        if (d.Implicit && swiftClass) return "implicit";
        if (d.Implicit && !clangInit) return "implicit";
        if (d.SpiGroups.Count > 0) return "spi";
        if (d.IsInternal) return "internal";
        if (d.Name.StartsWith('_')) return "underscored";
        if ((d.Attributes.Contains("Override") || d.Overriding) && !clangInit) return "override";
        if (d.Kind == "Function" && d.Name.Length > 0 && !(char.IsLetter(d.Name[0]) || d.Name[0] == '_')) return "operator";
        if (Boilerplate.Contains(d.PrintedName)) return "boilerplate";
        return null;
    }

    // ================================================================== type planning

    void PlanTypes()
    {
        foreach (var m in modules)
            foreach (var d in m.Decls)
                if (d.IsType && !d.IsExternal && d.Name == m.Name)
                    selfNamedModules.Add(m.Name);

        foreach (var m in modules)
            foreach (var d in m.Decls)
                if (d.IsType && !d.IsExternal) PlanType(m.Name, d, null);

        // Objective-C derived classes: base type and runtime name (bases first, so a skipped base is known)
        foreach (var t in typeOrder.Where(t => t.Kind == TKind.ObjcClass)
                     .OrderBy(t => t.Decl.SuperclassNames.Count).ThenBy(t => typeOrder.IndexOf(t)))
        {
            t.RuntimeName = RuntimeName(t.Decl);
            if (t.RuntimeName == null) { t.Kind = TKind.Skipped; t.SkipReason = "cannot determine Objective-C runtime name"; continue; }
            if (ResolveObjcBase(t.Decl, out var why) == null) { t.Kind = TKind.Skipped; t.SkipReason = why; }
        }

        PlanMetaBoxes();

        // C# names must be unique within the binding namespace
        var seen = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var t in typeOrder)
        {
            if (t.Kind == TKind.Skipped) continue;
            var n = t.CsName;
            if (seen.ContainsKey(n) || n == opt.Namespace)
            {
                n = Naming.Pascal(t.Decl.Module) + t.CsName;
                var i = 2;
                while (seen.ContainsKey(n)) n = t.CsName + i++;
            }
            seen[n] = 1;
            t.CsName = n;
        }
        foreach (var t in typeOrder.Where(t => t.Kind == TKind.ObjcClass))
            t.CsBase = ResolveObjcBase(t.Decl, out _);
        PlanBoxHierarchy();
    }

    /// <summary>
    /// Boxes of Swift classes follow the library's superclass chain (A6): the box of DataRequest derives from the box of
    /// Request, so inherited members are reachable and a DataRequest can be passed where a Request is expected. The base
    /// is the nearest library superclass that has a box (a skipped generic ancestor is passed over).
    /// </summary>
    void PlanBoxHierarchy()
    {
        foreach (var t in typeOrder.Where(t => t.Kind == TKind.ClassBox))
        {
            foreach (var sname in t.Decl.SuperclassNames)
            {
                if (!typesByPath.TryGetValue(sname, out var b)) continue;
                if (b.Kind == TKind.ClassBox && !opt.DroppedSwift.Contains(b.Usr)) { t.BoxBase = b; break; }
            }
        }
        int Depth(TypeInfo t) { int n = 0; for (var x = t.BoxBase; x != null && n < 64; x = x.BoxBase) n++; return n; }
        foreach (var t in typeOrder.Where(t => t.Kind == TKind.ClassBox))
        {
            t.BoxDepth = Depth(t);
            t.InnerProp = t.BoxDepth == 0 ? "inner" : "nbInner" + t.BoxDepth;
        }
    }

    TypeInfo BoxRoot(TypeInfo t) { var r = t; while (r.BoxBase != null) r = r.BoxBase; return r; }

    /// <summary>Boxes deriving from t (transitively), deepest first: the order in which `wrap` tests the dynamic type.</summary>
    List<TypeInfo> BoxDescendants(TypeInfo t) =>
        typeOrder.Where(x => x.Kind == TKind.ClassBox && x != t && x.BoxBase != null && BoxRoot(x) == t && !opt.DroppedSwift.Contains(x.Usr))
            .Select((x, i) => (x, i)).OrderByDescending(p => p.x.BoxDepth).ThenBy(p => p.i).Select(p => p.x).ToList();

    void PlanType(string module, Decl d, TypeInfo? parent)
    {
        var path = d.QualifiedPath;
        var t = new TypeInfo { Decl = d };
        types[d.Usr] = t;
        typesByPath[module + "." + path] = t;
        typeOrder.Add(t);
        t.SwiftName = "NB" + module + "_" + path.Replace('.', '_');
        t.CsName = string.Concat(path.Split('.').Select(Naming.Pascal));
        t.LibName = selfNamedModules.Contains(module) ? path : module + "." + path;
        t.IsActor = d.Sym?.IsActor == true || d.Conformances.Contains("Actor");

        var excl = ExclusionReason(d);
        string? skip = null;
        if (excl != null) skip = "excluded: " + excl;
        else if (parent is { Kind: TKind.Skipped }) skip = $"nested in skipped type {parent.Decl.QualifiedPath}";
        else if (!Naming.IsAsciiIdentifier(d.Name)) skip = "non-ASCII name";
        else if (opt.DefinedObjcClasses != null && Regex.Match(d.Usr, @"^c:objc\(cs\)(\w+)$") is { Success: true } cm && !opt.DefinedObjcClasses.Contains(cm.Groups[1].Value))
            skip = "declared in a header, implemented in no binary the products link";
        else if (d.DeclKind == "Protocol")
        {
            if (d.Members.Any(x => x.Kind == "AssociatedType")) skip = "protocol with associated type";
            else if (Regex.Match(d.Usr, @"^c:objc\(pl\)(\w+)$") is { Success: true } pm)
                t.ObjcName = pm.Groups[1].Value;    // Objective-C protocol of a clang module: its runtime name is in the USR
            else if (d.Attributes.Contains("ObjC"))
            {
                // already in the Objective-C runtime: bound directly under its Objective-C name (no adapter)
                // runtime name: an explicit @objc(Name), else Swift's mangling _TtP<module><name>_ (the USR carries the
                // source-level name, which is not what objc_getProtocol finds: RulesApp `Labeled` check failed with it)
                var explicitName = Regex.Match(d.Sym?.DeclText ?? "", @"@objc\(([A-Za-z_][A-Za-z0-9_]*)\)");
                if (d.Sym == null) skip = "Objective-C protocol without a symbol-graph entry (runtime name unknown)";
                else if (explicitName.Success) t.ObjcName = explicitName.Groups[1].Value;
                else if (d.Parent == null && Naming.IsAsciiIdentifier(d.Name) && Naming.IsAsciiIdentifier(d.Module))
                    t.ObjcName = "_TtP" + d.Module.Length + d.Module + d.Name.Length + d.Name + "_";
                else skip = "Objective-C protocol whose runtime name cannot be determined";
            }
        }
        else if (d.GenericSig != null) skip = "generic type";
        else if (d.Conformances.Any(SwiftUIHelpers.Contains) && !(d.DeclKind == "Struct" && d.Conformances.Contains("View")))
            skip = "SwiftUI type (" + d.Conformances.First(SwiftUIHelpers.Contains) + ")";

        if (skip != null) { t.Kind = TKind.Skipped; t.SkipReason = skip; }
        // a non-generic public SwiftUI view: its initializers become factories of hosting controllers (EmitSwiftUIView)
        else if (d.DeclKind == "Struct" && d.Conformances.Contains("View")) t.Kind = TKind.SwiftUIView;
        else if (d.DeclKind == "Protocol") t.Kind = t.ObjcName != null ? TKind.ObjcProtocol : TKind.Protocol;
        else if (d.DeclKind == "Class")
        {
            bool objc = d.Usr.StartsWith("c:", StringComparison.Ordinal)
                        || (d.SuperclassUsr?.StartsWith("c:", StringComparison.Ordinal) ?? false)
                        || d.SuperclassNames.Contains("ObjectiveC.NSObject");
            t.Kind = objc ? TKind.ObjcClass : TKind.ClassBox;
            if (objc && d.SuperclassNames.Any(n => n.Contains('<') || n.StartsWith("SwiftUI.", StringComparison.Ordinal)))
            {
                // e.g. UIHostingController<Content>: a class with a generic ancestor has no Objective-C name to bind,
                // but its instances are objects of the nearest non-generic platform ancestor (UIViewController):
                // its initializers become factories returning that ancestor
                var generic = d.SuperclassNames.First(n => n.Contains('<') || n.StartsWith("SwiftUI.", StringComparison.Ordinal));
                var baseName = d.SuperclassNames.FirstOrDefault(n => !n.Contains('<') && !n.StartsWith("SwiftUI.", StringComparison.Ordinal)
                                                                     && !modules.Any(m => m.Name == n.Split('.')[0]) && platform.Class(n.Split('.').Last()) != null);
                if (baseName == null) { t.Kind = TKind.Skipped; t.SkipReason = "subclass of a generic class (" + generic + ") without a bindable ancestor"; }
                else
                {
                    t.Kind = TKind.GenericAncestorClass;
                    t.SwiftBase = baseName;
                    t.CsBase = "global::" + platform.Class(baseName.Split('.').Last());
                    t.AdapterNote = "subclass of a generic class (" + generic + "): created and returned as " + baseName;
                }
            }
        }
        else if (d.DeclKind == "Struct" && RawOptionsOf(d) is { } ro) { t.Kind = TKind.SimpleEnum; t.RawOptions = ro; }
        else if (d.DeclKind == "Struct") t.Kind = d.Conformances.Contains("Error") ? TKind.ErrorType : TKind.StructBox;
        else if (d.DeclKind == "Enum")
        {
            var cases = d.Members.Where(x => x.DeclKind == "EnumElement").ToList();
            var hidden = cases.Where(c => ExclusionReason(c) != null).Select(c => c.Name).ToList();
            if (d.Conformances.Contains("Error")) t.Kind = TKind.ErrorType;
            else if (hidden.Count > 0) { t.Kind = TKind.Skipped; t.SkipReason = "enum has non-public cases (" + string.Join(", ", hidden) + "): no exhaustive conversion"; }
            else if (cases.Count == 0) t.Kind = TKind.SimpleEnum;   // caseless enum: namespace, statics only
            else if (cases.Any(HasPayload)) { t.Kind = TKind.PayloadEnum; t.HasUnknown = !d.IsEnumExhaustive; }
            else
            {
                t.Kind = TKind.SimpleEnum;
                t.EnumValues = ObjcEnumValues(d, cases);
                if (CEnumValues(d, cases) is { } ce)
                {
                    // a C enum with known values crosses as its raw value: any integer round-trips, nothing is unknown
                    t.EnumValues = ce.values;
                    t.CEnumUnderlying = ce.underlying;
                    t.CEnumNative = ce.native;
                }
                // a resilient Swift enum (or a C enum whose values clang did not give) can hold cases the dump does not list
                else t.HasUnknown = !d.IsEnumExhaustive;
            }
        }
        else { t.Kind = TKind.Skipped; t.SkipReason = "unsupported declaration kind " + d.DeclKind; }

        foreach (var k in d.Members)
            if (k.IsType) PlanType(module, k, t);
    }

    /// <summary>
    /// Case values of an @objc enum (USR c:@M@Module@E@Name), looked up by the Objective-C constant name that ends
    /// each case's USR. Null when the enum is not @objc or any value is unknown (no header, or a case missing).
    /// </summary>
    List<long>? ObjcEnumValues(Decl d, List<Decl> cases)
    {
        if (!Regex.IsMatch(d.Usr, @"^c:@M@\w+@E@\w+$") || cases.Count == 0) return null;
        var values = modules.FirstOrDefault(m => m.Name == d.Module)?.ObjcEnumValues;
        if (values == null || values.Count == 0) return null;
        var r = new List<long>();
        foreach (var c in cases)
        {
            var constant = c.Usr[(c.Usr.LastIndexOf('@') + 1)..];
            if (!c.Usr.StartsWith(d.Usr + "@", StringComparison.Ordinal) || !values.TryGetValue(constant, out var v)) return null;
            r.Add(v);
        }
        return r.Distinct().Count() == r.Count ? r : null;
    }

    static readonly Dictionary<string, (string cs, bool native)> CEnumUnderlyingTypes = new(StringComparer.Ordinal)
    {
        ["Swift.Int"] = ("long", true), ["Swift.UInt"] = ("ulong", true), ["Swift.Int32"] = ("int", false), ["Swift.UInt32"] = ("uint", false),
        ["Swift.Int16"] = ("short", false), ["Swift.UInt16"] = ("ushort", false), ["Swift.Int8"] = ("sbyte", false), ["Swift.UInt8"] = ("byte", false),
        ["Swift.Int64"] = ("long", false), ["Swift.UInt64"] = ("ulong", false),
    };

    /// <summary>Values and C# underlying type of a C enum of a clang module (USR c:@E@Name) when clang evaluated every
    /// constant (&lt;Module&gt;.cenums.json); null otherwise.</summary>
    (List<long> values, string underlying, bool native)? CEnumValues(Decl d, List<Decl> cases)
    {
        if (!Regex.IsMatch(d.Usr, @"^c:@E@\w+$") || cases.Count == 0) return null;
        var known = modules.FirstOrDefault(m => m.Name == d.Module)?.CEnumValues;
        if (known == null || known.Count == 0) return null;
        var raw = d.Members.FirstOrDefault(m => m.Kind == "Var" && m.Name == "rawValue")?.Types.FirstOrDefault();
        while (raw != null && raw.Kind == "TypeNameAlias" && raw.Children.Count > 0) raw = raw.Children[0];
        if (raw == null || !CEnumUnderlyingTypes.TryGetValue(raw.PrintedName, out var ut)) return null;
        var r = new List<long>();
        foreach (var c in cases)
        {
            if (!c.Usr.StartsWith(d.Usr + "@", StringComparison.Ordinal) || !known.TryGetValue(c.Usr[(c.Usr.LastIndexOf('@') + 1)..], out var v)) return null;
            r.Add(v);
        }
        return (r, ut.cs, ut.native);
    }

    readonly Dictionary<string, TypeInfo> metaBoxes = new(StringComparer.Ordinal);   // protocol USR -> box of `any P.Type`
    readonly HashSet<string> metaBoxMembers = new(StringComparer.Ordinal);           // USRs of static members bound by a box

    /// <summary>
    /// Static members reached through a protocol metatype (OneSignal: `OneSignal.Notifications` is `any OSNotifications.Type`,
    /// `requestPermission` a static requirement of OSNotifications). For every library protocol that appears as
    /// `any P.Type` in a signature of the wrapped modules and has static members (requirements, or extension members in
    /// a wrapped module), a box class holds the metatype and exposes those static members as instance members, called
    /// on the metatype. Optional requirements are not in the box (calling one on a metatype needs an optional call).
    /// Only referenced protocols get a box, so libraries without such signatures generate exactly what they did before.
    /// </summary>
    void PlanMetaBoxes()
    {
        var referenced = new List<string>();
        void Walk(TypeNode n)
        {
            if (n.Name == "ExistentialMetatype")
            {
                var u = n.Children.Count > 0 ? n.Children[0].Usr : null;
                if (u != null && !referenced.Contains(u)) referenced.Add(u);
            }
            foreach (var c in n.Children) Walk(c);
        }
        void WalkDecl(Decl d)
        {
            foreach (var t in d.Types) Walk(t);
            if (d.AccessorType != null) Walk(d.AccessorType);
            foreach (var m in d.Members) WalkDecl(m);
        }
        foreach (var m in modules) foreach (var d in m.Decls) WalkDecl(d);
        foreach (var u in referenced)
        {
            if (!types.TryGetValue(u, out var p) || p.Decl.DeclKind != "Protocol") continue;
            if (p.Kind == TKind.Skipped && p.SkipReason!.StartsWith("excluded: ", StringComparison.Ordinal)) continue;
            var syn = new Decl { Kind = "TypeDecl", DeclKind = "Class", Name = p.Decl.Name + ".Type", PrintedName = p.Decl.Name + ".Type", Usr = p.Decl.Usr + "#Type", Module = p.Decl.Module, IntroIOS = p.Decl.IntroIOS };
            var statics = p.Decl.Members.Where(x => x.IsStatic && x.IsCallableMember && !x.Attributes.Contains("Optional")).ToList();
            // conformances and extensions of the SwiftAdditions (GenOptions.ExtensionModules) never change what is bound
            // of the library: an extension of a library protocol there is reported, not bound (ExtensionRefusal)
            foreach (var mod in modules.Where(x => !opt.ExtensionModules.Contains(x.Name)))
                foreach (var ext in mod.Decls.Where(x => x.IsType && x.IsExternal && x.Usr == p.Decl.Usr))
                    statics.AddRange(ext.Members.Where(x => x.IsStatic && x.IsCallableMember && !x.Attributes.Contains("Optional")));
            if (statics.Count == 0) continue;
            foreach (var x in statics)
            {
                var c = x.CloneAsInstance(p.Decl);
                c.Module = x.Module;
                syn.Members.Add(c);
                metaBoxMembers.Add(x.Usr);
            }
            var box = new TypeInfo { Decl = syn, Kind = TKind.MetaBox, SwiftName = p.SwiftName + "_Type", CsName = p.CsName + "Type", LibName = p.LibName, MetaOf = p };
            metaBoxes[u] = box;
            typeOrder.Add(box);
        }
    }

    /// <summary>protocol P: UIView  ->  "UIKit.UIView" (from the generic signature &lt;Self : UIKit.UIView&gt;).</summary>
    static string? SuperclassConstraint(Decl d)
    {
        if (d.GenericSig == null) return null;
        foreach (Match m in Regex.Matches(d.GenericSig, @"Self : ([A-Za-z0-9_.]+)"))
        {
            var x = m.Groups[1].Value;
            if (x is "AnyObject" or "Swift.AnyObject") continue;
            var last = x.Split('.').Last();
            if (d.Conformances.Contains(last) || d.Conformances.Contains(x) || MarkerProtocols.Contains(last)) continue;
            return x;
        }
        return null;
    }

    public static bool HasPayload(Decl c) =>
        c.Types.Count > 0 && c.Types[0].Kind == "TypeFunc" && c.Types[0].Children.Count > 0 && c.Types[0].Children[0].Kind == "TypeFunc";

    bool IsCaseless(TypeInfo t) => t.RawOptions != null || (t.Decl.DeclKind == "Enum" && !t.Decl.Members.Any(x => x.DeclKind == "EnumElement"));

    /// <summary>
    /// NS_OPTIONS of a clang module (an OptionSet struct with the USR c:@E@Name): bound as its raw integer, so C# can
    /// combine options with `|`; the option constants become static properties returning their raw values. A struct
    /// box would let C# read the constants but never combine them. Null when the raw type is not an integer scalar.
    /// </summary>
    static (string, string, string)? RawOptionsOf(Decl d)
    {
        if (d.DeclKind != "Struct" || !Regex.IsMatch(d.Usr, @"^c:@E@\w+$") || !d.Conformances.Contains("OptionSet")) return null;
        var raw = d.Members.FirstOrDefault(m => m.Kind == "Var" && m.Name == "rawValue")?.Types.FirstOrDefault();
        while (raw != null && raw.Kind == "TypeNameAlias" && raw.Children.Count > 0) raw = raw.Children[0];
        return raw != null && Scalars.TryGetValue(raw.PrintedName, out var sc) && sc.acc is not ("boolValue" or "doubleValue" or "floatValue") ? (sc.swift, sc.cs, sc.acc) : null;
    }

    string? ResolveObjcBase(Decl d, out string why)
    {
        why = "";
        foreach (var s in d.SuperclassNames)
        {
            if (typesByPath.TryGetValue(s, out var own))
            {
                if (own.Kind == TKind.ObjcClass && !opt.DroppedSwift.Contains(own.Usr)) return own.CsName;
                continue;   // library class that is not bindable: fall back to its next ancestor
            }
            if (modules.Any(m => m.Name == s.Split('.')[0])) continue;
            if (opt.External.Class(s.Split('.').Last()) is { } ext) return ext;
            var cs = platform.Class(s.Split('.').Last());
            if (cs != null) return "global::" + cs;
        }
        why = "no bindable Objective-C superclass in [" + string.Join(", ", d.SuperclassNames) + "]";
        return null;
    }

    /// <summary>Objective-C runtime name of a Swift class: explicit @objc(Name), else the _Tt mangling.</summary>
    internal static string? RuntimeName(Decl d)
    {
        if (d.Sym != null)
        {
            var m = Regex.Match(d.Sym.DeclText, @"@objc\(([A-Za-z_][A-Za-z0-9_]*)\)");
            if (m.Success) return m.Groups[1].Value;
        }
        if (!string.IsNullOrEmpty(d.ObjcName) && !d.ObjcName.Contains(':')) return d.ObjcName;
        var chain = new List<Decl>();
        for (var x = d; x != null && x.Kind == "TypeDecl"; x = x.Parent) chain.Add(x);
        var kinds = "";
        foreach (var x in chain)
        {
            var k = x.DeclKind switch { "Class" => "C", "Struct" => "V", "Enum" => "O", _ => null };
            if (k == null || x.GenericSig != null || !Naming.IsAsciiIdentifier(x.Name)) return null;
            kinds += k;
        }
        var names = string.Concat(Enumerable.Reverse(chain).Select(x => x.Name.Length + x.Name));
        var module = d.Module;
        if (!Naming.IsAsciiIdentifier(module)) return null;
        return "_Tt" + kinds + module.Length + module + names;
    }

    // ================================================================== type mapping

    sealed class MapCtx
    {
        public bool Escaping;
        public HashSet<string> Erasable = new(StringComparer.Ordinal);
        public MapCtx With(bool escaping) => new() { Escaping = escaping, Erasable = Erasable };
    }

    string V() => "nbv" + (++fresh);

    static Mapped Identity(string swift, string cs, bool obj) =>
        new() { Swift = swift, Cs = cs, Obj = obj, In = x => x, Out = e => e, IdentityIn = true, IdentityOut = true };

    static readonly Dictionary<string, (string swift, string cs, string acc)> Scalars = new(StringComparer.Ordinal)
    {
        ["Swift.Int"] = ("Int", "nint", "intValue"),
        ["Swift.Int8"] = ("Int8", "sbyte", "int8Value"),
        ["Swift.Int16"] = ("Int16", "short", "int16Value"),
        ["Swift.Int32"] = ("Int32", "int", "int32Value"),
        ["Swift.Int64"] = ("Int64", "long", "int64Value"),
        ["Swift.UInt"] = ("UInt", "nuint", "uintValue"),
        ["Swift.UInt8"] = ("UInt8", "byte", "uint8Value"),
        ["Swift.UInt16"] = ("UInt16", "ushort", "uint16Value"),
        ["Swift.UInt32"] = ("UInt32", "uint", "uint32Value"),
        ["Swift.UInt64"] = ("UInt64", "ulong", "uint64Value"),
        ["Swift.Bool"] = ("Bool", "bool", "boolValue"),
        ["Swift.Double"] = ("Double", "double", "doubleValue"),
        ["Swift.Float"] = ("Float", "float", "floatValue"),
        ["CoreFoundation.CGFloat"] = ("CGFloat", "global::System.Runtime.InteropServices.NFloat", "doubleValue"),
        ["CoreGraphics.CGFloat"] = ("CGFloat", "global::System.Runtime.InteropServices.NFloat", "doubleValue"),
    };

    static readonly Dictionary<string, string> BridgedFoundation = new(StringComparer.Ordinal)
    {
        ["Foundation.URL"] = "NSURL", ["Foundation.Data"] = "NSData", ["Foundation.Date"] = "NSDate",
        ["Foundation.UUID"] = "NSUUID", ["Foundation.Locale"] = "NSLocale", ["Foundation.TimeZone"] = "NSTimeZone",
        ["Foundation.IndexPath"] = "NSIndexPath", ["Foundation.URLRequest"] = "NSURLRequest",
        ["Foundation.Notification"] = "NSNotification", ["Foundation.DateComponents"] = "NSDateComponents",
        ["Foundation.Calendar"] = "NSCalendar", ["Foundation.IndexSet"] = "NSIndexSet",
        ["Foundation.CharacterSet"] = "NSCharacterSet", ["Foundation.URLComponents"] = "NSURLComponents",
        ["Foundation.DateInterval"] = "NSDateInterval", ["Foundation.PersonNameComponents"] = "NSPersonNameComponents",
    };

    string PlatformClass(string objc) =>
        platform.Class(objc) is { } c ? "global::" + c : throw new MapException($"Objective-C class {objc} not in Microsoft.iOS");

    Mapped Map(TypeNode t, MapCtx c)
    {
        switch (t.Kind)
        {
            case "TypeNameAlias":
                if (t.Children.Count == 0) throw new MapException("type alias without target");
                return Map(t.Children[0], c);
            case "TypeFunc":
                return MapFunc(t, c);
        }
        var name = t.Name;
        var pn = t.PrintedName;
        var bare = pn.StartsWith("any ", StringComparison.Ordinal) ? pn[4..] : pn;
        if (name == "Void" || pn == "()") return new Mapped { Swift = "Void", Cs = "void", IsVoid = true, In = x => x, Out = e => e, IdentityIn = true, IdentityOut = true };
        if (name is "Optional" or "ImplicitlyUnwrappedOptional")
            return MapOptional(t.Children.Count > 0 ? t.Children[0] : throw new MapException("optional without type"), c);
        if (name == "Paren" && t.Children.Count > 0) return Map(t.Children[0], c);
        if (name == "Tuple") throw new MapException("tuple");
        if (name == "Array") return MapArray(t, c);
        if (name == "Dictionary") return MapDictionary(t, c);
        if (name == "Set") return MapSet(t, c);
        if (name == "GenericTypeParam")
        {
            if (c.Erasable.Contains(pn)) return Identity("AnyHashable", "global::Foundation.NSObject", true);
            if (subst != null && subst.TryGetValue(pn, out var concrete)) return Map(concrete, c);
            if (pn == "Self") return MapSelf();
            throw new MapException("generic parameter");
        }
        if (name == "ExistentialMetatype" && t.Children.Count > 0 && t.Children[0].Usr is { } pu && metaBoxes.TryGetValue(pu, out var mb))
        {
            if (opt.DroppedSwift.Contains(mb.Usr)) throw new MapException($"depends on type {mb.Decl.Name} dropped by the compile fallback", cascade: true);
            var mr = new Mapped { Swift = mb.SwiftName, Cs = mb.CsName, Obj = true, In = x => $"{x}.inner", Out = e => $"{mb.SwiftName}(nbInner: {e})" };
            mr.Deps.Add(mb.Usr);
            return mr;
        }
        if (name is "Metatype" or "ExistentialMetatype") throw new MapException("metatype");
        if (name == "DependentMember")
        {
            if (subst != null && subst.TryGetValue(pn, out var concrete)) return Map(concrete, c);
            throw new MapException("associated type");
        }
        if (name == "OpaqueTypeArchetype") throw new MapException(pn.Contains("View") ? "SwiftUI view (opaque)" : "opaque type");
        if (name == "DynamicSelf") return MapSelf();
        if (name is "WeakStorage" or "UnownedStorage") throw new MapException("reference storage without type");

        if (name.Contains("KeyPath")) throw new MapException("key path");
        if (name.StartsWith("Unsafe", StringComparison.Ordinal) || name is "Unmanaged" or "OpaquePointer") throw new MapException("unsafe pointer");
        if (name == "Result" && pn.StartsWith("Swift.Result<", StringComparison.Ordinal)) throw new MapException("Result outside a completion handler");

        if (Scalars.TryGetValue(pn, out var sc))
            return new Mapped { Swift = sc.swift, Cs = sc.cs, In = x => x, Out = e => e, IdentityIn = true, IdentityOut = true, NumberAccessor = sc.acc, ScalarSwift = sc.swift };
        if (pn == "Swift.String") return Identity("String", "string", true);
        if (BridgedFoundation.TryGetValue(pn, out var objcName)) return Identity(pn, PlatformClass(objcName), true);
        if (bare is "Swift.Error" or "Error")
            return new Mapped { Swift = "NSError", Cs = "global::Foundation.NSError", Obj = true, In = x => x, Out = e => $"({e} as NSError)" };
        if (pn is "Any" or "Swift.Any" or "any Any") return Identity("Any", "global::Foundation.NSObject", true);
        if (bare == "Swift.Sendable") return MapSendable();
        if (name == "ProtocolComposition" && pn is not ("AnyObject" or "Swift.AnyObject" or "any AnyObject")) return MapComposition(t, c);
        if (pn is "AnyObject" or "Swift.AnyObject" or "any AnyObject") return Identity("AnyObject", "global::Foundation.NSObject", true);
        if (pn == "Swift.AnyHashable") return Identity("AnyHashable", "global::Foundation.NSObject", true);
        if (pn is "Foundation.NSError") return Identity("NSError", "global::Foundation.NSError", true);

        if (t.Usr != null && types.TryGetValue(t.Usr, out var info))
        {
            // a concrete instantiation of a generic library type (DataResponse<Data, AFError>, any Requestable<A, B>)
            if (info.Kind == TKind.Skipped && info.SkipReason is "generic type" or "protocol with associated type" && pn.Contains('<'))
                return MapLib(Instantiate(info, t));
            return MapLib(info);
        }
        // a library typealias printed as a nominal type (`any ImageDisplayingView`): map its target
        if (AliasTarget(t.Usr ?? bare) is { } target) return Map(target, c);
        if (t.Usr != null && t.Usr.StartsWith("c:", StringComparison.Ordinal)) return MapObjC(t);

        var module = bare.Split('.')[0];
        if (module == "SwiftUI") throw new MapException("SwiftUI type");
        if (module is "Combine" or "_Concurrency" or "Observation") throw new MapException("Combine / AsyncSequence type");
        if (modules.Any(m => m.Name == module)) throw new MapException($"library type {bare} not in the public API dump");
        throw new MapException($"type from unwrapped module {module} ({bare})");
    }

    /// <summary>
    /// `Self` as a result of a member of a concrete type (or of an existential box) is a value of that type: it is
    /// converted out like the type itself. It cannot be converted in (a parameter of type Self needs the exact
    /// dynamic type), so In is null.
    /// </summary>
    Mapped MapSelf()
    {
        if (selfType == null || selfType.Kind is TKind.Protocol or TKind.Skipped or TKind.SimpleEnum or TKind.ErrorType) throw new MapException("Self type");
        var m = MapLib(selfType);
        m.In = null;
        m.IdentityIn = false;
        return m;
    }

    // ------------------------------------------------------------------ generic instantiations

    Dictionary<string, TypeNode>? subst;                          // generic parameter / associated type -> concrete type
    readonly List<TypeInfo> instances = new();
    readonly Dictionary<string, TypeInfo> instancesByKey = new(StringComparer.Ordinal);
    /// <summary>member USR -> instantiations that bound it (label, selectors, full signature)</summary>
    readonly Dictionary<string, List<(string label, List<string> selectors, bool full)>> instanceHits = new(StringComparer.Ordinal);
    const int MaxInstances = 200, MaxInstanceDepth = 2;

    /// <summary>
    /// Box type for one concrete instantiation that appears in a non-generic signature. A generic struct/class gets a
    /// struct/class box with its members, generic parameters substituted; a protocol with primary associated types
    /// (`any P&lt;A, B&gt;`) gets a protocol box, Self.X substituted. Open generics stay skipped.
    /// </summary>
    TypeInfo Instantiate(TypeInfo generic, TypeNode t)
    {
        var d = generic.Decl;
        var printedKey = t.PrintedName.StartsWith("any ", StringComparison.Ordinal) ? t.PrintedName[4..] : t.PrintedName;
        if (d.DeclKind is not ("Struct" or "Class" or "Protocol")) throw new MapException("generic " + d.DeclKind.ToLowerInvariant() + " (no rule)");
        List<string> names;
        if (d.DeclKind == "Protocol")
        {
            // primary associated types: `protocol Requestable<ResultType, ErrorType>` in the symbol graph
            var m = Regex.Match(d.Sym?.DeclText ?? "", @"^protocol\s+\w+<([^>]+)>");
            if (!m.Success) throw new MapException("protocol with associated type");
            names = m.Groups[1].Value.Split(',').Select(x => "Self." + x.Trim()).ToList();
        }
        else
        {
            var gm = Regex.Match(d.GenericSig ?? "", @"^<([^>]*?)(?: where .*)?>$");
            if (!gm.Success) throw new MapException("generic type");
            names = gm.Groups[1].Value.Split(',').Select(x => x.Trim()).ToList();
        }
        var args = t.Children.Count == names.Count ? t.Children.ToList() : ArgsByName(printedKey, names.Count);
        if (args == null || args.Count != names.Count) throw new MapException("generic type");
        // inside another instantiation, its parameters are replaced first (DataResponse<Success, Failure> in a member)
        if (subst != null) args = args.Select(a => a.Name is "GenericTypeParam" or "DependentMember" && subst.TryGetValue(a.PrintedName, out var x) ? x : a).ToList();
        var key = d.Module + "." + d.QualifiedPath + "<" + string.Join(", ", args.Select(a => a.PrintedName.StartsWith("any ", StringComparison.Ordinal) ? a.PrintedName[4..] : a.PrintedName)) + ">";
        if (instancesByKey.TryGetValue(key, out var known))
            return known.Kind == TKind.Skipped ? throw new MapException($"instantiation {StripModule(key)}: {known.SkipReason}") : known;
        // a new box for a generic library type, only because an extension member of another module (SwiftAdditions) uses
        // it, would bind more of the library (its members for that instantiation) than the library's own signatures do
        if (extMode) throw new MapException($"instantiation {StripModule(key)}, which no signature of the library uses (no rule for an extension member)");
        if (args.Any(a => a.Name is "GenericTypeParam" or "DependentMember" || a.PrintedName.Contains("Self"))) throw new MapException("open generic type");
        int depth = 0;
        foreach (var a in args) depth = Math.Max(depth, a.PrintedName.Count(ch => ch == '<'));
        if (depth >= MaxInstanceDepth || instances.Count >= MaxInstances) throw new MapException("generic type (instantiation too deep or too many)");
        var inst = new TypeInfo
        {
            Decl = d,
            Kind = d.DeclKind switch { "Struct" => d.Conformances.Contains("Error") ? TKind.Skipped : TKind.StructBox, "Class" => TKind.ClassBox, _ => TKind.ProtoBox },
            InstanceArgs = names.Zip(args).ToDictionary(x => x.First, x => x.Second, StringComparer.Ordinal),
            InstanceKey = key,
        };
        if (inst.Kind == TKind.Skipped) inst.SkipReason = "generic error type";
        if (d.DeclKind == "Class" && (d.SuperclassNames.Count > 0 || d.Usr.StartsWith("c:", StringComparison.Ordinal))) { inst.Kind = TKind.Skipped; inst.SkipReason = "generic class with a superclass (no rule)"; }
        // names must keep `Data` and `Data?` apart (the compiler caught DataResponse<Data?, AFError> sharing a box with
        // DataResponse<Data, AFError> when `?` was dropped)
        var argNames = args.Select(a => Naming.Pascal(StripModule(a.PrintedName).Replace("?", "Optional").Replace("[", "ArrayOf").Replace(":", "To")
            .Replace("<", "_").Replace(">", "").Replace(", ", "_").Replace(".", "_"))).ToList();
        inst.SwiftName = generic.SwiftName + "_" + string.Join("_", argNames);
        inst.CsName = generic.CsName + "Of" + string.Concat(argNames);
        while (typeOrder.Any(x => x.CsName == inst.CsName) || instances.Any(x => x.CsName == inst.CsName)) inst.CsName += "_";
        inst.LibName = generic.LibName + "<" + string.Join(", ", args.Select(LibSpelling)) + ">";
        inst.InstanceUsr = d.Usr + "<" + key + ">";
        // the same instantiation can be printed in two ways (through a typealias): one box per Swift name
        var same = instances.FirstOrDefault(x => x.LibName == inst.LibName);
        if (same != null) { instancesByKey[key] = same; return same; }
        while (instances.Any(x => x.SwiftName == inst.SwiftName)) { inst.SwiftName += "_"; inst.CsName += "_"; }
        instancesByKey[key] = inst;
        if (inst.Kind == TKind.Skipped) throw new MapException($"instantiation {StripModule(key)}: {inst.SkipReason}");
        // every type argument must map before anything uses the instantiation
        try { foreach (var a in args) Map(a, new MapCtx()); }
        catch (MapException e)
        {
            inst.Kind = TKind.Skipped;
            inst.SkipReason = "type argument: " + e.Message;
            throw new MapException($"instantiation {StripModule(key)}: {inst.SkipReason}", e.Cascade);
        }
        instances.Add(inst);
        return inst;
    }

    /// <summary>Wrapper spelling of a type argument: library types as the wrapper spells them, others as printed.</summary>
    string LibSpelling(TypeNode a)
    {
        if (a.Usr != null && types.TryGetValue(a.Usr, out var info) && info.Kind != TKind.Skipped) return info.LibName;
        var p = a.PrintedName;
        return p.StartsWith("any ", StringComparison.Ordinal) ? "any " + p[4..] : p;
    }

    /// <summary>Type arguments printed without child nodes (`any Auth0.Requestable&lt;Auth0.UserProfile, Auth0.AuthenticationError&gt;`).</summary>
    List<TypeNode>? ArgsByName(string printed, int count)
    {
        var lt = printed.IndexOf('<');
        if (lt < 0 || !printed.EndsWith(">", StringComparison.Ordinal)) return null;
        var parts = new List<string>();
        int depth = 0, start = lt + 1;
        for (int i = lt + 1; i < printed.Length - 1; i++)
        {
            if (printed[i] == '<') depth++;
            else if (printed[i] == '>') depth--;
            else if (printed[i] == ',' && depth == 0) { parts.Add(printed[start..i].Trim()); start = i + 1; }
        }
        parts.Add(printed[start..^1].Trim());
        if (parts.Count != count) return null;
        var r = new List<TypeNode>();
        foreach (var p in parts)
        {
            if (p.Contains('<')) return null;
            var node = NodeByName(p);
            if (node == null && (Scalars.ContainsKey(p) || p == "Swift.String" || BridgedFoundation.ContainsKey(p)))
                node = new TypeNode { Kind = "TypeNominal", Name = p.Split('.').Last(), PrintedName = p };
            if (node == null) return null;
            r.Add(node);
        }
        return r;
    }

    static string StripModule(string pn)
    {
        if (pn.StartsWith("any ", StringComparison.Ordinal)) pn = pn[4..];
        var i = pn.IndexOf('.');
        return i < 0 ? pn : pn[(i + 1)..];
    }

    readonly SortedSet<string> extraImports = new(StringComparer.Ordinal);

    Mapped MapObjC(TypeNode t)
    {
        var usr = t.Usr!;
        var swift = StripModule(t.PrintedName);
        var mod = (t.PrintedName.StartsWith("any ", StringComparison.Ordinal) ? t.PrintedName[4..] : t.PrintedName).Split('.')[0];
        if (Naming.IsAsciiIdentifier(mod) && mod is not ("Swift" or "Foundation" or "UIKit" or "ObjectiveC") && !modules.Any(m => m.Name == mod))
            extraImports.Add(mod);
        Match m;
        if (usr == "c:objc(cs)OS_dispatch_queue")   // DispatchQueue: bridged to dispatch_queue_t, bound by Microsoft.iOS without [Register]
            return Identity(swift, "global::CoreFoundation.DispatchQueue", true);
        if ((m = Regex.Match(usr, @"^c:objc\(cs\)(\w+)$")).Success)
            // a class another binding of the group declares: its C# type, not a second declaration (two managed types for
            // one Objective-C class would break the registrar)
            return Identity(swift, opt.External.Class(m.Groups[1].Value) ?? PlatformClass(m.Groups[1].Value), true);
        if ((m = Regex.Match(usr, @"^c:objc\(pl\)(\w+)$")).Success && opt.External.Protocol(m.Groups[1].Value) is { } extProto)
        {
            var ep = Identity("any " + swift, extProto, true);
            ep.IsObjcProtocol = true;
            return ep;
        }
        if ((m = Regex.Match(usr, @"^c:objc\(pl\)(\w+)$")).Success)
        {
            var cs = platform.Protocol(m.Groups[1].Value) ?? throw new MapException($"Objective-C protocol {m.Groups[1].Value} not in Microsoft.iOS");
            return Identity("any " + swift, "global::" + cs, true);
        }
        if ((m = Regex.Match(usr, @"^c:@E@(\w+)$")).Success)
        {
            var cs = platform.ValueType(m.Groups[1].Value, true) ?? throw new MapException($"C enum {m.Groups[1].Value} not in Microsoft.iOS");
            return Identity(swift, "global::" + cs, false);
        }
        if ((m = Regex.Match(usr, @"^c:@S@(\w+)$")).Success || (m = Regex.Match(usr, @"^c:@SA@(\w+)$")).Success)
        {
            var cs = platform.ValueType(m.Groups[1].Value, false) ?? throw new MapException($"C struct {m.Groups[1].Value} not in Microsoft.iOS");
            return Identity(swift, "global::" + cs, false);
        }
        if ((m = Regex.Match(usr, @"^c:@M@(\w+)@objc\(cs\)(\w+)$")).Success && !modules.Any(x => x.Name == m.Groups[1].Value)
            && opt.External.Class(m.Groups[2].Value, m.Groups[1].Value) is { } extSwiftClass)
            return Identity(swift.Contains('.') ? swift : mod + "." + swift, extSwiftClass, true);
        if ((m = Regex.Match(usr, @"^c:@M@(\w+)@objc\(cs\)(\w+)$")).Success && !modules.Any(x => x.Name == m.Groups[1].Value))
        {
            // an @objc class of another module of the package: C# sees it as NSObject (binding it by name makes the
            // static registrar reference _OBJC_CLASS_$_Name, which the framework does not export: Stripe app link
            // failure); handing one back to the library is checked by the wrapper
            var full = swift.Contains('.') ? swift : mod + "." + swift;
            usesCheckedCast = true;
            var r = new Mapped
            {
                Swift = "NSObject", Cs = "global::Foundation.NSObject", Obj = true, InThrows = true, IdentityOut = true,
                In = x => $"(try nbCheckedCast({x}, to: {full}.self, \"{full}\"))",
                Out = e => e,
            };
            return r;
        }
        if (usr.StartsWith("c:@M@", StringComparison.Ordinal))
            throw new MapException($"Objective-C type {t.PrintedName} from a module that is not wrapped");
        if (usr.StartsWith("c:@T@", StringComparison.Ordinal)) throw new MapException($"C typedef {t.PrintedName}");
        throw new MapException($"C type {t.PrintedName}");
    }

    Mapped MapLib(TypeInfo info)
    {
        if (opt.DroppedSwift.Contains(info.Usr))
            throw new MapException($"depends on type {info.Decl.QualifiedPath} dropped by the compile fallback", cascade: true);
        var path = info.Decl.QualifiedPath;
        Mapped r;
        switch (info.Kind)
        {
            case TKind.Skipped:
                throw new MapException($"uses skipped type {path} ({info.SkipReason})");
            case TKind.ClassBox:
                r = new Mapped { Swift = info.SwiftName, Cs = info.CsName, Obj = true, In = x => $"{x}.{info.InnerProp}", Out = e => $"{info.SwiftName}.wrap({e})" };
                break;
            case TKind.StructBox:
                r = new Mapped { Swift = info.SwiftName, Cs = info.CsName, Obj = true, In = x => $"{x}.inner", Out = e => $"{info.SwiftName}(nbValue: {e})", StructBox = info };
                break;
            case TKind.PayloadEnum:
                r = new Mapped { Swift = info.SwiftName, Cs = info.CsName, Obj = true, In = x => $"{x}.inner", Out = e => $"{info.SwiftName}(nbValue: {e})" };
                break;
            case TKind.SimpleEnum when info.RawOptions is { } ro:
                r = new Mapped { Swift = ro.Swift, Cs = ro.Cs, Obj = false, In = x => $"{info.LibName}(rawValue: {x})", Out = e => $"{e}.rawValue", NumberAccessor = ro.Acc, ScalarSwift = ro.Swift };
                break;
            case TKind.SimpleEnum:
                if (IsCaseless(info)) throw new MapException($"caseless enum {path} used as a value");
                // a C enum with known values: the library type itself, as its raw value (no wrapper enum, no conversion)
                if (info.CEnumUnderlying != null) { r = Identity(info.LibName, info.CsName, false); r.IsSimpleEnum = true; break; }
                // a value of a non-exhaustive enum may be the Unknown case, which has no library value: checked
                r = info.HasUnknown
                    ? new Mapped { Swift = info.SwiftName, Cs = info.CsName, Obj = false, In = x => $"(try {x}.nbChecked())", InThrows = true, Out = e => $"{info.SwiftName}({e})", IsSimpleEnum = true }
                    : new Mapped { Swift = info.SwiftName, Cs = info.CsName, Obj = false, In = x => $"{x}.nbInner", Out = e => $"{info.SwiftName}({e})", IsSimpleEnum = true };
                break;
            case TKind.ProtoBox:
                r = new Mapped { Swift = info.SwiftName, Cs = info.CsName, Obj = true, In = x => $"{x}.inner", Out = e => $"{info.SwiftName}(nbInner: {e})", Existential = info };
                break;
            case TKind.Protocol:
                r = new Mapped { Swift = info.SwiftName, Cs = "I" + info.CsName, Obj = true, In = x => $"nbIn_{info.SwiftName}({x}, weak: false)", Out = e => $"nbOut_{info.SwiftName}({e})", Protocol = info, Existential = info };
                break;
            case TKind.ObjcClass:
                r = Identity(info.LibName, info.CsName, true);
                break;
            case TKind.GenericAncestorClass:
                // handed out as its bindable ancestor; it cannot be handed back (no Objective-C name to check against)
                r = new Mapped { Swift = info.SwiftBase!, Cs = info.CsBase!, Obj = true, Out = e => e, IdentityOut = true };
                break;
            case TKind.ObjcProtocol:
                r = Identity("any " + info.LibName, "I" + info.CsName, true);
                r.IsObjcProtocol = true;
                break;
            case TKind.ErrorType:
                r = new Mapped { Swift = "NSError", Cs = "global::Foundation.NSError", Obj = true, In = null, Out = e => $"({e} as NSError)" };
                break;
            case TKind.SwiftUIView:
                throw new MapException($"SwiftUI view {path} as a value (only its initializers are bound, as hosting controllers)");
            default:
                throw new MapException("unsupported type kind");
        }
        r.Deps.Add(info.Usr);
        return r;
    }

    Mapped MapComposition(TypeNode t, MapCtx c)
    {
        var parts = t.PrintedName.Replace("any ", "").Split('&').Select(p => p.Trim()).ToList();
        var real = parts.Where(p => !MarkerProtocols.Contains(p) && p is not ("Swift.Sendable" or "Swift.AnyObject")).ToList();
        if (real.Count == 1)
        {
            var child = t.Children.FirstOrDefault(k => k.PrintedName.Replace("any ", "") == real[0]);
            if (child != null) return Map(child, c);
        }
        if (real.Count == 0) return Identity("AnyObject", "global::Foundation.NSObject", true);
        // `SomeObjCClass & SomeObjCProtocol`: C# passes the class; the wrapper checks the protocol before the call
        var kids = real.Select(p => t.Children.FirstOrDefault(k => k.PrintedName.Replace("any ", "") == p) ?? NodeByName(p)).ToList();
        if (kids.All(k => k != null))
        {
            var ms = kids.Select(k => Map(k!, c)).ToList();
            var classes = ms.Where(m => m.IdentityIn && m.IdentityOut && m.Obj && !m.IsObjcProtocol && !m.Cs.StartsWith("global::Foundation.NSObject", StringComparison.Ordinal)
                                        && !m.Swift.StartsWith("any ", StringComparison.Ordinal)).ToList();
            var protos = ms.Where(m => m.IdentityIn && m.IdentityOut && (m.IsObjcProtocol || m.Swift.StartsWith("any ", StringComparison.Ordinal))).ToList();
            if (classes.Count == 1 && protos.Count == ms.Count - 1)
            {
                var cls = classes[0];
                var comp = string.Join(" & ", real);
                usesCheckedCast = true;
                var r = new Mapped
                {
                    Swift = cls.Swift, Cs = cls.Cs, Obj = true, InThrows = true, IdentityOut = true,
                    In = x => $"(try nbCheckedCast({x}, to: ({comp}).self, \"{comp.Replace("\"", "")}\"))",
                    Out = e => e,
                };
                foreach (var m in ms) r.Deps.UnionWith(m.Deps);
                return r;
            }
        }
        throw new MapException("protocol composition");
    }

    bool usesCheckedCast;

    /// <summary>A type printed without a node of its own (inside a composition): a library type or a platform class/protocol.</summary>
    TypeNode? NodeByName(string printed)
    {
        if (typesByPath.TryGetValue(printed, out var own)) return new TypeNode { Kind = "TypeNominal", Name = own.Decl.Name, PrintedName = printed, Usr = own.Usr };
        var dot = printed.IndexOf('.');
        if (dot < 0 || modules.Any(m => m.Name == printed[..dot])) return null;
        var last = printed[(dot + 1)..];
        if (!Naming.IsAsciiIdentifier(last)) return null;
        if (platform.Class(last) != null) return new TypeNode { Kind = "TypeNominal", Name = last, PrintedName = printed, Usr = "c:objc(cs)" + last };
        if (platform.Protocol(last) != null) return new TypeNode { Kind = "TypeNominal", Name = last, PrintedName = printed, Usr = "c:objc(pl)" + last };
        return null;
    }
    Dictionary<string, TypeNode>? aliasTargets;

    TypeNode? AliasTarget(string usr)
    {
        if (aliasTargets == null)
        {
            aliasTargets = new Dictionary<string, TypeNode>(StringComparer.Ordinal);
            void Walk(IEnumerable<Decl> ds)
            {
                foreach (var d in ds)
                {
                    if (d.Kind == "TypeAlias" && d.Types.Count == 1 && d.GenericSig == null && ExclusionReason(d) == null)
                    {
                        aliasTargets.TryAdd(d.Usr, d.Types[0]);
                        aliasTargets.TryAdd(d.Module + "." + d.QualifiedPath, d.Types[0]);   // printed without a USR
                    }
                    if (d.IsType && !d.IsExternal) Walk(d.Members);
                }
            }
            foreach (var m in modules) Walk(m.Decls);
        }
        return aliasTargets.TryGetValue(usr, out var t) ? t : null;
    }

    Mapped MapOptional(TypeNode inner, MapCtx c)
    {
        // a substituted generic parameter may itself be optional (`Success?` with Success = Data?)
        while (subst != null && inner.Name is "GenericTypeParam" or "DependentMember" && subst.TryGetValue(inner.PrintedName, out var concrete)) inner = concrete;
        if (inner.Name is "Optional" or "ImplicitlyUnwrappedOptional") throw new MapException("nested optional");
        var m = Map(inner, c.With(false));
        if (m.IsVoid) throw new MapException("optional Void");
        if (m.Obj)
        {
            var r = new Mapped
            {
                Swift = m.IsClosure ? $"({m.Swift})?" : (m.Swift.StartsWith("any ", StringComparison.Ordinal) ? $"({m.Swift})?" : m.Swift + "?"),
                Cs = m.Cs, CsNullable = true, Obj = true, IsClosure = m.IsClosure, Protocol = m.Protocol, OptionalProtocol = m.Protocol != null, IsObjcProtocol = m.IsObjcProtocol,
                IdentityIn = m.IdentityIn, IdentityOut = m.IdentityOut,
            };
            r.Deps.UnionWith(m.Deps);
            r.InThrows = m.InThrows;
            if (m.In != null) r.In = m.IdentityIn ? x => x : m.InThrows ? x => { var v = V(); return $"(try {x}.map {{ {v} in {m.In(v)} }})"; } : x => { var v = V(); return $"{x}.map {{ {v} in {m.In(v)} }}"; };
            if (m.Out != null) r.Out = m.IdentityOut ? e => e : e => { var v = V(); return $"{e}.map {{ {v} in {m.Out(v)} }}"; };
            return r;
        }
        if (m.NumberAccessor != null)
        {
            var acc = m.NumberAccessor;
            var sw = m.ScalarSwift!;
            // C# sees the nullable scalar itself ([BindAs (typeof (nint?))]): it cannot hold 2.5 for an Int?, so the conversion
            // in is exact; where bgen allows no [BindAs] (protocols, blocks) a value flowing in has no exact C# type
            return new Mapped
            {
                Swift = "NSNumber?", Cs = "global::Foundation.NSNumber", CsNullable = true, Obj = true, BindAs = m.Cs + "?", FloatNumber = sw is "Double" or "Float" or "CGFloat",
                In = x => { var v = V(); return sw == "CGFloat" ? $"{x}.map {{ {v} in CGFloat({v}.doubleValue) }}" : $"{x}.map {{ {v} in {v}.{acc} }}"; },
                Out = e => { var v = V(); return sw == "CGFloat" ? $"{e}.map {{ {v} in NSNumber(value: Double({v})) }}" : $"{e}.map {{ {v} in NSNumber(value: {v}) }}"; },
            };
        }
        throw new MapException($"optional {StripModule(inner.PrintedName)} (not an object type)");
    }

    Mapped MapArray(TypeNode t, MapCtx c)
    {
        if (t.Children.Count != 1) throw new MapException("array without element type");
        var el = t.Children[0];
        if (el.Name is "Optional" or "ImplicitlyUnwrappedOptional") throw new MapException("array of optionals");
        if (el.Kind == "TypeFunc") throw new MapException("array of closures");
        var m = Map(el, c.With(false));
        if (m.IsVoid || m.IsSimpleEnum) throw new MapException("array of " + StripModule(el.PrintedName));
        if (!m.Obj && m.NumberAccessor == null) throw new MapException("array of non-object type " + StripModule(el.PrintedName));
        if (m.SendableValue) return SendableCollection(false);
        if (m.Swift.StartsWith("[", StringComparison.Ordinal)) throw new MapException("nested collection");
        if (m.InThrows) throw new MapException("nested checked collection");
        // Objective-C collections are bridged with a forced cast per element, which cannot check a Swift protocol:
        // the wrapper takes [Any] and checks every element itself (CheckedCollection)
        if (m.Existential != null) return CheckedCollection(m.Existential, false);
        if (m.NumberAccessor != null)
        {
            // NSNumber[] can hold any number (2.5 for [Int]), and Swift's bridging traps on one that does not fit: the
            // wrapper takes [Any] and converts every element exactly, throwing an NSError before the library is called
            usesCollections = true;
            var sr = new Mapped
            {
                Swift = "[Any]", Obj = true, Cs = "global::Foundation.NSNumber[]", InThrows = true,
                In = x => $"(try nbcArr({x}, \"element\") {{ nbe, nbat in {ElemConv(m, "nbe", "nbat")} }})",
                Out = e => $"({e} as [Any])",
            };
            return sr;
        }
        // object arrays keep their typed C# arrays (UIView[], string[], box[]): C# fixes the element class, as for
        // Microsoft's own bindings of NSArray<T> parameters
        var r = new Mapped
        {
            Swift = $"[{m.Swift}]", Obj = true, IdentityIn = m.IdentityIn, IdentityOut = m.IdentityOut,
            Cs = m.Cs + "[]",
        };
        r.Deps.UnionWith(m.Deps);
        if (m.In != null) r.In = m.IdentityIn ? x => x : x => { var v = V(); return $"{x}.map {{ {v} in {m.In(v)} }}"; };
        if (m.Out != null) r.Out = m.IdentityOut ? e => e : e => { var v = V(); return $"{e}.map {{ {v} in {m.Out(v)} }}"; };
        return r;
    }

    Mapped MapDictionary(TypeNode t, MapCtx c)
    {
        if (t.Children.Count != 2) throw new MapException("dictionary without key/value types");
        var k = t.Children[0];
        // a key that is an Objective-C typed string enum ([UIApplication.OpenURLOptionsKey: Any], Facebook
        // [AppEvents.ParameterName: Any]): a string in Objective-C, rebuilt with init(rawValue:) in the wrapper
        var keyTyped = TypedStringSpelling(k);
        // a key that is an Objective-C object class (Intercom [NSNumber: Any]): checked like the values
        Mapped? keyObj = null;
        if (keyTyped == null && k.PrintedName is not ("Swift.String" or "Swift.AnyHashable"))
        {
            try { keyObj = Map(k, c.With(false)); } catch (MapException) { keyObj = null; }
            if (keyObj == null || !(keyObj.Obj && keyObj.IdentityIn && keyObj.IdentityOut) || keyObj.IsClosure || keyObj.Existential != null || keyObj.IsObjcProtocol
                || keyObj.Swift is "Any" or "AnyObject" or "AnyHashable" || !keyObj.Cs.StartsWith("global::", StringComparison.Ordinal))
                throw new MapException("dictionary key " + StripModule(k.PrintedName));
        }
        var vNode = t.Children[1];
        if (vNode.Name is "Optional" or "ImplicitlyUnwrappedOptional") throw new MapException("dictionary of optionals");
        if (vNode.Kind == "TypeFunc") throw new MapException("dictionary of closures");
        // a typed string enum as the value (Firebase [ConsentType: ConsentStatus]): a string the same way
        var valTyped = TypedStringSpelling(vNode);
        var m = valTyped != null
            ? new Mapped { Swift = "String", Cs = "string", Obj = true, In = x => $"{valTyped}(rawValue: {x})", Out = e => $"{e}.rawValue" }
            : Map(vNode, c.With(false));
        if (keyTyped != null && (m.SendableValue || m.Existential != null)) throw new MapException("dictionary keyed by " + StripModule(k.PrintedName) + " with protocol values (no rule)");
        if (m.IsVoid || m.IsSimpleEnum || (!m.Obj && m.NumberAccessor == null)) throw new MapException("dictionary value " + StripModule(vNode.PrintedName));
        if (m.SendableValue)
        {
            if (k.PrintedName != "Swift.String") throw new MapException("dictionary of any Sendable with key " + StripModule(k.PrintedName));
            return SendableCollection(true);
        }
        if (m.Swift.StartsWith("[", StringComparison.Ordinal)) throw new MapException("nested collection");
        if (m.InThrows) throw new MapException("nested checked collection");
        if (m.Existential != null)
        {
            if (k.PrintedName != "Swift.String") throw new MapException("dictionary of protocol existentials with key " + StripModule(k.PrintedName));
            return CheckedCollection(m.Existential, true);
        }
        // an NSDictionary from C# can hold any keys and values, and Swift's bridging to [String: T] traps on the first
        // that does not fit: the wrapper takes [AnyHashable: Any] and converts every entry, throwing an NSError before
        // the library is called; C# sees the typed NSDictionary<K, V>
        if (keyObj != null)
        {
            if (m.SendableValue || m.Existential != null) throw new MapException("dictionary keyed by " + StripModule(k.PrintedName) + " with protocol values (no rule)");
            usesCollections = true;
            var ko = new Mapped
            {
                Swift = "[AnyHashable: Any]", Obj = true, InThrows = true,
                Cs = $"global::Foundation.NSDictionary<{ElemCs(keyObj)}, {ElemCs(m)}>",
            };
            ko.Deps.UnionWith(m.Deps);
            ko.Deps.UnionWith(keyObj.Deps);
            if (m.In != null) ko.In = x => $"(try nbcDictO({x}, \"value\", {{ nbk, nbat in try nbcAs(nbk, ({keyObj.Swift}).self, nbat) }}) {{ nbe, nbat in {ElemConv(m, "nbe", "nbat")} }})";
            if (m.Out != null) ko.Out = m.IdentityOut ? e => $"({e} as [AnyHashable: Any])" : e => { var v = V(); return $"({e}.mapValues {{ {v} in {m.Out(v)} }} as [AnyHashable: Any])"; };
            return ko;
        }
        if (keyTyped != null)
        {
            usesCollections = true;
            var tr = new Mapped
            {
                Swift = "[AnyHashable: Any]", Obj = true, InThrows = true,
                Cs = $"global::Foundation.NSDictionary<global::Foundation.NSString, {ElemCs(m)}>",
            };
            tr.Deps.UnionWith(m.Deps);
            if (m.In != null) tr.In = x => $"(try nbcDictK({x}, \"value\", {{ {keyTyped}(rawValue: $0) }}) {{ nbe, nbat in {ElemConv(m, "nbe", "nbat")} }})";
            if (m.Out != null) tr.Out = e => { var v = V(); return $"nbcOutDictK({e}) {{ {v} in {(m.IdentityOut ? v : m.Out(v))} }}"; };
            return tr;
        }
        bool stringKeys = k.PrintedName == "Swift.String";
        if (!stringKeys && m.IdentityIn && m.IdentityOut && m.Swift == "Any")
        {
            // [AnyHashable: Any] (an untyped NSDictionary of an Objective-C API): every key and value an NSDictionary can
            // hold fits, so nothing needs a check and the member keeps its natural signature
            return new Mapped { Swift = "[AnyHashable: Any]", Obj = true, Cs = "global::Foundation.NSDictionary<global::Foundation.NSObject, global::Foundation.NSObject>", IdentityIn = true, IdentityOut = true, In = x => x, Out = e => e };
        }
        usesCollections = true;
        var r = new Mapped
        {
            Swift = "[AnyHashable: Any]", Obj = true, InThrows = true,
            Cs = $"global::Foundation.NSDictionary<{(stringKeys ? "global::Foundation.NSString" : "global::Foundation.NSObject")}, {ElemCs(m)}>",
        };
        r.Deps.UnionWith(m.Deps);
        if (m.In != null) r.In = x => $"(try nbcDict{(stringKeys ? "" : "H")}({x}, \"value\") {{ nbe, nbat in {ElemConv(m, "nbe", "nbat")} }})";
        if (m.Out != null) r.Out = m.IdentityOut ? e => $"({e} as [AnyHashable: Any])" : e => { var v = V(); return $"({e}.mapValues {{ {v} in {m.Out(v)} }} as [AnyHashable: Any])"; };
        return r;
    }

    bool usesCollections;

    /// <summary>
    /// An Objective-C typed string enum (NS_TYPED_ENUM / NS_TYPED_EXTENSIBLE_ENUM / NS_STRING_ENUM: a C typedef, USR
    /// c:@T@Name, that Swift imports as a struct over its raw value): its Swift spelling, else null. A library-owned one
    /// must have a String raw value; for a platform one (UIApplication.OpenURLOptionsKey) the dictionaries that use it are
    /// NSString-keyed in Objective-C, and a raw type that is not String would fail the wrapper's compile, which drops the
    /// member (fail closed).
    /// </summary>
    string? TypedStringSpelling(TypeNode n)
    {
        // (USR c:@T@Name, or c:File.h@T@Name for a typedef of a module's own header)
        if (n.Kind != "TypeNominal" || n.Usr == null || !Regex.IsMatch(n.Usr, @"^c:[^@]*@T@\w+$")) return null;
        if (types.TryGetValue(n.Usr, out var info))
        {
            var raw = info.Decl.Members.FirstOrDefault(x => x.Kind == "Var" && x.Name == "rawValue")?.Types.FirstOrDefault();
            if (raw != null) raw = Unalias(raw);
            return raw?.PrintedName == "Swift.String" && !opt.DroppedSwift.Contains(info.Usr) ? info.LibName : null;
        }
        var mod = n.PrintedName.Split('.')[0];
        if (!Naming.IsAsciiIdentifier(mod) || modules.Any(x => x.Name == mod)) return null;
        if (mod is not ("Swift" or "Foundation" or "UIKit" or "ObjectiveC")) extraImports.Add(mod);
        return n.PrintedName;
    }

    /// <summary>C# element type of a typed Foundation collection (a generic argument must be an NSObject type).</summary>
    /// Types of the binding itself (boxes, protocol interfaces) cannot be generic arguments in an API definition
    /// (CS0311: the definition interfaces are not INativeObject): their collections are typed with NSObject.
    static string ElemCs(Mapped m) =>
        m.NumberAccessor != null ? "global::Foundation.NSNumber" : m.Cs == "string" ? "global::Foundation.NSString"
        : m.Cs.StartsWith("global::", StringComparison.Ordinal) ? m.Cs : "global::Foundation.NSObject";

    /// <summary>Checked conversion of one collection element (an Any) to the library type: exact for integers and
    /// Bool (Swift's NSNumber bridging), by value for floating point, by dynamic cast for objects.</summary>
    static string ElemConv(Mapped m, string v, string at)
    {
        if (m.NumberAccessor != null)
            return m.ScalarSwift switch
            {
                "Double" => $"(try nbcNumber({v}, {at})).doubleValue",
                "Float" => $"(try nbcNumber({v}, {at})).floatValue",
                "CGFloat" => $"CGFloat((try nbcNumber({v}, {at})).doubleValue)",
                _ => $"(try nbcAs({v}, {m.ScalarSwift}.self, {at}))",
            };
        return m.In!($"(try nbcAs({v}, ({m.Swift}).self, {at}))");
    }

    readonly SortedSet<string> castHelpers = new(StringComparer.Ordinal);

    bool usesSendable;

    /// <summary>
    /// `any Sendable` (Alamofire `Parameters = [String: any Sendable]`). Swift cannot cast a value to `any Sendable`
    /// dynamically, so the wrapper takes `Any` (NSObject in C#) and converts known Foundation values explicitly
    /// (nbToSendable): NSNumber by its stored type (CFBoolean -> Bool, floating point -> Double, integers -> Int when
    /// exactly representable), NSString -> String, NSDate/NSData/NSURL -> Date/Data/URL, NSNull, and NSArray /
    /// NSDictionary (string keys) of these, recursively. Anything else makes the call throw before the library is
    /// called (an NSError in C#). Out of the library a value is handed out as `Any`.
    /// </summary>
    Mapped MapSendable()
    {
        usesSendable = true;
        return new Mapped
        {
            Swift = "Any", Cs = "global::Foundation.NSObject", Obj = true, InThrows = true, SendableValue = true,
            In = x => $"(try nbToSendable({x}, \"value\"))", Out = e => $"({e} as Any)",
        };
    }

    /// <summary>[any Sendable] / [String: any Sendable]: NSObject[] / NSDictionary, every element converted by nbToSendable.</summary>
    Mapped SendableCollection(bool dictionary)
    {
        usesSendable = true;
        return new Mapped
        {
            Swift = dictionary ? "[AnyHashable: Any]" : "[Any]",
            Cs = dictionary ? "global::Foundation.NSDictionary<global::Foundation.NSString, global::Foundation.NSObject>" : "global::Foundation.NSObject[]",
            Obj = true, InThrows = true,
            In = x => dictionary ? $"(try nbToSendableDict({x}, \"value\"))" : $"(try nbToSendableArray({x}, \"element\"))",
            Out = e => dictionary ? $"({e} as [AnyHashable: Any])" : $"({e} as [Any])",
        };
    }

    /// <summary>
    /// [any P] / [String: any P] of a library protocol P: the wrapper takes [Any] / [String: Any] (NSArray /
    /// NSDictionary in C#) and converts every element with nbCast_P, which accepts a .NET implementation or box of
    /// P, a value that conforms to P directly, or a bridged Foundation value whose Swift type conforms to P. Any
    /// other element makes the call throw (an NSError in C#) before the library is called.
    /// </summary>
    Mapped CheckedCollection(TypeInfo p, bool dictionary)
    {
        if (p.Kind is not (TKind.Protocol or TKind.ProtoBox)) throw new MapException("collection of protocol existentials (no rule)");
        castHelpers.Add(p.Usr);
        var n = p.SwiftName;
        var r = new Mapped
        {
            Swift = dictionary ? "[AnyHashable: Any]" : "[Any]",
            Cs = dictionary ? "global::Foundation.NSDictionary<global::Foundation.NSString, global::Foundation.NSObject>" : "global::Foundation.NSObject[]",
            Obj = true, InThrows = true,
            In = x => dictionary ? $"(try nbCastDict_{n}({x}))" : $"(try nbCastArray_{n}({x}))",
            Out = e => dictionary ? $"nbOutDict_{n}({e})" : $"nbOutArray_{n}({e})",
        };
        r.Deps.Add(p.Usr);
        return r;
    }

    static readonly (string usr, string swift)[] BridgedConformers =
    {
        ("s:SS", "String"), ("s:10Foundation4DateV", "Foundation.Date"), ("s:10Foundation3URLV", "Foundation.URL"),
        ("s:10Foundation4DataV", "Foundation.Data"), ("s:10Foundation4UUIDV", "Foundation.UUID"),
    };

    /// <summary>nbCast_P and friends for every protocol used in a checked collection (appended at the end, owned by P).</summary>
    void EmitCastHelpers()
    {
        if (usesSendable)
        {
            foreach (var line in new[]
            {
                "",
                "func nbSendableError(_ at: String, _ v: Any, _ why: String) -> NSError {",
                "    NSError(domain: \"NativeBinding\", code: 3, userInfo: [NSLocalizedDescriptionKey: \"\\(at): a value of type \\(type(of: v)) cannot be passed as 'any Sendable': \\(why)\"])",
                "}",
                "func nbToSendable(_ v: Any, _ at: String) throws -> any Sendable {",
                "    if let n = v as? NSNumber {",
                "        if CFGetTypeID(n as CFTypeRef) == CFBooleanGetTypeID() { return n.boolValue }",
                "        switch CFNumberGetType(n as CFNumber) {",
                "        case .float32Type, .float64Type, .floatType, .doubleType, .cgFloatType: return n.doubleValue",
                "        default:",
                "            guard n == NSNumber(value: n.intValue) else { throw nbSendableError(at, v, \"the number does not fit Int\") }",
                "            return n.intValue",
                "        }",
                "    }",
                "    if let s = v as? String { return s }",
                "    if v is NSNull { return NSNull() }",
                "    if let x = v as? Date { return x }",
                "    if let x = v as? Data { return x }",
                "    if let x = v as? URL { return x }",
                "    if let a = v as? NSArray { return try nbToSendableArray(a as [AnyObject], at) }",
                "    if let d = v as? NSDictionary {",
                "        var r = [String: any Sendable]()",
                "        for (k, x) in d {",
                "            guard let ks = k as? String else { throw nbSendableError(at, k, \"dictionary keys must be strings\") }",
                "            r[ks] = try nbToSendable(x, \"\\(at)['\\(ks)']\")",
                "        }",
                "        return r",
                "    }",
                "    throw nbSendableError(at, v, \"supported are NSNumber, NSString, NSDate, NSData, NSURL, NSNull and NSArray / NSDictionary of these\")",
                "}",
                "func nbToSendableArray(_ a: [Any], _ at: String) throws -> [any Sendable] {",
                "    try a.enumerated().map { try nbToSendable($0.element, \"\\(at)[\\($0.offset)]\") }",
                "}",
                "func nbToSendableDict(_ d: [AnyHashable: Any], _ at: String) throws -> [String: any Sendable] {",
                "    var entries = [(String, Any)]()",
                "    for (k, x) in d {",
                "        guard let ks = k.base as? String else { throw nbSendableError(at, k.base, \"dictionary keys must be strings\") }",
                "        entries.append((ks, x))",
                "    }",
                "    var r = [String: any Sendable]()",
                "    for (k, x) in entries.sorted(by: { $0.0 < $1.0 }) { r[k] = try nbToSendable(x, \"\\(at)['\\(k)']\") }",
                "    return r",
                "}",
            }) sw.Add(line, "helpers");
        }
        if (usesCollections)
        {
            foreach (var line in new[]
            {
                "",
                "func nbCheckError(_ at: String, _ v: Any, _ expected: String) -> NSError {",
                "    NSError(domain: \"NativeBinding\", code: 2, userInfo: [NSLocalizedDescriptionKey: \"\\(at): a value of type \\(type(of: v)) is not \\(expected)\"])",
                "}",
                "/// Exact: an NSNumber becomes an integer or Bool only if the value fits (Swift's NSNumber bridging rules).",
                "func nbcAs<T>(_ v: Any, _ t: T.Type, _ at: String) throws -> T {",
                "    if let x = v as? T { return x }",
                "    throw nbCheckError(at, v, \"\\(T.self)\")",
                "}",
                "func nbcNumber(_ v: Any, _ at: String) throws -> NSNumber {",
                "    if let n = v as? NSNumber { return n }",
                "    throw nbCheckError(at, v, \"a number\")",
                "}",
                "func nbcArr<V>(_ a: [Any], _ at: String, _ conv: (Any, String) throws -> V) throws -> [V] {",
                "    try a.enumerated().map { try conv($0.element, \"\\(at)[\\($0.offset)]\") }",
                "}",
                "func nbcSet<V: Hashable>(_ s: NSSet, _ at: String, _ conv: (Any, String) throws -> V) throws -> Set<V> {",
                "    var r = Set<V>()",
                "    for e in s { r.insert(try conv(e, at)) }",
                "    return r",
                "}",
                "func nbcDict<V>(_ d: [AnyHashable: Any], _ at: String, _ conv: (Any, String) throws -> V) throws -> [String: V] {",
                "    var r = [String: V]()",
                "    for (k, v) in d {",
                "        guard let ks = k.base as? String else { throw nbCheckError(\"\\(at) key\", k.base, \"String\") }",
                "        r[ks] = try conv(v, \"\\(at)['\\(ks)']\")",
                "    }",
                "    return r",
                "}",
                "func nbcDictK<K: Hashable, V>(_ d: [AnyHashable: Any], _ at: String, _ key: (String) -> K, _ conv: (Any, String) throws -> V) throws -> [K: V] {",
                "    var r = [K: V]()",
                "    for (k, v) in d {",
                "        guard let ks = k.base as? String else { throw nbcCheckErrorKey(at, k.base) }",
                "        r[key(ks)] = try conv(v, \"\\(at)['\\(ks)']\")",
                "    }",
                "    return r",
                "}",
                "func nbcDictO<K: Hashable, V>(_ d: [AnyHashable: Any], _ at: String, _ key: (Any, String) throws -> K, _ conv: (Any, String) throws -> V) throws -> [K: V] {",
                "    var r = [K: V]()",
                "    for (k, v) in d { r[try key(k.base, \"\\(at) key\")] = try conv(v, \"\\(at)['\\(k)']\") }",
                "    return r",
                "}",
                "func nbcCheckErrorKey(_ at: String, _ k: Any) -> NSError { nbCheckError(\"\\(at) key\", k, \"String\") }",
                "func nbcOutDictK<K: RawRepresentable & Hashable, V>(_ d: [K: V], _ conv: (V) -> Any) -> [AnyHashable: Any] where K.RawValue == String {",
                "    var r = [AnyHashable: Any]()",
                "    for (k, v) in d { r[k.rawValue] = conv(v) }",
                "    return r",
                "}",
                "func nbcDictH<V>(_ d: [AnyHashable: Any], _ at: String, _ conv: (Any, String) throws -> V) throws -> [AnyHashable: V] {",
                "    var r = [AnyHashable: V]()",
                "    for (k, v) in d { r[k] = try conv(v, \"\\(at)['\\(k)']\") }",
                "    return r",
                "}",
            }) sw.Add(line, "helpers");
        }
        if (usesCheckedCast)
        {
            sw.Add("", "helpers");
            sw.Add("func nbCheckedCast<T>(_ v: Any, to: T.Type, _ what: String) throws -> T {", "helpers");
            sw.Add("    if let x = v as? T { return x }", "helpers");
            sw.Add("    throw NSError(domain: \"NativeBinding\", code: 2, userInfo: [NSLocalizedDescriptionKey: \"a value of type \\(type(of: v)) is not \\(what)\"])", "helpers");
            sw.Add("}", "helpers");
        }
        foreach (var p in typeOrder.Where(t => castHelpers.Contains(t.Usr) && t.Kind is TKind.Protocol or TKind.ProtoBox))
        {
            var id = p.Usr;
            var n = p.SwiftName;
            var lib = p.LibName;
            var conformers = modules.Where(m => !opt.ExtensionModules.Contains(m.Name)).SelectMany(m => m.Decls).Where(x => x.IsExternal && x.IsType && x.Conformances.Contains(p.Decl.Name))
                .Select(x => x.Usr).ToHashSet(StringComparer.Ordinal);
            sw.Add("", id);
            sw.Add($"func nbCast_{n}(_ v: Any, _ at: String) throws -> any {lib} {{", id);
            if (p.Kind == TKind.Protocol) sw.Add($"    if let x = v as? {n} {{ return nbIn_{n}(x, weak: false) }}", id);
            else sw.Add($"    if let x = v as? {n} {{ return x.inner }}", id);
            sw.Add($"    if let x = v as? any {lib} {{ return x }}", id);
            foreach (var (usr, swift) in BridgedConformers)
                if (conformers.Contains(usr)) sw.Add($"    if let x = v as? {swift} {{ return x }}", id);
            sw.Add($"    throw NSError(domain: \"NativeBinding\", code: 2, userInfo: [NSLocalizedDescriptionKey: \"\\(at): a value of type \\(type(of: v)) does not conform to {p.Decl.Module}.{p.Decl.QualifiedPath}\"])", id);
            sw.Add("}", id);
            sw.Add($"func nbCastArray_{n}(_ a: [Any]) throws -> [any {lib}] {{", id);
            sw.Add($"    try a.enumerated().map {{ try nbCast_{n}($0.element, \"element \\($0.offset)\") }}", id);
            sw.Add("}", id);
            sw.Add($"func nbCastDict_{n}(_ d: [AnyHashable: Any]) throws -> [String: any {lib}] {{", id);
            sw.Add($"    var r = [String: any {lib}]()", id);
            sw.Add("    for (k, v) in d {", id);
            sw.Add("        guard let ks = k.base as? String else { throw NSError(domain: \"NativeBinding\", code: 2, userInfo: [NSLocalizedDescriptionKey: \"a key of type \\(type(of: k.base)) is not a String\"]) }", id);
            sw.Add($"        r[ks] = try nbCast_{n}(v, \"value for key '\\(ks)'\")", id);
            sw.Add("    }", id);
            sw.Add("    return r", id);
            sw.Add("}", id);
            sw.Add($"func nbOutAny_{n}(_ v: any {lib}) -> Any {{", id);
            if (p.Kind == TKind.Protocol) sw.Add($"    if let a = v as? {n}_Adapter, let t = a.nbTarget {{ return t }}", id);
            sw.Add("    return v", id);
            sw.Add("}", id);
            sw.Add($"func nbOutArray_{n}(_ a: [any {lib}]) -> [Any] {{ a.map {{ nbOutAny_{n}($0) }} }}", id);
            sw.Add($"func nbOutDict_{n}(_ d: [String: any {lib}]) -> [AnyHashable: Any] {{ d.mapValues {{ nbOutAny_{n}($0) }} as [AnyHashable: Any] }}", id);
        }
    }

    Mapped MapSet(TypeNode t, MapCtx c)
    {
        if (t.Children.Count != 1) throw new MapException("set without element type");
        var m = Map(t.Children[0], c.With(false));
        // Set<Int> & co.: an NSSet from C# can hold anything, so the wrapper takes the NSSet and converts every
        // element (exactly for numbers), throwing an NSError before the library is called; C# sees NSSet<T>
        bool scalar = m.NumberAccessor != null && m.ScalarSwift is not "CGFloat";
        if (!scalar && (!(m.IdentityIn && m.IdentityOut && m.Obj) || m.Swift is "Any" or "AnyObject" || m.NumberAccessor != null)) throw new MapException("set of " + StripModule(t.Children[0].PrintedName));
        usesCollections = true;
        return new Mapped
        {
            // NSSet, not Set<AnyHashable>: AnyHashable turns an NSNumber into Int64, which no longer bridges to Int
            Swift = "NSSet", Obj = true, InThrows = true, Cs = $"global::Foundation.NSSet<{ElemCs(m)}>",
            In = x => $"(try nbcSet({x}, \"element\") {{ nbe, nbat in {ElemConv(m, "nbe", "nbat")} }})",
            Out = e => $"({e} as NSSet)",
        };
    }

    Mapped MapFunc(TypeNode t, MapCtx c)
    {
        var pn = t.PrintedName;
        var arrow = ApiReader.TopLevelIndex(pn, " -> ");
        var head = arrow >= 0 ? pn[..arrow] : pn;
        bool isAsync = Regex.IsMatch(head, @"\)\s*async\b");
        bool isThrowing = Regex.IsMatch(head, @"\)\s*(async\s+)?(throws|rethrows)\b");
        if (isThrowing && !isAsync) throw new MapException("throwing closure");
        if (t.Children.Count == 0) throw new MapException("closure without signature");
        if (isAsync) return MapAsyncClosure(t, c, isThrowing);
        var retNode = t.Children[0];
        var pList = new List<TypeNode>();
        if (t.Children.Count > 1)
        {
            var p = t.Children[1];
            if (p.Name == "Void" || p.PrintedName == "()") { }
            else if (p.Name == "Tuple") pList.AddRange(p.Children);
            else if (p.Name == "Paren" && p.Children.Count > 0) pList.Add(p.Children[0]);
            else pList.Add(p);
        }
        foreach (var p in pList)
            if (p.Kind == "TypeFunc" || p.Kind == "TypeNameAlias" && p.Children.FirstOrDefault()?.Kind == "TypeFunc")
                throw new MapException("closure taking a closure");
        if (retNode.Kind == "TypeFunc") throw new MapException("closure returning a closure");
        var esc = c.Escaping ? "@escaping " : "";
        var inner = c.With(false);

        // (Result<T, E>) -> Void   =>   (T?, NSError?) -> Void
        var resultNode = pList.Count == 1 ? Unalias(pList[0]) : null;
        if (resultNode != null && resultNode.Name == "Result" && resultNode.PrintedName.StartsWith("Swift.Result<", StringComparison.Ordinal))
        {
            var ret0 = Map(retNode, inner);
            if (!ret0.IsVoid) throw new MapException("Result closure returning a value");
            var tNode = resultNode.Children[0];
            Mapped? tm = null;
            if (!(tNode.Name == "Void" || tNode.PrintedName == "()" || Unalias(tNode).PrintedName == "()"))
            {
                tm = MapOptional(tNode, inner);
                if (tm.Out == null) throw new MapException("Result value not convertible");
            }
            var r = new Mapped
            {
                Swift = $"{esc}({(tm != null ? tm.Swift + ", " : "")}NSError?) -> Void",
                Cs = tm != null ? $"global::System.Action<{tm.Cs}, global::Foundation.NSError>" : "global::System.Action<global::Foundation.NSError>",
                Obj = true, IsClosure = true,
            };
            if (tm != null) r.Deps.UnionWith(tm.Deps);
            r.In = x =>
            {
                var v = V(); var w = V(); var e = V();
                return tm != null
                    ? $"{{ {v} in switch {v} {{ case .success(let {w}): {x}({tm.Out!("Optional(" + w + ")")}, nil); case .failure(let {e}): {x}(nil, {e} as NSError) }} }}"
                    : $"{{ {v} in switch {v} {{ case .success: {x}(nil); case .failure(let {e}): {x}({e} as NSError) }} }}";
            };
            return r;
        }

        var ps = pList.Select(p => Map(p, inner)).ToList();
        var ret = ClosureResult(retNode) ?? Map(retNode, inner);
        if (ret.InThrows) throw new MapException("closure returning a checked collection (no rule)");
        // a block's C# type cannot carry [BindAs]: an optional number returned by .NET would be a plain NSNumber
        // (a floating-point optional is exact from any NSNumber: 2.5 stays 2.5)
        if (ret.NeedsTypedNumber) throw new MapException("closure returning an optional integer or Bool (no exact C# type in a block)");
        // bgen's block trampolines return the C# value through an [UnmanagedCallersOnly] method: a string[] cannot be
        // returned there (CS8894 in Trampolines.g.cs, OneSignal); the binding would not compile at all. Arrays of
        // objects are marshalled as NSArray handles and work (Lottie GradientValueProvider, Kingfisher)
        if (ret.Cs == "string[]") throw new MapException("closure returning an array of strings (no rule in bgen trampolines)");
        // bgen's block trampolines cannot convert protocol interfaces (CS1503 in Trampolines.g.cs, seen with Nuke)
        if (ps.Any(p => p.Protocol != null) || ret.Protocol != null) throw new MapException("closure with a protocol-typed parameter or result (no rule in bgen trampolines)");
        foreach (var p in ps)
            if (p.IsVoid) throw new MapException("Void closure parameter");
        var res = new Mapped
        {
            Swift = $"{esc}({string.Join(", ", ps.Select(p => p.Swift))}) -> {(ret.IsVoid ? "Void" : ret.Swift)}",
            Obj = true, IsClosure = true,
            IdentityIn = ps.All(p => p.IdentityIn && p.IdentityOut) && ret.IdentityIn && ret.IdentityOut,
        };
        res.IdentityOut = res.IdentityIn;
        foreach (var p in ps) res.Deps.UnionWith(p.Deps);
        res.Deps.UnionWith(ret.Deps);
        var csArgs = ps.Select(p => p.Cs).ToList();
        if (ret.IsVoid) res.Cs = csArgs.Count == 0 ? "global::System.Action" : $"global::System.Action<{string.Join(", ", csArgs)}>";
        else { csArgs.Add(ret.Cs); res.Cs = $"global::System.Func<{string.Join(", ", csArgs)}>"; }

        // wrapper closure x -> library closure (library calls it: params flow out, result flows in)
        if (res.IdentityIn) res.In = x => x;
        else if (ps.All(p => p.Out != null) && (ret.IsVoid || ret.In != null))
            res.In = x =>
            {
                var names = ps.Select(_ => V()).ToList();
                var call = $"{x}({string.Join(", ", ps.Select((p, i) => p.Out!(names[i])))})";
                var body = ret.IsVoid ? call : ret.In!(call);
                return names.Count == 0 ? $"{{ {body} }}" : $"{{ {string.Join(", ", names)} in {body} }}";
            };
        // library closure e -> wrapper closure (we call it: params flow in, result flows out)
        if (res.IdentityOut) res.Out = e => e;
        else if (ps.All(p => p.In != null && !p.InThrows && !p.NeedsTypedNumber) && (ret.IsVoid || ret.Out != null))
            res.Out = e =>
            {
                var names = ps.Select(_ => V()).ToList();
                var call = $"{e}({string.Join(", ", ps.Select((p, i) => p.In!(names[i])))})";
                var body = ret.IsVoid ? call : ret.Out!(call);
                return names.Count == 0 ? $"{{ {body} }}" : $"{{ {string.Join(", ", names)} in {body} }}";
            };
        return res;
    }

    /// <summary>
    /// An async throwing closure the library calls (In only). bgen cannot bind a block that takes a block (it emits
    /// `System.Action`2[...]` into Trampolines.g.cs), so .NET gets a completion object as the block's last argument:
    /// NB&lt;Id&gt;_Completion.complete(value, error). The wrapper awaits it with a checked continuation, checks the
    /// value's type (a wrong type or a missing value resumes with an error), ignores a second completion, and
    /// resumes with an error if the object is released without being completed.
    /// </summary>
    Mapped MapAsyncClosure(TypeNode t, MapCtx c, bool throws)
    {
        if (!throws) throw new MapException("async closure without throws (no rule: a failure could not be reported)");
        var retNode = t.Children[0];
        var pList = new List<TypeNode>();
        if (t.Children.Count > 1)
        {
            var p = t.Children[1];
            if (p.Name == "Void" || p.PrintedName == "()") { }
            else if (p.Name == "Tuple") pList.AddRange(p.Children);
            else if (p.Name == "Paren" && p.Children.Count > 0) pList.Add(p.Children[0]);
            else pList.Add(p);
        }
        if (pList.Any(p => Unalias(p).Kind == "TypeFunc")) throw new MapException("async closure taking a closure");
        var inner = c.With(false);
        var ps = pList.Select(p => Map(p, inner)).ToList();
        var ret = Map(retNode, inner);
        if (ps.Any(p => p.Out == null || p.IsVoid)) throw new MapException("async closure parameter cannot be converted");
        if (ps.Any(p => p.Protocol != null)) throw new MapException("closure with a protocol-typed parameter or result (no rule in bgen trampolines)");
        Mapped? rv = null;
        if (!ret.IsVoid)
        {
            if (ret.In == null || ret.InThrows || ret.IsClosure) throw new MapException("async closure result cannot be converted");
            rv = ret.CsNullable ? ret : MapOptional(retNode, inner);
        }
        completionUsed = true;
        var comp = opt.WrapperModule + "_Completion";
        var esc = c.Escaping ? "@escaping " : "";
        var r = new Mapped
        {
            Swift = $"{esc}({string.Join(", ", ps.Select(p => p.Swift).Append(comp))}) -> Void",
            Cs = $"global::System.Action<{string.Join(", ", ps.Select(p => p.Cs).Append(CompletionCsName()))}>",
            Obj = true, IsClosure = true,
        };
        foreach (var p in ps) r.Deps.UnionWith(p.Deps);
        r.Deps.UnionWith(ret.Deps);
        r.In = x =>
        {
            var names = ps.Select(_ => V()).ToList();
            var args = string.Join("", ps.Select((p, i) => p.Out!(names[i]) + ", "));
            string body;
            if (rv == null)
                body = $"try await withCheckedThrowingContinuation {{ (nbc: CheckedContinuation<Void, any Error>) in {x}({args}{comp} {{ _, nbe in if let nbe {{ nbc.resume(throwing: nbe) }} else {{ nbc.resume() }} }}) }}";
            else
            {
                var target = rv.Swift.EndsWith("?", StringComparison.Ordinal) ? rv.Swift[..^1] : rv.Swift;
                if (target.StartsWith("(", StringComparison.Ordinal) && target.EndsWith(")", StringComparison.Ordinal)) target = target[1..^1];
                var nilCase = ret.CsNullable ? $"guard let nbv else {{ nbc.resume(returning: nil); return }}; " : "";
                var conv = ret.CsNullable ? ret.In!("Optional(nbt)") : ret.In!("nbt");
                body = $"try await withCheckedThrowingContinuation {{ nbc in {x}({args}{comp} {{ nbv, nbe in if let nbe {{ nbc.resume(throwing: nbe); return }}; {nilCase}" +
                       $"guard let nbt = nbv as? {target} else {{ nbc.resume(throwing: {comp}.mismatch(nbv, \"{target}\")); return }}; nbc.resume(returning: {conv}) }}) }}";
            }
            return names.Count == 0 ? $"{{ {body} }}" : $"{{ {string.Join(", ", names)} in {body} }}";
        };
        return r;
    }

    bool completionUsed;
    string CompletionCsName() => typeOrder.Any(x => x.CsName == "AsyncCompletion") ? opt.Id + "AsyncCompletion" : "AsyncCompletion";

    /// <summary>NB&lt;Id&gt;_Completion (Swift) and its C# binding, emitted only when an async closure uses it.</summary>
    void EmitCompletion()
    {
        if (!completionUsed) return;
        var n = opt.WrapperModule + "_Completion";
        var id = "helpers";
        sw.Add("", id);
        sw.Add($"@objc({n}) public final class {n}: NSObject {{", id);
        sw.Add("    private let nbLock = NSLock()", id);
        sw.Add("    private var nbBody: ((Any?, NSError?) -> Void)?", id);
        sw.Add("    init(_ body: @escaping (Any?, NSError?) -> Void) { nbBody = body; super.init() }", id);
        sw.Add("    private func nbTake() -> ((Any?, NSError?) -> Void)? { nbLock.lock(); defer { nbLock.unlock() }; let b = nbBody; nbBody = nil; return b }", id);
        sw.Add("    @objc(completeWithValue:error:) public func complete(withValue value: Any?, error: NSError?) { nbTake()?(value, error) }", id);
        sw.Add("    deinit { nbTake()?(nil, NSError(domain: \"NativeBinding\", code: 3, userInfo: [NSLocalizedDescriptionKey: \"the completion was released without being completed\"])) }", id);
        sw.Add("    static func mismatch(_ v: Any?, _ expected: String) -> NSError {", id);
        sw.Add("        NSError(domain: \"NativeBinding\", code: 2, userInfo: [NSLocalizedDescriptionKey: \"completed with \\(v.map { \"\\(type(of: $0))\" } ?? \"no value\"), expected \\(expected)\"])", id);
        sw.Add("    }", id);
        sw.Add("}", id);
        cs.Add("", id);
        cs.Add("\t// completion handed to a .NET block that implements a Swift async closure: call Complete exactly once", id);
        cs.Add($"\t[BaseType (typeof (global::Foundation.NSObject), Name = \"{n}\")]", id);
        cs.Add("\t[DisableDefaultCtor]", id);
        cs.Add($"\tinterface {CompletionCsName()}", id);
        cs.Add("\t{", id);
        cs.Add("\t\t[Export (\"completeWithValue:error:\")]", id);
        cs.Add("\t\tvoid Complete ([NullAllowed] global::Foundation.NSObject value, [NullAllowed] global::Foundation.NSError error);", id);
        cs.Add("\t}", id);
    }

    /// <summary>
    /// A closure returning Result&lt;Void, any Error&gt; (a validator): the .NET block returns an NSError, null for success.
    /// Other Result shapes have no rule (a specific error type cannot be created from an NSError).
    /// </summary>
    static Mapped? ClosureResult(TypeNode retNode)
    {
        var r = Unalias(retNode);
        if (r.Name != "Result" || !r.PrintedName.StartsWith("Swift.Result<", StringComparison.Ordinal)) return null;
        if (r.Children.Count != 2) throw new MapException("Result without type arguments");
        var v = Unalias(r.Children[0]);
        var e = r.Children[1].PrintedName;
        if (!(v.Name == "Void" || v.PrintedName == "()") || e is not ("any Swift.Error" or "Swift.Error"))
            throw new MapException("closure returning " + StripModule(r.PrintedName) + " (no rule)");
        const string res = "Swift.Result<Swift.Void, any Swift.Error>";
        return new Mapped
        {
            Swift = "NSError?", Cs = "global::Foundation.NSError", CsNullable = true, Obj = true,
            In = x => $"(({x}).map {{ {res}.failure($0) }} ?? {res}.success(()))",
            Out = x => $"({{ () -> NSError? in switch {x} {{ case .success: return nil; case .failure(let nbe): return nbe as NSError }} }}())",
        };
    }

    static TypeNode Unalias(TypeNode t) => t.Kind == "TypeNameAlias" && t.Children.Count > 0 ? Unalias(t.Children[0]) : t;
}
