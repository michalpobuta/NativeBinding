using NativeBinding.Tool.Api;

namespace NativeBinding.Tool.Generation;

public enum TKind { ClassBox, StructBox, SimpleEnum, PayloadEnum, Protocol, ProtoBox, ObjcClass, ObjcProtocol, GenericAncestorClass, ErrorType, Skipped, MetaBox, SwiftUIView }

public sealed class TypeInfo
{
    public required Decl Decl;
    public TKind Kind;
    public string? SkipReason;
    public string SwiftName = "";   // wrapper Swift/ObjC class name, NB<Module>_<Path>
    public string CsName = "";      // C# type name
    public string LibName = "";     // library type as spelled in the wrapper
    public bool IsActor;
    public string? CsBase;          // ObjcClass: C# base type; GenericAncestorClass: C# type of the nearest bindable ancestor
    public string? SwiftBase;       // GenericAncestorClass: Swift spelling of that ancestor
    public string? RuntimeName;     // ObjcClass: Objective-C runtime class name
    public bool HasDefaultInit;
    public string? AdapterNote;     // ProtoBox: why a .NET implementation (adapter) is not possible
    public string? ObjcName;        // ObjcProtocol: Objective-C protocol name (from the USR)
    public List<long>? EnumValues;
    public Dictionary<string, TypeNode>? InstanceArgs;   // instantiation of a generic type: parameter -> type argument
    public string? InstanceKey;     // instantiation: printed type, e.g. Alamofire.DataResponse<Foundation.Data, Alamofire.AFError>
    public string? InstanceUsr;     // instantiation: synthetic id (generic USR + printed type)  // @objc enum: case values from the library's Objective-C header (null = unknown)
    public bool CascadeDrop;        // skipped only because a type it uses was dropped by the compile fallback
    public List<string> ProtocolSkipNotes = new();
    public TypeInfo? MetaOf;
    public (string Swift, string Cs, string Acc)? RawOptions;   // NS_OPTIONS of a clang module: bound as its raw integer        // MetaBox: the library protocol whose existential metatype (`any P.Type`) it holds
    public string Usr => InstanceUsr ?? Decl.Usr;
    /// <summary>SimpleEnum / PayloadEnum that is not exhaustive (an Objective-C NS_ENUM, a resilient Swift enum): the
    /// wrapper enum has an extra case for values this binding does not know, instead of trapping on them.</summary>
    public bool HasUnknown;
    /// <summary>C enum (NS_ENUM / NS_CLOSED_ENUM) whose constant values are known: crosses the boundary as its raw value;
    /// the C# enum has this underlying type and the Objective-C values.</summary>
    public string? CEnumUnderlying;
    public bool CEnumNative;
    /// <summary>ClassBox: the box of the nearest bindable library superclass (the C# and Objective-C base type).</summary>
    public TypeInfo? BoxBase;
    /// <summary>ClassBox: the stored property holding the library object, typed as this class ("inner" for a root box).</summary>
    public string InnerProp = "inner";
    /// <summary>ClassBox: depth below the root box (0 = root).</summary>
    public int BoxDepth;
}

