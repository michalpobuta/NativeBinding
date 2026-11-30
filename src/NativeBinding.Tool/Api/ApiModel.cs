namespace NativeBinding.Tool.Api;

/// <summary>A type reference as printed by swift-api-digester (TypeNominal / TypeFunc / TypeNameAlias).</summary>
public sealed class TypeNode
{
    public string Kind = "";          // TypeNominal, TypeFunc, TypeNameAlias
    public string Name = "";          // e.g. Int, Optional, Array, Function, Tuple, GenericTypeParam
    public string PrintedName = "";   // fully qualified, e.g. "ToyLib.ImageRequest", "UIKit.UIImage?"
    public string? Usr;
    public bool HasDefaultArg;
    public string? ParamValueOwnership; // InOut, Shared, Owned ...
    public List<TypeNode> Children = new();

    public override string ToString() => PrintedName;
}

/// <summary>One declaration from the digester dump, joined with its symbol-graph entry.</summary>
public sealed class Decl
{
    public string Kind = "";          // TypeDecl, Function, Constructor, Var, Subscript, TypeAlias, ...
    public string DeclKind = "";      // Class, Struct, Enum, Protocol, Func, Constructor, Var, EnumElement, ...
    public string Name = "";
    public string PrintedName = "";
    public string Usr = "";
    public string Module = "";
    public bool IsStatic, Throwing, Implicit, IsInternal, IsOpen, IsLet, ProtocolReq, Overriding, IsExternal;
    public bool HasSetter, HasGetter, IsEnumExhaustive;
    public int Ownership;             // 1 = weak, 2 = unowned
    public string? GenericSig, ObjcName, SuperclassUsr, EnumRawTypeName, IntroIOS, InitKind;
    public List<string> SuperclassNames = new();
    public List<string> Attributes = new();
    public List<string> SpiGroups = new();
    public List<string> Conformances = new();
    public TypeNode? AccessorType;         // type returned by the getter (needed for weak/unowned storage)
    public List<TypeNode> Types = new();   // Function: [ret, p1..]; Constructor: [self, p1..]; Var: [type]; Subscript: [ret, idx..]
    public List<Decl> Members = new();
    public Decl? Parent;
    public SymbolInfo? Sym;

    /// <summary>Argument labels parsed from the printed name, e.g. image(for:) -> ["for"].</summary>
    public List<string> Labels
    {
        get
        {
            var open = PrintedName.IndexOf('(');
            if (open < 0) return new();
            var inner = PrintedName[(open + 1)..].TrimEnd(')');
            return inner.Split(':', StringSplitOptions.RemoveEmptyEntries).ToList();
        }
    }

    public string QualifiedPath => Parent is { Kind: "TypeDecl" } p ? p.QualifiedPath + "." + Name : Name;
    public bool IsType => Kind == "TypeDecl";
    public bool IsCallableMember => Kind is "Function" or "Constructor" or "Subscript" || (Kind == "Var" && DeclKind != "EnumElement");
    public override string ToString() => $"{Kind} {QualifiedPath} {PrintedName}";

    /// <summary>A copy that is an instance member (a static requirement called on a metatype box).</summary>
    public Decl CloneAsInstance(Decl parent)
    {
        var c = (Decl)MemberwiseClone();
        c.IsStatic = false;
        c.ProtocolReq = false;
        c.Parent = parent;
        return c;
    }

    /// <summary>A copy that is a member of <paramref name="parent"/> (a member of an extension of another module's type,
    /// bound and reported as a member of that type; its own module is kept).</summary>
    public Decl CloneWithParent(Decl parent)
    {
        var c = (Decl)MemberwiseClone();
        c.Parent = parent;
        return c;
    }
}

public sealed class SymbolInfo
{
    public string Kind = "";            // swift.method, swift.class, ...
    public string DeclText = "";
    public bool IsAsync, IsMainActor, IsActor, IsNonisolated, IsWeak;
    public List<SymParam> Params = new();
    public string? ReturnText;
    public string? PropertyTypeText;
    public List<string> PathComponents = new();
    /// <summary>The declaration's own doc comment (written in the module itself), lines joined with \n; null when none.</summary>
    public string? Doc;
}

public sealed class SymParam
{
    public string Label = "_";          // external label ("_" when none)
    public string Internal = "";        // internal name
    public string TypeText = "";        // library spelling of the parameter type, including @escaping
    public bool Escaping, InOut, Variadic, Async;
}

public sealed class ApiModule
{
    public string Name = "";
    public List<Decl> Decls = new();
    /// <summary>Values of the cases of @objc enums (constant name, e.g. FooPositionTop -> 0), read from the
    /// library's compiler-generated &lt;Module&gt;-Swift.h; empty when that header was not available.</summary>
    public Dictionary<string, long> ObjcEnumValues = new(StringComparer.Ordinal);
    /// <summary>Values of the constants of the module's C enums (NS_ENUM / NS_CLOSED_ENUM), by constant name, evaluated
    /// by clang from the module's headers (&lt;Module&gt;.cenums.json, written by the pipeline); empty when not available.</summary>
    public Dictionary<string, long> CEnumValues = new(StringComparer.Ordinal);
}
