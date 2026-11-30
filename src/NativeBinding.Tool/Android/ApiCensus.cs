// Census of a JAR/AAR's public API with Kotlin shapes (port of reference/measurement/android/tools/census).
// Reads class files and kotlin.Metadata with Xamarin.Android.Tools.Bytecode (the reader behind class-parse, shipped in
// the .NET for Android SDK pack). Output is JSON (sorted, no timestamps): classes with members, tags and a disposition.

using System.IO.Compression;
using System.Text.Json.Nodes;
using Xamarin.Android.Tools.Bytecode;

namespace NativeBinding.Tool.Android;

public static class ApiCensus
{
    /// <summary>Census of the class files of the given JARs/AARs (an AAR's classes.jar and libs/*.jar included).</summary>
    public static JsonObject Run(IEnumerable<string> archives)
    {
        Log.OnLog = (level, verbosity, message, a) => { };
        var classes = new List<ClassFile>();
        var errors = new List<string>();
        foreach (var path in archives)
            LoadArchive(new MemoryStream(File.ReadAllBytes(path)), Path.GetFileName(path), classes, errors);
        var json = new CensusModel(classes).ToJson();
        json["loadErrors"] = new JsonArray(errors.Select(e => (JsonNode)e!).ToArray());
        return json;
    }

    internal static void LoadArchive(Stream stream, string name, List<ClassFile> classes, List<string> log)
    {
        using var zip = new ZipArchive(stream, ZipArchiveMode.Read);
        foreach (var e in zip.Entries.OrderBy(e => e.FullName, StringComparer.Ordinal)) {
            if (e.FullName.EndsWith(".jar", StringComparison.Ordinal) &&
                (e.FullName == "classes.jar" || e.FullName.StartsWith("libs/", StringComparison.Ordinal))) {
                var ms = new MemoryStream();
                using (var s = e.Open()) s.CopyTo(ms);
                ms.Position = 0;
                LoadArchive(ms, name + "!" + e.FullName, classes, log);
                continue;
            }
            if (!e.FullName.EndsWith(".class", StringComparison.Ordinal)) continue;
            if (e.FullName.StartsWith("META-INF/", StringComparison.Ordinal)) continue;   // multi-release variants
            if (e.FullName.EndsWith("module-info.class", StringComparison.Ordinal) ||
                e.FullName.EndsWith("package-info.class", StringComparison.Ordinal)) continue;
            try {
                var ms = new MemoryStream();
                using (var s = e.Open()) s.CopyTo(ms);
                ms.Position = 0;
                classes.Add(new ClassFile(ms));
            } catch (Exception ex) {
                log.Add($"{name}!{e.FullName}: {ex.GetType().Name}: {ex.Message}");
            }
        }
    }
}

sealed class CensusModel
{
    readonly List<ClassFile> classes;
    readonly Dictionary<string, ClassFile> byName = new(StringComparer.Ordinal);
    readonly Dictionary<string, KotlinMetadata?> meta = new(StringComparer.Ordinal);
    readonly HashSet<string> valueClasses = new(StringComparer.Ordinal);
    // functions of multi-file facades come from their parts: facade JVM name -> part JVM names
    readonly Dictionary<string, List<string>> facadeParts = new(StringComparer.Ordinal);

    public CensusModel(List<ClassFile> classes)
    {
        this.classes = classes.OrderBy(c => c.ThisClass.Name.Value, StringComparer.Ordinal).ToList();
        foreach (var c in this.classes) {
            byName.TryAdd(c.ThisClass.Name.Value, c);
            var km = ReadMetadata(c);
            meta[c.ThisClass.Name.Value] = km;
            if (km?.Kind == KotlinMetadataKind.Class) {
                var kc = SafeClass(km);
                if (kc != null && kc.Flags.HasFlag(KotlinClassFlags.IsInlineClass)) valueClasses.Add(c.ThisClass.Name.Value);
            }
        }
        // parts of a multi-file facade: d1 of the facade lists them; when the reader leaves d1 empty, the compiler's
        // naming convention <Facade>__<Part> is used (both observed in the Kotlin standard library)
        foreach (var c in this.classes) {
            string n = c.ThisClass.Name.Value;
            if (meta[n]?.Kind != KotlinMetadataKind.MultiFileClassFacade) continue;
            var parts = new List<string>();
            if (meta[n]!.Data1 is { } d1) parts.AddRange(d1.Where(x => byName.ContainsKey(x)));
            if (parts.Count == 0)
                parts.AddRange(this.classes.Select(x => x.ThisClass.Name.Value)
                    .Where(x => x.StartsWith(n + "__", StringComparison.Ordinal) && meta[x]?.Kind == KotlinMetadataKind.MultiFileClassPart));
            facadeParts[n] = parts;
        }
        // well-known value classes of the Kotlin standard library, for libraries that use them without containing them
        foreach (var v in new[] { "kotlin/UInt", "kotlin/ULong", "kotlin/UByte", "kotlin/UShort", "kotlin/Result",
                                  "kotlin/time/Duration", "kotlin/UIntArray", "kotlin/ULongArray", "kotlin/UByteArray", "kotlin/UShortArray" })
            valueClasses.Add(v);
    }