/// <summary>How one Swift type is represented in the wrapper and in C#.</summary>
public sealed class Mapped
{
    public string Swift = "";                   // wrapper-side spelling
    public Func<string, string>? In;            // wrapper value -> library value (null = not possible)
    public Func<string, string>? Out;           // library value -> wrapper value (null = not possible)
    public string Cs = "";                      // C# type in ApiDefinition
    public bool CsNullable;
    public bool Obj;                            // an Objective-C object pointer (may be made optional directly)
    public bool IsVoid;
    public bool IsClosure;
    public bool IdentityIn, IdentityOut;
    public string? NumberAccessor;              // scalar: NSNumber accessor (intValue, ...)
    public string? ScalarSwift;                 // scalar: Swift type name (Int, ...)
    public TypeInfo? StructBox;                 // non-optional struct box (write-through candidate)
    public TypeInfo? Protocol;                  // protocol existential (adapter retention)
    public bool OptionalProtocol;
    public HashSet<string> Deps = new(StringComparer.Ordinal);
    public bool IsSimpleEnum;
    public bool IsObjcProtocol;                 // an Objective-C protocol of the library, passed through unchanged
    public TypeInfo? Existential;               // a library protocol existential (adapter protocol or protocol box)
    public bool InThrows;                       // In(x) contains `try`: a checked conversion that can fail visibly
    public bool SendableValue;                  // `any Sendable`: converted in by nbToSendable (known Foundation value types only)
    public string? BindAs;                      // an optional scalar as NSNumber: the C# nullable type bgen's [BindAs] gives it (nint?)
    public bool FloatNumber;                    // ... of a floating-point type: any NSNumber converts to it without loss
    /// <summary>An optional integer or Bool as NSNumber: only exact where [BindAs] types it (not in protocols or blocks).</summary>
    public bool NeedsTypedNumber => BindAs != null && !FloatNumber;
    /// <summary>The same mapping without [BindAs] (bgen rejects it in protocols: BI1050).</summary>
    public Mapped WithoutBindAs() { var c = (Mapped)MemberwiseClone(); c.BindAs = null; return c; }
}

public sealed class MapFail
{
    public required string Reason;
    public bool Cascade;            // caused by a type that was dropped by the compile fallback
}

public sealed class ReportEntry
{
    public string Module = "";
    public string Path = "";
    public string Kind = "";        // declKind
    public string Usr = "";
    public string Status = "";      // emitted | skipped | dropped | excluded
    public string? Reason;
    public string? Error;
    public bool IsMember;           // callable member (function/init/property/subscript)
    public bool IsType;
    public bool IsEnumCase;
    public int Variants;            // emitted variants (default-argument overloads)
    public bool? FullSignature;     // emitted callable member: true when the variant with every parameter is bound
    public List<string> Selectors = new();
}

public sealed class SwiftMember
{
    public required string Id;      // usr#variant
    public required string Usr;
    public List<string> Swift = new();
    public List<string> Cs = new();
    public HashSet<string> Deps = new(StringComparer.Ordinal);
    public string Selector = "";
}

public sealed class GenOptions
{
    public required string Id;                  // package id, e.g. ToyLib
    public required List<string> Modules;       // library modules to wrap
    public string WrapperModule => "NB" + Id;
    public string Namespace => Id + "Binding";
    public string MinIOS = "17.0";
    public HashSet<string> DroppedSwift = new(StringComparer.Ordinal);      // ids dropped by the Swift compile fallback
    public Dictionary<string, string> DropErrors = new(StringComparer.Ordinal);
    public HashSet<string> DroppedCs = new(StringComparer.Ordinal);         // ids dropped by the C# compile fallback
    /// <summary>Objective-C classes the linked binaries define (null: not checked, e.g. `emit`); a clang class missing
    /// from it is skipped.</summary>
    public HashSet<string>? DefinedObjcClasses;
    /// <summary>Modules bound by another binding assembly (members of one group): their Objective-C classes and protocols
    /// are referenced as that assembly's C# types instead of being skipped or declared twice. See ExternalBindings.</summary>
    public ExternalBindings External = new();
    /// <summary>Modules whose extensions of a class, struct or enum bound in this run are bound as members of that type
    /// (docs/design-notes.md, "User additions", extension members). The pipeline puts the SwiftAdditions module here and
    /// nothing else; empty (the default): no extension of another module's type is bound, the rule of before. Members
    /// from these modules are generated after the type's own members, with their own wrapper names and selectors
    /// (nbx_), and their C# names are resolved after the type's own names, which they never change.</summary>
    public HashSet<string> ExtensionModules = new(StringComparer.Ordinal);
}

