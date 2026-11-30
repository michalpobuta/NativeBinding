using System.Collections.Immutable;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;

namespace NativeBinding.Tool.Platform;

/// <summary>
/// Maps Objective-C names to .NET type names by reading the [Register] / [Protocol] attributes
/// of Microsoft.iOS.dll (e.g. NSURL -> Foundation.NSUrl). Value types (C structs, NS_ENUMs) are
/// matched by simple name.
/// </summary>
public sealed class PlatformTypes
{
    readonly Dictionary<string, string> classes = new(StringComparer.Ordinal);
    readonly Dictionary<string, string> protocols = new(StringComparer.Ordinal);
    readonly Dictionary<string, List<string>> valueTypes = new(StringComparer.Ordinal);
    readonly HashSet<string> enums = new(StringComparer.Ordinal);

    public string AssemblyPath { get; }

    public PlatformTypes(string assemblyPath)
    {
        AssemblyPath = assemblyPath;
        using var fs = File.OpenRead(assemblyPath);
        using var pe = new PEReader(fs);
        var md = pe.GetMetadataReader();
        var provider = new AttrTypeProvider();
        foreach (var h in md.TypeDefinitions)
        {
            var td = md.GetTypeDefinition(h);
            if ((td.Attributes & System.Reflection.TypeAttributes.VisibilityMask) != System.Reflection.TypeAttributes.Public) continue;
            var ns = md.GetString(td.Namespace);
            var name = md.GetString(td.Name);
            if (name.Contains('`')) continue;
            var full = string.IsNullOrEmpty(ns) ? name : ns + "." + name;
            bool isValue = false, isEnum = false;
            if (!td.BaseType.IsNil)
            {
                var bt = BaseName(md, td.BaseType);
                isEnum = bt == "System.Enum";
                isValue = bt == "System.ValueType" || isEnum;
            }
            foreach (var ah in td.GetCustomAttributes())
            {
                var ca = md.GetCustomAttribute(ah);
                var an = AttrName(md, ca);
                if (an is not ("RegisterAttribute" or "ProtocolAttribute")) continue;
                CustomAttributeValue<string> val;
                try { val = ca.DecodeValue(provider); } catch { continue; }
                if (an == "RegisterAttribute" && val.FixedArguments.Length >= 1 && val.FixedArguments[0].Value is string reg)
                {
                    bool isWrapper = val.FixedArguments.Length < 2 || val.FixedArguments[1].Value is true;
                    if (isWrapper && !classes.ContainsKey(reg)) classes[reg] = full;
                }
                if (an == "ProtocolAttribute")
                {
                    var pname = val.NamedArguments.FirstOrDefault(n => n.Name == "Name").Value as string;
                    if (pname != null && name.StartsWith('I') && td.Attributes.HasFlag(System.Reflection.TypeAttributes.Interface))
                        protocols[pname] = full;
                }
            }
            if (isValue && string.IsNullOrEmpty(GetDeclaringTypeName(md, td)))
            {
                if (!valueTypes.TryGetValue(name, out var list)) valueTypes[name] = list = new();
                list.Add(full);
                if (isEnum) enums.Add(full);
            }
        }
        // Protocols declared without an explicit name use the interface name minus the leading I.
    }

    static string? GetDeclaringTypeName(MetadataReader md, TypeDefinition td) =>
        td.GetDeclaringType().IsNil ? null : md.GetString(md.GetTypeDefinition(td.GetDeclaringType()).Name);

    static string BaseName(MetadataReader md, EntityHandle h)
    {
        if (h.Kind == HandleKind.TypeReference)
        {
            var tr = md.GetTypeReference((TypeReferenceHandle)h);
            return md.GetString(tr.Namespace) + "." + md.GetString(tr.Name);
        }
        if (h.Kind == HandleKind.TypeDefinition)
        {
            var td = md.GetTypeDefinition((TypeDefinitionHandle)h);
            return md.GetString(td.Namespace) + "." + md.GetString(td.Name);
        }
        return "";
    }

    static string AttrName(MetadataReader md, CustomAttribute ca)
    {
        if (ca.Constructor.Kind == HandleKind.MemberReference)
        {
            var mr = md.GetMemberReference((MemberReferenceHandle)ca.Constructor);
            if (mr.Parent.Kind == HandleKind.TypeReference) return md.GetString(md.GetTypeReference((TypeReferenceHandle)mr.Parent).Name);
            if (mr.Parent.Kind == HandleKind.TypeDefinition) return md.GetString(md.GetTypeDefinition((TypeDefinitionHandle)mr.Parent).Name);
        }
        else if (ca.Constructor.Kind == HandleKind.MethodDefinition)
        {
            var mdh = md.GetMethodDefinition((MethodDefinitionHandle)ca.Constructor);
            return md.GetString(md.GetTypeDefinition(mdh.GetDeclaringType()).Name);
        }
        return "";
    }

    /// <summary>.NET type for an Objective-C class name (NSURL -> Foundation.NSUrl).</summary>
    public string? Class(string objcName) => classes.TryGetValue(objcName, out var v) ? v : null;

    /// <summary>.NET interface for an Objective-C protocol (UITableViewDelegate -> UIKit.IUITableViewDelegate).</summary>
    public string? Protocol(string objcName) => protocols.TryGetValue(objcName, out var v) ? v : null;

    /// <summary>.NET value type (C struct / NS_ENUM) with this simple name, if unique.</summary>
    public string? ValueType(string name, bool wantEnum)
    {
        if (!valueTypes.TryGetValue(name, out var list)) return null;
        var hits = list.Where(l => enums.Contains(l) == wantEnum).ToList();
        return hits.Count == 1 ? hits[0] : null;
    }

    /// <summary>Microsoft.iOS.dll for a standalone command: the reference pack of <paramref name="targetFramework"/> (default:
    /// the iOS target framework of the running .NET) in the running SDK; NB_MICROSOFT_IOS_DLL overrides it (DotnetSdk).</summary>
    public static string DefaultAssemblyPath(string? targetFramework = null) =>
        DotnetSdk.IosReferenceAssembly(targetFramework ?? DotnetSdk.DefaultTargetFramework("ios"));

    sealed class AttrTypeProvider : ICustomAttributeTypeProvider<string>
    {
        public string GetPrimitiveType(PrimitiveTypeCode typeCode) => typeCode.ToString();
        public string GetSystemType() => "System.Type";
        public string GetSZArrayType(string elementType) => elementType + "[]";
        public string GetTypeFromDefinition(MetadataReader reader, TypeDefinitionHandle handle, byte rawTypeKind) =>
            reader.GetString(reader.GetTypeDefinition(handle).Name);
        public string GetTypeFromReference(MetadataReader reader, TypeReferenceHandle handle, byte rawTypeKind) =>
            reader.GetString(reader.GetTypeReference(handle).Name);
        public string GetTypeFromSerializedName(string name) => name;
        public PrimitiveTypeCode GetUnderlyingEnumType(string type) => PrimitiveTypeCode.Int32;
        public bool IsSystemType(string type) => type == "System.Type" || type == "Type";
    }
}