    static KotlinMetadata? ReadMetadata(ClassFile c)
    {
        var rva = c.Attributes.Get<RuntimeVisibleAnnotationsAttribute>();
        var a = rva?.Annotations.FirstOrDefault(x => x.Type == "Lkotlin/Metadata;");
        if (a == null) return null;
        try { return KotlinMetadata.FromAnnotation(a); } catch { return null; }
    }

    static KotlinClass? SafeClass(KotlinMetadata km) { try { return km.AsClassMetadata(); } catch { return null; } }
    static KotlinFile? SafeFile(KotlinMetadata km)
    {
        // AsFileMetadata accepts only Kind == File; a multi-file part has the same layout and is read with ParseMetadata
        try { if (km.Kind == KotlinMetadataKind.File) return km.AsFileMetadata(); } catch { }
        if (km.Kind == KotlinMetadataKind.MultiFileClassPart) {
            // the reader refuses kind 5; its d1 is the same Package message as a file facade's, so read it as one
            try {
                var copy = new KotlinMetadata { Kind = KotlinMetadataKind.File, Data1 = km.Data1, Data2 = km.Data2,
                                                MetadataVersion = km.MetadataVersion, ByteCodeVersion = km.ByteCodeVersion };
                return copy.AsFileMetadata();
            } catch { }
        }
        return null;
    }

    static bool IsPublicOrProtected(MethodAccessFlags f) => (f & (MethodAccessFlags.Public | MethodAccessFlags.Protected)) != 0;
    static bool IsPublicOrProtected(FieldAccessFlags f) => (f & (FieldAccessFlags.Public | FieldAccessFlags.Protected)) != 0;

    bool ClassIsPublic(ClassFile c)
    {
        // the class and every enclosing class must be public (InnerClasses carries a nested class's real access)
        string name = c.ThisClass.Name.Value;
        var cur = c;
        while (true) {
            var ic = cur.InnerClasses?.FirstOrDefault(i => i.InnerClass?.Name.Value == cur.ThisClass.Name.Value);
            var flags = ic != null ? ic.InnerClassAccessFlags : cur.AccessFlags;
            if ((flags & ClassAccessFlags.Public) == 0) return false;
            if (ic == null || ic.OuterClass == null) {
                // a local or anonymous class has no outer class entry but a '$' name: not API
                return ic == null || ic.InnerName != null;
            }
            if (ic.OuterClassName is not { } outerName || !byName.TryGetValue(outerName, out var outer)) return true;   // outer not in the input: trust the flag
            cur = outer;
        }
    }

    static string JavaName(string jvm) => jvm.Replace('/', '.').Replace('$', '.');

    static List<string> ParamTypes(string descriptor, out string ret)
    {
        var list = new List<string>();
        int i = descriptor.IndexOf('(') + 1;
        while (descriptor[i] != ')') list.Add(ReadType(descriptor, ref i));
        i++;
        ret = ReadType(descriptor, ref i);
        return list;
    }

    static string ReadType(string d, ref int i)
    {
        int dims = 0;
        while (d[i] == '[') { dims++; i++; }
        string t;
        switch (d[i]) {
            case 'L': { int end = d.IndexOf(';', i); t = JavaName(d.Substring(i + 1, end - i - 1)); i = end + 1; break; }
            case 'Z': t = "boolean"; i++; break;
            case 'B': t = "byte"; i++; break;
            case 'C': t = "char"; i++; break;
            case 'S': t = "short"; i++; break;
            case 'I': t = "int"; i++; break;
            case 'J': t = "long"; i++; break;
            case 'F': t = "float"; i++; break;
            case 'D': t = "double"; i++; break;
            case 'V': t = "void"; i++; break;
            default: throw new FormatException(d);
        }
        return t + string.Concat(Enumerable.Repeat("[]", dims));
    }