/// <summary>
/// "Module M is bound by namespace N in assembly A": the input that lets one binding use the Objective-C types another
/// binding declares. JSON (the same format nbtool emit writes as types.json for what it bound, so the output of one
/// generation is the input of the next):
/// <code>
/// { "modules": { "FirebaseCore": { "namespace": "FirebaseCoreBinding", "assembly": "FirebaseCore.Binding",
///                                  "classes": { "FIRApp": "FIRApp" }, "protocols": { "FIRLibrary": "IFIRLibrary" } } } }
/// </code>
/// classes / protocols map the Objective-C runtime name to the C# type name inside the namespace (a protocol's C# name is
/// its interface). Only Objective-C classes and protocols are covered: they are found by their runtime name, so no
/// wrapper code of the other binding is needed. Swift-only types of another module (boxes) are still skipped.
/// </summary>
public sealed class ExternalBindings
{
    public sealed class Module
    {
        public string Namespace = "";
        public string Assembly = "";
        public SortedDictionary<string, string> Classes = new(StringComparer.Ordinal);
        public SortedDictionary<string, string> Protocols = new(StringComparer.Ordinal);
    }

    public SortedDictionary<string, Module> Modules = new(StringComparer.Ordinal);

    public string? Class(string objcName, string? module = null) => Find(objcName, module, m => m.Classes);
    public string? Protocol(string objcName, string? module = null) => Find(objcName, module, m => m.Protocols);

    string? Find(string name, string? module, Func<Module, SortedDictionary<string, string>> pick)
    {
        foreach (var (mn, m) in Modules)
            if ((module == null || module == mn) && pick(m).TryGetValue(name, out var cs)) return "global::" + m.Namespace + "." + cs;
        return null;
    }

    public static ExternalBindings Parse(string json)
    {
        var r = new ExternalBindings();
        using var doc = System.Text.Json.JsonDocument.Parse(json);
        foreach (var mp in doc.RootElement.GetProperty("modules").EnumerateObject())
        {
            var m = new Module
            {
                Namespace = mp.Value.GetProperty("namespace").GetString() ?? "",
                Assembly = mp.Value.TryGetProperty("assembly", out var a) ? a.GetString() ?? "" : "",
            };
            if (mp.Value.TryGetProperty("classes", out var cl)) foreach (var c in cl.EnumerateObject()) m.Classes[c.Name] = c.Value.GetString() ?? "";
            if (mp.Value.TryGetProperty("protocols", out var pl)) foreach (var c in pl.EnumerateObject()) m.Protocols[c.Name] = c.Value.GetString() ?? "";
            r.Modules[mp.Name] = m;
        }
        return r;
    }

    public void Merge(ExternalBindings other) { foreach (var (k, v) in other.Modules) Modules[k] = v; }

    public string ToJson()
    {
        var root = new System.Text.Json.Nodes.JsonObject();
        var mods = new System.Text.Json.Nodes.JsonObject();
        foreach (var (k, m) in Modules)
        {
            var o = new System.Text.Json.Nodes.JsonObject { ["namespace"] = m.Namespace, ["assembly"] = m.Assembly };
            var c = new System.Text.Json.Nodes.JsonObject(); foreach (var (a, b) in m.Classes) c[a] = b;
            var p = new System.Text.Json.Nodes.JsonObject(); foreach (var (a, b) in m.Protocols) p[a] = b;
            o["classes"] = c; o["protocols"] = p;
            mods[k] = o;
        }
        root["modules"] = mods;
        return root.ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true }) + "\n";
    }
}

public sealed class GenResult
{
    public string WrapperSwift = "";
    public string ApiDefinition = "";
    public string StructsAndEnums = "";
    public List<ReportEntry> Entries = new();
    /// <summary>Line ranges (1-based, inclusive) of Wrapper.swift per member/type id.</summary>
    public List<(int start, int end, string id)> SwiftLines = new();
    public List<(int start, int end, string id)> CsLines = new();
    public List<(int start, int end, string id)> EnumLines = new();
    public Dictionary<string, string> SelectorToId = new(StringComparer.Ordinal);
    /// <summary>What this binding declares for other bindings to reference (written by nbtool emit as types.json).</summary>
    public ExternalBindings Exports = new();
}
