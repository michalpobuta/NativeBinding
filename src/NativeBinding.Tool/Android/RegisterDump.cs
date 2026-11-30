// nb-android-census --register-dump <out.json> <binding.dll>...
// Lists the Java members a .NET for Android binding assembly binds, read from its [Register] attributes with
// System.Reflection.Metadata (no assembly is loaded or run). Output: sorted lines "jni/Type name signature"
// ("field" for fields) so that as_is.py can compare Microsoft's published binding with its own as-is run.

using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Text;

namespace NativeBinding.Tool.Android;

public static class RegisterDump
{
    /// <summary>(jni type, member, signature or "field") of every member registered in the given binding assemblies.</summary>
    public static HashSet<(string, string, string)> Keys(IEnumerable<string> dlls)
    {
        var set = new HashSet<(string, string, string)>();
        foreach (var k in Lines(dlls)) { var p = k.Split(' '); if (p.Length == 3) set.Add((p[0], p[1], p[2])); }
        return set;
    }

    /// <summary>
    /// Public types registered in the given assemblies by JNI name: (C# full name, "class" or "interface"). Used for
    /// typed <c>Task&lt;T&gt;</c> results of suspend wrappers (review F3: java.util.Locale is Java.Util.Locale in
    /// Mono.Android). An interface wins over a class registered under the same name (the obsolete constant classes of
    /// interfaces); non-public types (Invokers) are left out. Read with System.Reflection.Metadata; nothing is loaded.
    /// </summary>
    public static Dictionary<string, (string fullName, string kind)> Types(IEnumerable<string> dlls)
    {
        var res = new Dictionary<string, (string, string)>(StringComparer.Ordinal);
        foreach (var dll in dlls.OrderBy(x => x, StringComparer.Ordinal)) {
            if (!File.Exists(dll)) continue;
            try {
                using var fs = File.OpenRead(dll);
                using var pe = new PEReader(fs);
                if (!pe.HasMetadata) continue;
                var md = pe.GetMetadataReader();
                foreach (var th in md.TypeDefinitions) {
                    var td = md.GetTypeDefinition(th);
                    var vis = td.Attributes & System.Reflection.TypeAttributes.VisibilityMask;
                    if (vis != System.Reflection.TypeAttributes.Public && vis != System.Reflection.TypeAttributes.NestedPublic) continue;
                    var reg = Register(md, td.GetCustomAttributes());
                    if (reg == null || reg.Length == 0 || !reg[0].Contains('/')) continue;
                    // the full name, nested types through their (public) declaring types
                    var names = new List<string>();
                    var cur = td;
                    bool ok = true;
                    while (true) {
                        names.Insert(0, md.GetString(cur.Name));
                        var decl = cur.GetDeclaringType();
                        if (decl.IsNil) { var ns = md.GetString(cur.Namespace); if (ns.Length > 0) names.Insert(0, ns); break; }
                        cur = md.GetTypeDefinition(decl);
                        var v = cur.Attributes & System.Reflection.TypeAttributes.VisibilityMask;
                        if (v != System.Reflection.TypeAttributes.Public && v != System.Reflection.TypeAttributes.NestedPublic) { ok = false; break; }
                    }
                    if (!ok || names.Any(n => n.Contains('`'))) continue;
                    var kind = (td.Attributes & System.Reflection.TypeAttributes.Interface) != 0 ? "interface" : "class";
                    var full = string.Join(".", names);
                    if (!res.TryGetValue(reg[0], out var old) || (old.Item2 != "interface" && kind == "interface")) res[reg[0]] = (full, kind);
                }
            } catch (BadImageFormatException) { }
        }
        return res;
    }

    public static int Run(string outPath, IEnumerable<string> dlls)
    {
        var keys = Lines(dlls);
        File.WriteAllText(outPath, string.Join("\n", keys) + "\n", new UTF8Encoding(false));
        Console.WriteLine($"{keys.Count} registered members");
        return 0;
    }

    static SortedSet<string> Lines(IEnumerable<string> dlls)
    {
        var keys = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var dll in dlls) {
            using var fs = File.OpenRead(dll);
            using var pe = new PEReader(fs);
            var md = pe.GetMetadataReader();
            foreach (var th in md.TypeDefinitions) {
                var td = md.GetTypeDefinition(th);
                var typeReg = Register(md, td.GetCustomAttributes());
                if (typeReg == null || typeReg.Length == 0 || !typeReg[0].Contains('/')) continue;
                string jni = typeReg[0];
                void Add(string[]? r, bool field)
                {
                    if (r == null || r.Length == 0) return;
                    if (r.Length == 1 || field) { keys.Add($"{jni} {r[0]} field"); return; }
                    string name = r[0] == ".ctor" ? "<init>" : r[0];
                    keys.Add($"{jni} {name} {r[1]}");
                }
                foreach (var mh in td.GetMethods()) Add(Register(md, md.GetMethodDefinition(mh).GetCustomAttributes()), false);
                foreach (var ph in td.GetProperties()) {
                    var pd = md.GetPropertyDefinition(ph);
                    var r = Register(md, pd.GetCustomAttributes());
                    Add(r, r != null && r.Length == 1);
                    var acc = pd.GetAccessors();
                    if (!acc.Getter.IsNil) Add(Register(md, md.GetMethodDefinition(acc.Getter).GetCustomAttributes()), false);
                    if (!acc.Setter.IsNil) Add(Register(md, md.GetMethodDefinition(acc.Setter).GetCustomAttributes()), false);
                }
                foreach (var fh in td.GetFields()) Add(Register(md, md.GetFieldDefinition(fh).GetCustomAttributes()), true);
            }
        }
        return keys;
    }

    // fixed string arguments of a RegisterAttribute (Android.Runtime or Java.Interop), or null
    static string[]? Register(MetadataReader md, CustomAttributeHandleCollection attrs)
    {
        foreach (var ah in attrs) {
            var ca = md.GetCustomAttribute(ah);
            string? typeName = null;
            if (ca.Constructor.Kind == HandleKind.MemberReference) {
                var mr = md.GetMemberReference((MemberReferenceHandle)ca.Constructor);
                if (mr.Parent.Kind == HandleKind.TypeReference) typeName = md.GetString(md.GetTypeReference((TypeReferenceHandle)mr.Parent).Name);
            } else if (ca.Constructor.Kind == HandleKind.MethodDefinition) {
                var mdef = md.GetMethodDefinition((MethodDefinitionHandle)ca.Constructor);
                typeName = md.GetString(md.GetTypeDefinition(mdef.GetDeclaringType()).Name);
            }
            if (typeName != "RegisterAttribute" && typeName != "JniTypeSignatureAttribute") continue;
            var br = md.GetBlobReader(ca.Value);
            if (br.ReadUInt16() != 1) continue;
            var list = new List<string>();
            // the constructors used by the generator take 1 or 3 strings; read strings until the named-argument count
            for (int i = 0; i < 3 && br.RemainingBytes > 2; i++) {
                if (br.RemainingBytes == 2) break;
                try { var s = br.ReadSerializedString(); if (s == null) break; list.Add(s); } catch { break; }
            }
            return list.ToArray();
        }
        return null;
    }
}