    sealed record KFun(KotlinFunction F, string Owner);

    // Kotlin functions of a class (or of the parts behind a facade), keyed by JVM name + descriptor
    Dictionary<string, KFun> FunctionsOf(string jvmClass, KotlinMetadata? km, out List<KotlinProperty> props, out KotlinClass? kclass)
    {
        var map = new Dictionary<string, KFun>(StringComparer.Ordinal);
        props = new List<KotlinProperty>();
        kclass = null;
        var sources = new List<(KotlinFile file, string owner)>();
        if (km != null) {
            switch (km.Kind) {
                case KotlinMetadataKind.Class:
                    kclass = SafeClass(km);
                    if (kclass != null) sources.Add((kclass, jvmClass));
                    break;
                case KotlinMetadataKind.File:
                case KotlinMetadataKind.MultiFileClassPart:
                    var f = SafeFile(km); if (f != null) sources.Add((f, jvmClass));
                    break;
                case KotlinMetadataKind.MultiFileClassFacade:
                    if (facadeParts.TryGetValue(jvmClass, out var parts))
                        foreach (var p in parts)
                            if (meta.TryGetValue(p, out var pm) && pm != null && SafeFile(pm) is { } pf) sources.Add((pf, p));
                    break;
            }
        }
        if (Environment.GetEnvironmentVariable("NB_CENSUS_DEBUG") == jvmClass)
            Console.Error.WriteLine($"DBG {jvmClass} kind={km?.Kind} parts={(facadeParts.TryGetValue(jvmClass, out var dp) ? string.Join(",", dp.Select(x => x + ":" + meta[x]?.Kind + ":" + (meta[x] is { } mm ? SafeFile(mm)?.Functions?.Count.ToString() ?? "null" : "nometa"))) : "-")} sources={sources.Count}");
        foreach (var (file, owner) in sources) {
            foreach (var fn in file.Functions ?? new List<KotlinFunction>()) {
                string? sig = fn.JvmSignature;
                if (string.IsNullOrEmpty(sig)) { try { sig = KotlinUtilities.ConstructJvmSignature(fn); } catch { sig = null; } }
                if (!string.IsNullOrEmpty(sig) && sig.StartsWith("(", StringComparison.Ordinal)) {
                    map.TryAdd((string.IsNullOrEmpty(fn.JvmName) ? fn.Name : fn.JvmName) + sig, new KFun(fn, owner));
                } else {
                    // no JVM signature in the metadata (it equals the default): match by name and JVM arity
                    int arity = (fn.ValueParameters?.Count ?? 0) + (fn.ReceiverType != null ? 1 : 0) + (fn.Flags.HasFlag(KotlinFunctionFlags.IsSuspend) ? 1 : 0);
                    string k = "?" + (string.IsNullOrEmpty(fn.JvmName) ? fn.Name : fn.JvmName) + "/" + arity;
                    if (map.ContainsKey(k)) map[k] = null!; else map[k] = new KFun(fn, owner);   // null = ambiguous
                }
            }
            if (file.Properties != null) props.AddRange(file.Properties);
        }
        return map;
    }

    // A multi-file facade compiled with -Xmultifile-parts-inherit (the Kotlin standard library) declares nothing itself:
    // it extends a chain of package-private part classes, and Java sees their public methods through the facade.
    IEnumerable<MethodInfo> MethodsOf(ClassFile c, KotlinMetadata? km)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var m in c.Methods) { seen.Add(m.Name + m.Descriptor); yield return m; }
        if (km?.Kind != KotlinMetadataKind.MultiFileClassFacade) yield break;
        var parts = facadeParts.TryGetValue(c.ThisClass.Name.Value, out var p) ? new HashSet<string>(p, StringComparer.Ordinal) : new HashSet<string>();
        var sup = c.SuperClass?.Name.Value;
        while (sup != null && parts.Contains(sup) && byName.TryGetValue(sup, out var part)) {
            foreach (var m in part.Methods)
                if (m.Name != "<init>" && m.Name != "<clinit>" && seen.Add(m.Name + m.Descriptor)) yield return m;
            sup = part.SuperClass?.Name.Value;
        }
    }

    public JsonObject ToJson()
    {
        var outClasses = new JsonArray();
        var byDisposition = new SortedDictionary<string, int>(StringComparer.Ordinal);
        var byTag = new SortedDictionary<string, int>(StringComparer.Ordinal);
        var byKotlinKind = new SortedDictionary<string, int>(StringComparer.Ordinal);
        int classesPublic = 0, membersPublic = 0, kotlinClasses = 0;
        var excludedClasses = new Dictionary<string, string>(StringComparer.Ordinal);   // classes are sorted, so outers come first

        foreach (var c in classes) {
            string jvm = c.ThisClass.Name.Value;
            meta.TryGetValue(jvm, out var km);
            if (km != null) kotlinClasses++;
            bool pub = ClassIsPublic(c);
            var kfuns = FunctionsOf(jvm, km, out var kprops, out var kclass);
            string kotlinKind = KotlinKind(km, kclass);
            var classTags = new SortedSet<string>(StringComparer.Ordinal);
            string? classExclusion = null;
            if (!pub) classExclusion = "class is not public";
            else if (km?.Kind == KotlinMetadataKind.MultiFileClassPart) classExclusion = "Kotlin multi-file class part (its facade carries the API)";
            else if (km?.Kind == KotlinMetadataKind.SyntheticClass) classExclusion = "Kotlin synthetic class (lambda or $DefaultImpls/$WhenMappings)";
            else if (kclass != null && !KotlinUtilities.IsPubliclyVisible(kclass.Visibility)) classExclusion = "Kotlin internal or private class";
            if (kclass != null) {
                if (kclass.Flags.HasFlag(KotlinClassFlags.IsData)) classTags.Add("data-class");
                if ((c.AccessFlags & ClassAccessFlags.Final) != 0) classTags.Add("final");   // DefaultArgsOverloads: constructors
                if (DefaultArgsOverloads.IsInnerClass(c, kclass)) classTags.Add("inner");    // the outer instance is a hidden constructor parameter
                if (kclass.Flags.HasFlag(KotlinClassFlags.IsInlineClass)) classTags.Add("value-class");
                if (kclass.Inheritability == KotlinClassInheritability.Sealed) classTags.Add("sealed");
                if (!string.IsNullOrEmpty(kclass.CompanionObjectName)) classTags.Add("has-companion");
            }
            if (jvm.EndsWith("$DefaultImpls", StringComparison.Ordinal)) classTags.Add("interface-default-impls");
            if (classExclusion == null) {
                // a nested class of an excluded class (Kotlin internal outer class, for example) is excluded too
                var outerName = jvm;
                while (classExclusion == null && outerName.LastIndexOf('$') > 0) {
                    outerName = outerName.Substring(0, outerName.LastIndexOf('$'));
                    if (excludedClasses.TryGetValue(outerName, out var oe)) classExclusion = "enclosing class excluded: " + oe;
                }
            }
            if (classExclusion != null) excludedClasses[jvm] = classExclusion;
            if (classExclusion == null) { classesPublic++; byKotlinKind[kotlinKind] = byKotlinKind.GetValueOrDefault(kotlinKind) + 1; }

            var members = new JsonArray();
            var memberRows = new List<(string sortKey, JsonObject row)>();
            var methodNames = MethodsOf(c, km).Select(m => m.Name).ToHashSet(StringComparer.Ordinal);

            foreach (var m in MethodsOf(c, km)) {
                string desc = m.Descriptor;
                var ptypes = ParamTypes(desc, out var ret);
                bool isCtor = m.Name == "<init>";
                if (m.Name == "<clinit>") continue;
                string simple = JavaName(jvm);
                string path = $"{simple}.{(isCtor ? "<init>" : m.Name)}({string.Join(",", ptypes)})";
                var tags = new SortedSet<string>(StringComparer.Ordinal);
                string? reason = classExclusion;
                bool synthetic = (m.AccessFlags & MethodAccessFlags.Synthetic) != 0;
                bool bridge = (m.AccessFlags & MethodAccessFlags.Bridge) != 0;
                if (reason == null && !IsPublicOrProtected(m.AccessFlags)) reason = "not public or protected";
                if (reason == null && bridge) reason = "bridge method";
                if (reason == null && m.Name.EndsWith("$default", StringComparison.Ordinal)) { reason = "Kotlin default-argument stub"; tags.Add("default-args-stub"); }
                if (reason == null && synthetic) reason = "synthetic";
                // Kotlin `internal` members get the JVM name <name>$<module> (seen in OkHttp: getCache$okhttp); the binder drops
                // them too ("its name contains a dollar sign")
                if (reason == null && m.Name.IndexOf('$') > 0 && !m.Name.StartsWith("access$", StringComparison.Ordinal) && !m.Name.EndsWith("$default", StringComparison.Ordinal))
                    reason = "Kotlin internal (module-mangled JVM name)";
                if (reason == null && (m.Name.EndsWith("-impl", StringComparison.Ordinal) || m.Name.StartsWith("box-impl", StringComparison.Ordinal) ||
                                       m.Name.StartsWith("unbox-impl", StringComparison.Ordinal) || m.Name.StartsWith("constructor-impl", StringComparison.Ordinal)))
                    reason = "value-class implementation method (class-parse hides it)";
                if ((m.AccessFlags & MethodAccessFlags.Static) != 0) tags.Add("static");
                if (isCtor) tags.Add("constructor");
                if (desc.Contains("Lkotlin/coroutines/Continuation;)", StringComparison.Ordinal)) tags.Add("continuation-param");
                if (desc.Contains("Lkotlinx/coroutines/flow/", StringComparison.Ordinal)) tags.Add("flow");
                if (desc.Contains("Lkotlin/jvm/functions/Function", StringComparison.Ordinal)) tags.Add("kotlin-lambda");
                if (desc.Contains("Landroidx/compose/runtime/Composer;", StringComparison.Ordinal)) tags.Add("compose");
                // '-' in a JVM name: either a value-class mangled function (foo-HASH, bound by the generator under the
                // demangled name with the underlying type, dotnet/java-interop#534) or a name Kotlin hides from Java on
                // purpose (@JvmName("-deprecated_x"), seen in OkHttp)
                if (m.Name.StartsWith("-", StringComparison.Ordinal)) tags.Add("jvmname-hidden-from-java");
                else if (m.Name.Contains('-')) tags.Add("mangled-name");
                if (UsesValueClass(desc)) tags.Add("value-class-in-signature");
                var sig = m.Attributes.Get<SignatureAttribute>();
                if (sig != null && sig.Value.StartsWith("<", StringComparison.Ordinal)) tags.Add("generic-method");

                string? kotlinName = null;
                string? kotlinReturn = null;
                string? defaults = null;   // per Kotlin value parameter: '1' declares a default value (DefaultArgsOverloads)
                string? row_defaultsSkip = null;
                if ((kfuns.TryGetValue(m.Name + desc, out var kf) || kfuns.TryGetValue("?" + m.Name + "/" + ptypes.Count, out kf)) && kf != null) {
                    var f = kf.F;
                    kotlinName = f.Name;
                    tags.Add("kotlin-function");
                    if (!KotlinUtilities.IsPubliclyVisible(f.Flags)) { reason ??= "Kotlin internal or private"; tags.Add("kotlin-internal"); }
                    if (f.Flags.HasFlag(KotlinFunctionFlags.IsSuspend))
                    {
                        tags.Add("suspend");
                        // the result type of a suspend function is erased to Object on the JVM; the metadata keeps it
                        // (the reader gives a class name with a trailing ';', "com/x/Offerings;", and built-ins without, "kotlin/Unit")
                        if (f.ReturnType?.ClassName is { Length: > 0 } rc) kotlinReturn = rc.TrimEnd(';') + (f.ReturnType.Nullable ? "?" : "");
                        else if (f.ReturnType != null) kotlinReturn = "*";   // a type parameter (suspend fun <T> f(): T)
                    }
                    if (f.ReceiverType != null) tags.Add("extension");
                    if (f.Flags.HasFlag(KotlinFunctionFlags.IsInline)) tags.Add("inline");
                    if (f.TypeParameters != null && f.TypeParameters.Any(IsReified)) tags.Add("reified");
                    if (f.ValueParameters != null && f.ValueParameters.Any(p => p.Flags.HasFlag(KotlinParameterFlags.DeclaresDefaultValue))) {
                        tags.Add("default-args");
                        defaults = DefaultArgsOverloads.Flags(f.ValueParameters);
                        // flags found through the name/arity fallback belong to this method only when no other Kotlin function
                        // of the class has the same JVM name and arity
                        if (!kfuns.ContainsKey(m.Name + desc) && DefaultArgsOverloads.FallbackAmbiguous(kfuns.Keys, m.Name, ptypes.Count))
                        { defaults = null; row_defaultsSkip = "the Kotlin function was matched by JVM name and arity, and another Kotlin function of the class has the same JVM name and arity"; }
                        if (!methodNames.Contains(m.Name + "$default")) tags.Add("default-args-no-stub");
                    }
                    if (km?.Kind is KotlinMetadataKind.File or KotlinMetadataKind.MultiFileClassFacade) tags.Add("top-level");
                } else if (km != null && !isCtor && PropertyFor(m.Name, kprops) is { } kp) {
                    kotlinName = kp.Name;
                    tags.Add("kotlin-property-accessor");
                    if (kp.IsInternalVisibility || kp.IsPrivateVisibility) { reason ??= "Kotlin internal or private"; tags.Add("kotlin-internal"); }
                    if (kp.ReceiverType != null) tags.Add("extension");
                    if (km.Kind is KotlinMetadataKind.File or KotlinMetadataKind.MultiFileClassFacade) tags.Add("top-level");
                } else if (km != null && isCtor && kclass != null) {
                    tags.Add("kotlin-constructor");
                    if (ptypes.Count > 0 && ptypes[^1] == "kotlin.jvm.internal.DefaultConstructorMarker") { reason ??= "Kotlin default-argument constructor stub"; tags.Add("default-args-stub"); }
                    var kctor = MatchConstructor(kclass, ptypes.Count);
                    if (kctor != null && !KotlinUtilities.IsPubliclyVisible(kctor.Flags)) { reason ??= "Kotlin internal or private"; tags.Add("kotlin-internal"); }
                    if (kctor != null && kctor.ValueParameters != null && kctor.ValueParameters.Any(p => p.Flags.HasFlag(KotlinParameterFlags.DeclaresDefaultValue)))
                    { tags.Add("default-args"); defaults = DefaultArgsOverloads.Flags(kctor.ValueParameters); }
                }
                if (kotlinKind == "companion") tags.Add("companion-member");
                if (kotlinKind == "object") tags.Add("object-member");
                if (km != null && !tags.Contains("kotlin-function") && !tags.Contains("kotlin-property-accessor") && !isCtor) tags.Add("kotlin-unmatched");
                // ACC_SYNTHETIC on a function Kotlin metadata lists as public (@JvmSynthetic, or a property accessor with
                // @get:JvmSynthetic): public Kotlin API hidden from Java source only (measured on RevenueCat: awaitOfferings,
                // awaitCustomerInfo, … were excluded as "synthetic"). Counted as public API; SyntheticFacade calls it by name.
                // Reified inline functions stay no-mapping (their synthetic body throws), Kotlin-internal ones stay excluded.
                if (reason == "synthetic" && !bridge && !tags.Contains("reified") && !tags.Contains("kotlin-internal") && !isCtor
                    && (tags.Contains("kotlin-function") || tags.Contains("kotlin-property-accessor"))
                    && m.Name.IndexOf('$') < 0 && m.Name.IndexOf('-') < 0 && m.Name.IndexOf('<') < 0)
                {
                    reason = null;
                    tags.Add("jvm-synthetic");
                }
                // suspend is read from the metadata; a Continuation parameter without it is still a coroutine entry point
                if (tags.Contains("continuation-param") && !tags.Contains("suspend") && km != null && tags.Contains("kotlin-function")) tags.Add("continuation-explicit");
                // the JVM shape of a suspend function without Kotlin metadata (a Java class written to that shape): a last
                // Continuation parameter and an Object result
                if (km == null && desc.EndsWith("Lkotlin/coroutines/Continuation;)Ljava/lang/Object;", StringComparison.Ordinal)) { tags.Add("suspend"); tags.Add("suspend-shaped"); }

                var (disp, why) = Disposition(reason, tags, kotlinKind);
                var row = new JsonObject {
                    ["path"] = path,
                    ["kind"] = isCtor ? "constructor" : "method",
                    ["jvm"] = m.Name + desc,
                };
                if (kotlinName != null && kotlinName != m.Name) row["kotlinName"] = kotlinName;
                if (kotlinReturn != null) row["kotlinReturn"] = kotlinReturn;
                if (defaults != null) row["defaults"] = defaults;
                if (row_defaultsSkip != null) row["defaultsSkip"] = row_defaultsSkip;
                row["tags"] = new JsonArray(tags.Select(t => (JsonNode)t!).ToArray());
                row["disposition"] = disp;
                if (why != null) row["reason"] = why;
                memberRows.Add((path + "#" + m.Name + desc, row));
            }

            foreach (var f in c.Fields) {
                string path = $"{JavaName(jvm)}.{f.Name}";
                var tags = new SortedSet<string>(StringComparer.Ordinal) { "field" };
                string? reason = classExclusion;
                if (reason == null && !IsPublicOrProtected(f.AccessFlags)) reason = "not public or protected";
                if (reason == null && (f.AccessFlags & FieldAccessFlags.Synthetic) != 0) reason = "synthetic";
                if ((f.AccessFlags & FieldAccessFlags.Static) != 0) tags.Add("static");
                if (kclass != null && f.Name == kclass.CompanionObjectName && (f.AccessFlags & FieldAccessFlags.Static) != 0) tags.Add("companion-instance-field");
                if (kclass != null && f.Name == "INSTANCE" && kotlinKind == "object") tags.Add("object-instance-field");
                if (UsesValueClass(f.Descriptor)) tags.Add("value-class-in-signature");
                // a property's backing field (const val, @JvmField) carries the property's Kotlin visibility
                var fp = km != null ? kprops.FirstOrDefault(p => p.Name == f.Name) : null;
                if (fp != null) {
                    tags.Add("kotlin-property-field");
                    if (fp.IsInternalVisibility || fp.IsPrivateVisibility) { reason ??= "Kotlin internal or private"; tags.Add("kotlin-internal"); }
                }
                var (disp, why) = Disposition(reason, tags, kotlinKind);
                var row = new JsonObject {
                    ["path"] = path, ["kind"] = "field", ["jvm"] = f.Name + ":" + f.Descriptor,
                    ["tags"] = new JsonArray(tags.Select(t => (JsonNode)t!).ToArray()),
                    ["disposition"] = disp,
                };
                if (why != null) row["reason"] = why;
                memberRows.Add((path + "#" + f.Name + f.Descriptor, row));
            }

            foreach (var (_, row) in memberRows.OrderBy(r => r.sortKey, StringComparer.Ordinal)) {
                members.Add(row);
                string disp = row["disposition"]!.GetValue<string>();
                if (disp != "excluded") {
                    membersPublic++;
                    byDisposition[disp] = byDisposition.GetValueOrDefault(disp) + 1;
                    foreach (var t in row["tags"]!.AsArray()) byTag[t!.GetValue<string>()] = byTag.GetValueOrDefault(t!.GetValue<string>()) + 1;
                }
            }

            var crow = new JsonObject {
                ["name"] = JavaName(jvm),
                ["jvm"] = jvm,
                ["javaKind"] = (c.AccessFlags & ClassAccessFlags.Annotation) != 0 ? "annotation"
                             : (c.AccessFlags & ClassAccessFlags.Interface) != 0 ? "interface"
                             : (c.AccessFlags & ClassAccessFlags.Enum) != 0 ? "enum" : "class",
                ["kotlin"] = kotlinKind,
                ["super"] = c.SuperClass?.Name.Value,
                ["interfaces"] = new JsonArray(c.Interfaces.Select(i => (JsonNode)i.Name.Value!).ToArray()),
                ["tags"] = new JsonArray(classTags.Select(t => (JsonNode)t!).ToArray()),
            };
            if (classExclusion != null) crow["excluded"] = classExclusion;
            crow["members"] = members;
            outClasses.Add(crow);
        }

        JsonObject Dict(SortedDictionary<string, int> d) { var o = new JsonObject(); foreach (var kv in d) o[kv.Key] = kv.Value; return o; }
        return new JsonObject {
            ["summary"] = new JsonObject {
                ["classesRead"] = classes.Count,
                ["classesWithKotlinMetadata"] = kotlinClasses,
                ["classesPublic"] = classesPublic,
                ["membersPublic"] = membersPublic,
                ["byDisposition"] = Dict(byDisposition),
                ["byKotlinKind"] = Dict(byKotlinKind),
                ["byTag"] = Dict(byTag),
            },
            ["dispositionRules"] = new JsonArray(Rules.Select(r => (JsonNode)r!).ToArray()),
            ["classes"] = outClasses,
        };
    }

    static readonly string[] Rules = {
        "excluded: not visible from Java or C# (non-public, synthetic, bridge, Kotlin internal/private, $default stubs, multi-file parts, synthetic classes)",
        "no-mapping: compose (a @Composable function takes a Composer and is only callable from the Compose compiler's code)",
        "no-mapping: reified (a public inline function with a reified type parameter is a synthetic method: Java and C# cannot call it)",
        "needs-facade: suspend (bound as-is it takes a Continuation and returns Object/COROUTINE_SUSPENDED)",
        "needs-facade: flow (a Flow is collected through a suspend function)",
        "needs-facade: jvm-synthetic (a public Kotlin function marked ACC_SYNTHETIC, @JvmSynthetic: hidden from Java and the binder, called by name through a generated facade)",
        "as-is-partial: mangled-name (a function taking a value class has a '-hash' JVM name; the generator binds it under the plain name with the underlying type)",
        "as-is-partial: default-args (only the full parameter list exists for Java unless @JvmOverloads produced overloads)",
        "as-is-partial: value-class-in-signature (the value class is passed as its underlying type, e.g. long for Duration)",
        "as-is: everything else (Java members, top-level and extension functions as statics of the facade, companion and object members through their instance field)",
    };

    static (string, string?) Disposition(string? reason, SortedSet<string> tags, string kotlinKind)
    {
        // a public inline function with a reified type parameter is compiled as a synthetic method (seen in the Kotlin
        // standard library): Kotlin callers inline it, Java and C# cannot call it. Counted, not hidden.
        if (reason == "synthetic" && tags.Contains("reified")) return ("no-mapping", "inline function with a reified type parameter (synthetic in bytecode)");
        if (reason != null) return ("excluded", reason);
        if (tags.Contains("compose")) return ("no-mapping", "Compose function");
        if (tags.Contains("reified")) return ("no-mapping", "inline function with a reified type parameter");
        if (tags.Contains("suspend") || tags.Contains("continuation-explicit")) return ("needs-facade", "suspend function");
        if (tags.Contains("jvm-synthetic")) return ("needs-facade", "@JvmSynthetic: public Kotlin API hidden from Java (called through a facade)");
        if (tags.Contains("flow")) return ("needs-facade", "Flow in the signature");
        if (tags.Contains("mangled-name")) return ("as-is-partial", "value-class parameter: bound under the demangled name with the underlying type");
        if (tags.Contains("default-args")) return ("as-is-partial", "default arguments: only the full parameter list");
        if (tags.Contains("value-class-in-signature")) return ("as-is-partial", "value class passed as its underlying type");
        return ("as-is", null);
    }

    bool UsesValueClass(string desc)
    {
        foreach (var v in valueClasses) if (desc.Contains("L" + v + ";", StringComparison.Ordinal)) return true;
        return false;
    }

    static bool IsReified(KotlinTypeParameter p) => p.Reified;

    static KotlinConstructor? MatchConstructor(KotlinClass k, int jvmParamCount)
    {
        var hits = k.Constructors?.Where(c => (c.ValueParameters?.Count ?? 0) == jvmParamCount).ToList();
        return hits != null && hits.Count == 1 ? hits[0] : null;
    }

    static KotlinProperty? PropertyFor(string jvmName, List<KotlinProperty> props)
    {
        foreach (var p in props) {
            if (string.IsNullOrEmpty(p.Name)) continue;
            var cap = KotlinUtilities.Capitalize(p.Name);
            if (jvmName == "get" + cap || jvmName == "set" + cap || jvmName == p.Name ||
                (p.Name.StartsWith("is", StringComparison.Ordinal) && jvmName == "set" + p.Name.Substring(2)))
                return p;
        }
        return null;
    }

    static string KotlinKind(KotlinMetadata? km, KotlinClass? kc)
    {
        if (km == null) return "java";
        switch (km.Kind) {
            case KotlinMetadataKind.File: return "file-facade";
            case KotlinMetadataKind.MultiFileClassFacade: return "multifile-facade";
            case KotlinMetadataKind.MultiFileClassPart: return "multifile-part";
            case KotlinMetadataKind.SyntheticClass: return "synthetic";
        }
        if (kc == null) return "class-unreadable";
        return kc.ObjectType switch {
            KotlinClassType.Interface => "interface",
            KotlinClassType.EnumClass => "enum",
            KotlinClassType.EnumEntry => "enum-entry",
            KotlinClassType.AnnotationClass => "annotation",
            KotlinClassType.Object => "object",
            KotlinClassType.CompanionObject => "companion",
            _ => "class",
        };
    }
}
