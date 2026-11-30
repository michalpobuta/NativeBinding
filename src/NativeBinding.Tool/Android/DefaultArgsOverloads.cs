using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Xamarin.Android.Tools.Bytecode;

namespace NativeBinding.Tool.Android;

/// <summary>
/// C# overloads for the shortened forms of Kotlin default arguments (experiment X2 of
/// docs/research/lower-level-approaches.md, H1). For a function with default values kotlinc emits the full method and a
/// public static synthetic helper <c>name$default(receiver, p1…pn, int mask…, Object marker)</c>; for a constructor a
/// synthetic constructor <c>(p1…pn, int mask…, DefaultConstructorMarker)</c>. Microsoft's binder (workload 37.2.31)
/// binds the full method only and javac refuses to call a synthetic member, but JNI does not look at ACC_SYNTHETIC. Each
/// overload is a copy of the generator's own body for the full method (so every parameter is marshalled exactly as the
/// generator marshals it) with the omitted parameters as locals holding zero/null, the helper's member id, the receiver
/// first (instance members), the mask bits of the omitted parameters and a null marker, invoked through the type's
/// <c>_members.StaticMethods</c> (constructors: the same <c>StartCreateInstance</c> path with the synthetic signature).
///
/// Shapes: the trailing forms only. With value parameters p1…pn whose last t are defaulted, the overloads drop the last
/// 1…t parameters (the forms C# positional calls can express; dotnet/android#13582 makes the same choice). A defaulted
/// parameter followed by a required one stays a positional argument and is passed explicitly. The mask has bit i (in mask
/// word i/32) for Kotlin value parameter i; an extension receiver is a JVM parameter but not a value parameter and gets no
/// bit. Fail closed: a member gets overloads only when the census has per-parameter flags from the metadata, the helper
/// with exactly the expected descriptor is in the same class file, the generated body has the shape below and no C#
/// member of the type (or of a generated supertype, or of Java.Lang.Object) has the same name and parameter types; every
/// other case is listed with a reason. Bodies that do not compile are dropped by the compile fallback, like the async
/// wrappers. R8: <see cref="KeepRules"/> gives one -keepclassmembers per called helper.
/// </summary>
public static class DefaultArgsOverloads
{
    /// <summary>'1' for each Kotlin value parameter that declares a default value, else '0'.</summary>
    public static string Flags(IEnumerable<KotlinValueParameter>? ps) =>
        string.Concat((ps ?? Enumerable.Empty<KotlinValueParameter>()).Select(p => p.Flags.HasFlag(KotlinParameterFlags.DeclaresDefaultValue) ? '1' : '0'));

    /// <summary>An inner (non-static nested) class: Kotlin metadata says inner, or the class's InnerClasses entry for itself
    /// has an outer class and no ACC_STATIC. Its JVM constructors take the outer instance first, a parameter Kotlin's
    /// constructor metadata does not list.</summary>
    public static bool IsInnerClass(ClassFile c, KotlinClass? kclass)
    {
        if (kclass != null && kclass.Flags.HasFlag(KotlinClassFlags.IsInner)) return true;
        var ic = c.InnerClasses?.FirstOrDefault(i => i.InnerClass?.Name.Value == c.ThisClass.Name.Value);
        return ic != null && ic.OuterClass != null && (ic.InnerClassAccessFlags & ClassAccessFlags.Static) == 0
               && (c.AccessFlags & ClassAccessFlags.Interface) == 0;
    }

    /// <summary>True when the Kotlin functions of a class (census keys: "name(descriptor" by signature, "?name/arity" by
    /// name and arity) hold another function with JVM name <paramref name="name"/> and JVM arity <paramref name="arity"/>
    /// keyed by signature: then the name/arity fallback cannot tell which function's flags belong to the JVM method.</summary>
    public static bool FallbackAmbiguous(IEnumerable<string> keys, string name, int arity)
    {
        foreach (var k in keys)
        {
            if (k.StartsWith("?", StringComparison.Ordinal)) continue;
            var p = k.IndexOf('(');
            if (p <= 0 || k[..p] != name) continue;
            if (JvmArity(k[p..]) == arity) return true;
        }
        return false;
    }

    static int JvmArity(string desc)
    {
        int n = 0, i = 1;
        while (i < desc.Length && desc[i] != ')')
        {
            while (desc[i] == '[') i++;
            if (desc[i] == 'L') i = desc.IndexOf(';', i);
            i++; n++;
        }
        return n;
    }

    /// <summary>A member with default arguments: <paramref name="Key"/> "classJvm#name+descriptor" (the census key),
    /// <paramref name="Forms"/> the numbers of value parameters kept (descending), or <paramref name="Skip"/> why none.</summary>
    public sealed record Candidate(string Key, string OwnerJvm, string Name, string Descriptor, bool Ctor, bool Static, int Receiver,
        string Defaults, string? Helper, string? HelperDescriptor, IReadOnlyList<int> Forms, string? Skip);

    /// <summary>One emitted overload: its census key, the helper it calls, the C# text and its signature for clash checks.</summary>
    public sealed record Overload(string Key, string OwnerJvm, string Helper, string HelperDescriptor, int Kept, int[] Masks, string Text, string Signature);

    public sealed class Result
    {
        public List<Overload> Overloads = new();
        /// <summary>census key -> why the member has no (or not every) shortened form; one reason per member.</summary>
        public SortedDictionary<string, string> Skipped = new(StringComparer.Ordinal);
        /// <summary>Forms left out because a superclass declares a method of the same name and parameter count, the members
        /// that lost at least one form that way, and the classes whose superclass chain could not be read (no forms).</summary>
        public int SuperclassClashForms, UnreadableSuperclassForms;
        public SortedSet<string> SuperclassClashMembers = new(StringComparer.Ordinal), UnreadableSuperclassClasses = new(StringComparer.Ordinal);
        public int FormsFor(string key, ISet<string>? dropped = null) => Overloads.Count(o => o.Key == key && (dropped == null || !dropped.Contains(o.Signature)));
    }

    // ------------------------------------------------------------------ candidates (census only)

    /// <summary>The members with default arguments and, per member, the forms to emit or the reason why not.</summary>
    public static List<Candidate> Candidates(JsonObject census)
    {
        var classes = census["classes"]!.AsArray().Select(c => c!.AsObject()).ToList();
        var byJvm = classes.ToDictionary(c => c["jvm"]!.ToString(), c => c, StringComparer.Ordinal);
        var res = new List<Candidate>();
        foreach (var c in classes)
        {
            var cjvm = c["jvm"]!.ToString();
            var members = c["members"]!.AsArray().Select(m => m!.AsObject()).ToList();
            var rows = members.ToDictionary(m => m["jvm"]!.ToString(), m => m, StringComparer.Ordinal);
            var classTags = c["tags"]!.AsArray().Select(t => t!.ToString()).ToHashSet(StringComparer.Ordinal);
            foreach (var m in members)
            {
                var tags = m["tags"]!.AsArray().Select(t => t!.ToString()).ToHashSet(StringComparer.Ordinal);
                if (!tags.Contains("default-args") || m["disposition"]?.ToString() == "excluded" || m["kind"]?.ToString() == "field") continue;
                var jvm = m["jvm"]!.ToString();
                var name = jvm[..jvm.IndexOf('(')];
                var desc = jvm[jvm.IndexOf('(')..];
                var ctor = name == "<init>";
                var isStatic = tags.Contains("static");
                var defaults = m["defaults"]?.ToString() ?? "";
                string? helper = null, helperDesc = null;
                var forms = new List<int>();
                int receiver = 0;
                string? skip = Rule(c, m, tags, classTags, byJvm, rows, ctor, isStatic, desc, name, defaults, ref receiver, ref helper, ref helperDesc, forms);
                res.Add(new Candidate(cjvm + "#" + jvm, cjvm, name, desc, ctor, isStatic, receiver, defaults, helper, helperDesc, forms, skip));
            }
        }
        return res.OrderBy(x => x.Key, StringComparer.Ordinal).ToList();
    }

    static string? Rule(JsonObject c, JsonObject m, HashSet<string> tags, HashSet<string> classTags, Dictionary<string, JsonObject> byJvm,
        Dictionary<string, JsonObject> rows, bool ctor, bool isStatic, string desc, string name, string defaults, ref int receiver,
        ref string? helper, ref string? helperDesc, List<int> forms)
    {
        var cjvm = c["jvm"]!.ToString();
        if (m["defaultsSkip"] is { } dsk) return dsk.ToString();
        if (ctor && classTags.Contains("inner")) return "constructor of an inner class (the outer instance is a hidden first JVM parameter that the Kotlin constructor metadata does not list)";
        if (m["disposition"]?.ToString() == "no-mapping") return "no rule for the member itself: " + m["reason"];
        if (tags.Contains("suspend") || tags.Contains("continuation-param")) return "suspend function: the Async wrapper has no shortened forms";
        if (tags.Contains("jvm-synthetic")) return "@JvmSynthetic member (reached through the reflection facade, which has no shortened forms)";
        if (tags.Contains("mangled-name") || tags.Contains("value-class-in-signature") || tags.Contains("jvmname-hidden-from-java"))
            return "value class or hidden JVM name in the signature";
        if (c["javaKind"]?.ToString() == "interface") return "interface member (the helper is not on a bound class)";
        if (c["kotlin"]?.ToString() == "companion" || IsCompanionLike(cjvm, byJvm))
            return "member of a companion object (its instance is not reachable from C#, BG8401)";
        if (defaults.Length == 0 || defaults.Any(ch => ch is not ('0' or '1'))) return "no per-parameter default flags in the Kotlin metadata";
        if (!CompanionFacade.TryJava(desc, out var ps, out _)) return "descriptor not readable";
        receiver = ps.Count - defaults.Length;
        if (receiver != 0 && !(receiver == 1 && tags.Contains("extension") && !ctor))
            return $"the JVM parameters ({ps.Count}) do not match the Kotlin value parameters ({defaults.Length})";
        if (ctor && !classTags.Contains("final")) return "constructor of a class that is not final (a C# subclass's Java callable wrapper has no synthetic constructor)";
        int trailing = defaults.Length - defaults.TrimEnd('1').Length;
        if (trailing == 0) return "no trailing defaulted parameter (a defaulted parameter followed by a required one cannot be left out positionally)";
        int masks = (defaults.Length + 31) / 32;
        var inner = desc[1..desc.IndexOf(')')];
        var ret = desc[(desc.IndexOf(')') + 1)..];
        if (ctor) { helper = "<init>"; helperDesc = "(" + inner + new string('I', masks) + "Lkotlin/jvm/internal/DefaultConstructorMarker;)V"; }
        else { helper = name + "$default"; helperDesc = "(" + (isStatic ? "" : "L" + cjvm + ";") + inner + new string('I', masks) + "Ljava/lang/Object;)" + ret; }
        if (!rows.TryGetValue(helper + helperDesc, out var h) || !h["tags"]!.AsArray().Any(t => t!.ToString() == "default-args-stub") ||
            (!ctor && !h["tags"]!.AsArray().Any(t => t!.ToString() == "static")) || h["reason"]?.ToString() == "not public or protected")
        { var hd = helperDesc; helper = null; helperDesc = null; return $"no public {(ctor ? "synthetic constructor" : "static helper")} {(ctor ? "<init>" : name + "$default")}{hd} in the class file"; }
        for (int k = 1; k <= trailing; k++) forms.Add(defaults.Length - k);
        return null;
    }

    /// <summary>A nested class held in a static field of its outer class under its own simple name (companion shape).</summary>
    static bool IsCompanionLike(string jvm, Dictionary<string, JsonObject> byJvm)
    {
        var cut = jvm.LastIndexOf('$');
        if (cut < 0 || !byJvm.TryGetValue(jvm[..cut], out var outer)) return false;
        return outer["members"]!.AsArray().Any(f => f!["kind"]?.ToString() == "field" && f["jvm"]!.ToString() == $"{jvm[(cut + 1)..]}:L{jvm};"
            && f["tags"]!.AsArray().Any(t => t!.ToString() == "static") && f["tags"]!.AsArray().Any(t => t!.ToString() == "companion-instance-field"));
    }

    // ------------------------------------------------------------------ generated code

    /// <summary>A member of the generated C# with its body: declaring type chain, declaration line, body lines.</summary>
    public sealed record GeneratedBody(string TypeJni, string Name, string Signature, string Namespace, IReadOnlyList<(string kind, string name)> TypeChain,
        string Declaration, IReadOnlyList<string>? Body)
    {
        /// <summary>The member's <c>[global::System.Obsolete …]</c> attribute lines (Kotlin @Deprecated), trimmed.</summary>
        public IReadOnlyList<string> Obsolete { get; init; } = Array.Empty<string>();
    }

    static readonly Regex ObsoleteRx = new(@"^\[(?:global::System\.)?Obsolete(?:Attribute)?\b.*\]$");

    static readonly Regex RegisterRx = new(@"^\[(?:global::Android\.Runtime\.)?Register \(""(?<jni>[\w/$.<>-]+)""(?:, ""(?<sig>[^""]*)"")?");
    static readonly Regex TypeDeclRx = new(@"\b(?<kind>class|interface|enum|struct)\s+(?<name>\w+)");

    /// <summary>Every registered method and constructor of the generated sources (Invoker classes left out), with body.</summary>
    public static List<GeneratedBody> Parse(string srcDir)
    {
        var list = new List<GeneratedBody>();
        if (!Directory.Exists(srcDir)) return list;
        foreach (var f in Directory.GetFiles(srcDir, "*.cs").OrderBy(x => x, StringComparer.Ordinal))
        {
            var lines = File.ReadAllLines(f);
            var stack = new Stack<(string jni, string kind, string name, int depth)>();
            int depth = 0;
            string? pendingType = null, ns = null;
            (string name, string sig)? pending = null;
            var obsolete = new List<string>();
            for (int i = 0; i < lines.Length; i++)
            {
                var line = lines[i];
                var s = line.Trim();
                var nm = Regex.Match(s, @"^namespace\s+([\w.]+)");
                if (nm.Success) ns = nm.Groups[1].Value;
                var m = RegisterRx.Match(s);
                if (m.Success)
                {
                    var name = m.Groups["jni"].Value; var sig = m.Groups["sig"].Success ? m.Groups["sig"].Value : null;
                    if (name.Contains('/') || (sig == null && stack.Count == 0)) pendingType = name;
                    else if (sig != null && stack.Count > 0)
                    {
                        pending = (name, sig);
                        // the generator writes [Obsolete] above [Register] for methods; other attribute lines may follow it
                        obsolete.Clear();
                        for (int k = i - 1; k >= 0 && lines[k].Trim().StartsWith("[", StringComparison.Ordinal); k--)
                            if (ObsoleteRx.IsMatch(lines[k].Trim())) obsolete.Insert(0, lines[k].Trim());
                    }
                }
                else if (pendingType != null && TypeDeclRx.Match(s) is { Success: true } dm && !s.StartsWith("//") && !s.StartsWith("["))
                {
                    stack.Push((pendingType, dm.Groups["kind"].Value, dm.Groups["name"].Value, depth));
                    pendingType = null;
                }
                else if (pending != null && Regex.IsMatch(s, @"^(get|set)\b")) pending = null;
                else if (pending != null && ObsoleteRx.IsMatch(s)) obsolete.Add(s);
                else if (pending != null && s.Contains('(') && !s.StartsWith("//") && !s.StartsWith("["))
                {
                    var chain = stack.Reverse().Select(x => (x.kind, x.name)).ToList();
                    List<string>? body = null;
                    if (i + 1 < lines.Length && lines[i + 1].Trim() == "{")
                    {
                        body = new List<string>();
                        int d = 0;
                        for (int k = i + 1; k < lines.Length; k++)
                        {
                            body.Add(lines[k]);
                            d += lines[k].Count(ch => ch == '{') - lines[k].Count(ch => ch == '}');
                            if (d == 0) break;
                        }
                    }
                    if (ns != null && stack.Count > 0 && !chain.Any(x => x.name.EndsWith("Invoker", StringComparison.Ordinal)))
                        list.Add(new GeneratedBody(stack.Peek().jni, pending.Value.name, pending.Value.sig, ns, chain, s, body) { Obsolete = obsolete.ToList() });
                    pending = null;
                }
                depth += line.Count(ch => ch == '{') - line.Count(ch => ch == '}');
                while (stack.Count > 0 && depth <= stack.Peek().depth && line.Contains('}')) stack.Pop();
            }
        }
        return list;
    }

    // ------------------------------------------------------------------ emission

    static readonly string[] ObjectMembers = { "ToString/0", "GetHashCode/0", "GetType/0", "Equals/1", "Dispose/0", "Dispose/1", "Wait/0", "Wait/1", "Wait/2",
        "Notify/0", "NotifyAll/0", "Clone/0", "Finalize/0", "JavaFinalize/0", "SetHandle/2", "UnregisterFromRuntime/0", "DisposeUnlessReferenced/0",
        "Disposed/0", "Finalized/0", "SetJniIdentityHashCode/1", "SetPeerReference/1", "SetJniManagedPeerState/1", "MemberwiseClone/0", "ReferenceEquals/2" };

    /// <summary>
    /// The overloads for <paramref name="candidates"/> against the generated code. <paramref name="supers"/>: class JNI name ->
    /// its superclass and interfaces (census), for the clash check through generated supertypes. <paramref name="skip"/>
    /// holds overload signatures the compile fallback dropped in an earlier round.
    /// </summary>
    public static Result Generate(List<Candidate> candidates, List<GeneratedBody> generated, IReadOnlyDictionary<string, List<string>> supers, ISet<string>? skip = null,
        Func<string, string, int, SuperclassLookup>? superclass = null)
    {
        var r = new Result();
        var byKey = generated.GroupBy(g => (g.TypeJni, g.Name == ".ctor" ? "<init>" : g.Name, g.Signature)).ToDictionary(g => g.Key, g => g.First());
        // C# signatures per generated type: "Name/normalised parameter types"
        var sigs = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        foreach (var g in generated)
        {
            if (!sigs.TryGetValue(g.TypeJni, out var set)) sigs[g.TypeJni] = set = new HashSet<string>(StringComparer.Ordinal);
            if (Decl(g) is { } d) set.Add(d.name + "/" + string.Join(",", d.ps.Select(p => Norm(p.type))));
        }
        var names = generated.Select(g => (g.TypeJni, Decl(g)?.name)).Where(x => x.name != null).ToHashSet();
        IEnumerable<string> Chain(string jni)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var todo = new Queue<string>(); todo.Enqueue(jni);
            while (todo.Count > 0)
            {
                var t = todo.Dequeue();
                if (!seen.Add(t)) continue;
                yield return t;
                foreach (var s in supers.GetValueOrDefault(t) ?? new List<string>()) todo.Enqueue(s);
            }
        }
        var emitted = new HashSet<string>(StringComparer.Ordinal);
        foreach (var c in candidates)
        {
            if (c.Skip != null) { r.Skipped[c.Key] = c.Skip; continue; }
            if (!byKey.TryGetValue((c.OwnerJvm, c.Name, c.Descriptor), out var g)) { r.Skipped[c.Key] = "the full method is not in the generated code"; continue; }
            var d = Decl(g);
            if (d == null || g.Body == null) { r.Skipped[c.Key] = "the generated member has no body of its own (abstract) or an unknown declaration"; continue; }
            if (d.Value.ps.Count != c.Receiver + c.Defaults.Length) { r.Skipped[c.Key] = "the generated parameters do not match the JVM parameters"; continue; }
            var reasons = new List<string>();
            foreach (var kept in c.Forms)
            {
                var keptPs = d.Value.ps.Take(c.Receiver + kept).ToList();
                var sig = d.Value.name + "/" + string.Join(",", keptPs.Select(p => Norm(p.type)));
                var key = c.OwnerJvm + "|" + sig;
                if (skip != null && skip.Contains(key)) { reasons.Add($"form with {kept} parameters dropped by the compile fallback"); continue; }
                if (ObjectMembers.Contains(d.Value.name + "/" + keptPs.Count)) { reasons.Add($"form with {kept} parameters: same name and arity as a Java.Lang.Object member"); continue; }
                if (!c.Ctor && Chain(c.OwnerJvm).Any(t => names.Contains((t, d.Value.name)) && t != c.OwnerJvm && sigs.GetValueOrDefault(t)?.Contains(sig) == true)
                    || sigs.GetValueOrDefault(c.OwnerJvm)?.Contains(sig) == true)
                { reasons.Add($"form with {kept} parameters: a member with the same C# signature exists (an @JvmOverloads or Java overload, or a supertype's)"); continue; }
                // C# member lookup drops every base-type candidate once a derived type declares an applicable method; Kotlin
                // prefers the inherited method that needs no default. A form with the name and arity of a superclass method
                // could take calls Kotlin sends to that method (int widens to long, a class converts to its base, ...).
                if (!c.Ctor && superclass != null)
                {
                    var sl = superclass(c.OwnerJvm, c.Name, c.Receiver + kept);
                    if (sl.Unreadable != null)
                    {
                        r.UnreadableSuperclassClasses.Add(c.OwnerJvm); r.UnreadableSuperclassForms++;
                        reasons.Add($"the superclass {sl.Unreadable.Replace('/', '.')} of {c.OwnerJvm.Replace('/', '.')} cannot be read from the class path (no shortened forms for the class)");
                        continue;
                    }
                    if (sl.Clash != null)
                    {
                        r.SuperclassClashForms++; r.SuperclassClashMembers.Add(c.Key);
                        reasons.Add($"form with {kept} parameters: a superclass method with the same name and parameter count: {sl.Clash.Replace('/', '.')}.{c.Name}/{c.Receiver + kept}");
                        continue;
                    }
                }
                if (!emitted.Add(key)) { reasons.Add($"form with {kept} parameters: same C# signature as the shortened form of another member"); continue; }
                var text = Emit(c, g, d.Value, kept, out var why);
                if (text == null) { emitted.Remove(key); reasons.Add(why!); break; }
                r.Overloads.Add(new Overload(c.Key, c.OwnerJvm, c.Helper!, c.HelperDescriptor!, kept, Masks(c.Defaults.Length, kept), text, key));
            }
            if (reasons.Count > 0) r.Skipped[c.Key] = string.Join("; ", reasons.Distinct(StringComparer.Ordinal));
        }
        return r;
    }

    /// <summary>Result of a superclass lookup: <paramref name="Clash"/> the JVM name of the superclass that declares a public or
    /// protected method of the name and parameter count, or <paramref name="Unreadable"/> the superclass that could not be
    /// read; both null: no such method in the chain.</summary>
    public readonly record struct SuperclassLookup(string? Clash, string? Unreadable);

    /// <summary>The mask words for keeping the first <paramref name="kept"/> of <paramref name="n"/> value parameters.</summary>
    public static int[] Masks(int n, int kept)
    {
        var masks = new int[(n + 31) / 32];
        for (int i = kept; i < n; i++) masks[i / 32] |= 1 << (i % 32);
        return masks;
    }

    static readonly Regex MethodDeclRx = new(@"^(?<mods>(?:(?:public|protected|internal|private|static|virtual|abstract|override|unsafe|new|sealed|partial|extern)\s+)*)(?<ret>.+?)\s+(?<name>@?\w+)\s*\((?<params>.*)\)\s*$");
    static readonly Regex CtorDeclRx = new(@"^(?<mods>(?:(?:public|protected|internal|private|unsafe)\s+)*)(?<name>\w+)\s*\((?<params>.*)\)\s*:\s*base\s*\(IntPtr\.Zero, JniHandleOwnership\.DoNotTransfer\)\s*$");

    internal static (string mods, string? ret, string name, List<(string type, string name)> ps)? Decl(GeneratedBody g)
    {
        if (g.Name == ".ctor")
        {
            var cm = CtorDeclRx.Match(g.Declaration);
            if (!cm.Success) return null;
            return (cm.Groups["mods"].Value, null, cm.Groups["name"].Value, SplitParams(cm.Groups["params"].Value));
        }
        var m = MethodDeclRx.Match(g.Declaration);
        if (!m.Success) return null;
        return (m.Groups["mods"].Value, m.Groups["ret"].Value.Trim(), m.Groups["name"].Value, SplitParams(m.Groups["params"].Value));
    }

    static string Norm(string type)
    {
        var t = Regex.Replace(type, @"^\s*(\[[^\]]*\]\s*)*", "");
        t = Regex.Replace(t, @"\bparams\s+", "").Replace("global::", "").Replace("?", "").Replace(" ", "");
        return t;
    }

    static readonly Regex IdRx = new(@"^(?<ind>\s*)const string __id = ""(?<id>[^""]*)"";\s*$");
    static readonly Regex ArgsRx = new(@"^(?<ind>\s*)JniArgumentValue\* __args = stackalloc JniArgumentValue \[(?<n>\d+)\];\s*$");
    static readonly Regex ArgRx = new(@"^(?<ind>\s*)__args \[(?<i>\d+)\] = (?<v>.*)$");
    static readonly Regex InstanceCallRx = new(@"_members\.InstanceMethods\.Invoke(?:Virtual|Abstract|Nonvirtual)(?<t>\w+)Method \(__id, this, __args\)");
    static readonly Regex StaticCallRx = new(@"_members\.StaticMethods\.Invoke(?<t>\w+)Method \(__id, __args\)");
    static readonly Regex CtorCallRx = new(@"_members\.InstanceMethods\.StartCreateInstance \(__id, \(\(object\) this\)\.GetType \(\), __args\)");

    /// <summary>The overload text (nested in its namespace and type chain), or null with the reason.</summary>
    static string? Emit(Candidate c, GeneratedBody g, (string mods, string? ret, string name, List<(string type, string name)> ps) d, int kept, out string? why)
    {
        why = null;
        string? failure = null;
        string Fail(string w) { failure = $"the generated body of the full method has an unexpected shape ({w})"; return null!; }
        var text = EmitCore(c, g, d, kept, Fail);
        why = failure;
        return failure == null ? text : null;
    }

    static string? EmitCore(Candidate c, GeneratedBody g, (string mods, string? ret, string name, List<(string type, string name)> ps) d, int kept, Func<string, string> Fail)
    {
        var body = g.Body!.ToList();
        var idLines = body.Select((l, i) => (l, i)).Where(x => IdRx.IsMatch(x.l)).ToList();
        if (idLines.Count != 1) return Fail("member id");
        var argLines = body.Select((l, i) => (l, i)).Where(x => ArgsRx.IsMatch(x.l)).ToList();
        if (argLines.Count != 1) return Fail("argument array");
        int n = int.Parse(ArgsRx.Match(argLines[0].l).Groups["n"].Value);
        if (n != d.ps.Count) return Fail("argument count");
        var assigns = body.Select((l, i) => (l, i)).Where(x => ArgRx.IsMatch(x.l)).ToList();
        if (assigns.Count != n || !assigns.Select(x => int.Parse(ArgRx.Match(x.l).Groups["i"].Value)).SequenceEqual(Enumerable.Range(0, n))) return Fail("argument assignments");
        bool instance = !c.Static && !c.Ctor;
        var callLines = body.Select((l, i) => (l, i)).Where(x => (c.Ctor ? CtorCallRx : instance ? InstanceCallRx : StaticCallRx).IsMatch(x.l)).ToList();
        if (callLines.Count != 1) return Fail("invocation");
        if (body.Count(l => l.Contains("_members.", StringComparison.Ordinal)) != (c.Ctor ? 2 : 1)) return Fail("other member calls");
        if (c.Ctor && body.Count(l => l.Contains("FinishCreateInstance (__id, this, __args)", StringComparison.Ordinal)) != 1) return Fail("constructor finish");
        int masks = (c.Defaults.Length + 31) / 32;
        int shift = instance ? 1 : 0;
        int total = shift + n + masks + 1;
        var mk = Masks(c.Defaults.Length, kept);
        var ind = ArgRx.Match(assigns[^1].l).Groups["ind"].Value;
        var outLines = new List<string>();
        for (int i = 0; i < body.Count; i++)
        {
            var l = body[i];
            if (i == idLines[0].i)
            {
                var id = c.Ctor ? c.HelperDescriptor! : c.Helper + "." + c.HelperDescriptor;
                outLines.Add($"{IdRx.Match(l).Groups["ind"].Value}const string __id = \"{id}\";");
                continue;
            }
            if (i == argLines[0].i) { outLines.Add($"{ArgsRx.Match(l).Groups["ind"].Value}JniArgumentValue* __args = stackalloc JniArgumentValue [{total}];"); continue; }
            var am = ArgRx.Match(l);
            if (am.Success && assigns.Any(x => x.i == i))
            {
                outLines.Add($"{am.Groups["ind"].Value}__args [{int.Parse(am.Groups["i"].Value) + shift}] = {am.Groups["v"].Value}");
                if (i == assigns[^1].i)
                {
                    if (instance) outLines.Add($"{ind}__args [0] = new JniArgumentValue (this);");
                    for (int k = 0; k < masks; k++) outLines.Add($"{ind}__args [{shift + n + k}] = new JniArgumentValue ({mk[k]});");
                    outLines.Add($"{ind}__args [{total - 1}] = new JniArgumentValue (IntPtr.Zero);");
                }
                continue;
            }
            if (i == callLines[0].i && instance) l = InstanceCallRx.Replace(l, x => $"_members.StaticMethods.Invoke{x.Groups["t"].Value}Method (__id, __args)");
            outLines.Add(l);
        }
        // the omitted parameters: locals with zero/null, marshalled by the copied body as the generator marshals them
        var idInd = IdRx.Match(idLines[0].l).Groups["ind"].Value;
        var omitted = d.ps.Skip(c.Receiver + kept).Select(p => $"{idInd}{LocalType(p.type)} {p.name} = default!;").ToList();
        outLines.InsertRange(1, omitted);
        if (instance)
        {
            // InstanceMethods.Invoke… keeps `self` alive after the JNI call; the static call this copy makes does not, so the
            // receiver (and its global reference) could be collected between building the argument and entering Java
            outLines.Insert(1 + omitted.Count, idInd + "try {");
            outLines.Insert(outLines.Count - 1, idInd + "} finally {\n" + idInd + "\tglobal::System.GC.KeepAlive (this);\n" + idInd + "}");
        }
        var keptPs = d.ps.Take(c.Receiver + kept).Select(p => p.type + " " + p.name);
        var mods = Regex.Replace(d.mods, @"\b(virtual|abstract|override|new|sealed|partial|extern)\s+", "").Trim();
        if (!mods.Contains("unsafe", StringComparison.Ordinal)) mods += " unsafe";
        var head = c.Ctor ? $"{mods} {d.name} ({string.Join(", ", keptPs)}) : base (IntPtr.Zero, JniHandleOwnership.DoNotTransfer)"
                          : $"{mods} {d.ret} {d.name} ({string.Join(", ", keptPs)})";
        var omittedNames = string.Join(", ", d.ps.Skip(c.Receiver + kept).Select(p => p.name.TrimStart('@')));
        var doc = $"\t\t/// <summary>Kotlin {(c.Ctor ? "constructor" : "<c>" + c.Name + "</c>")} with the default value{(d.ps.Count - c.Receiver - kept > 1 ? "s" : "")} of {omittedNames} (calls <c>{(c.Ctor ? "&lt;init&gt;" : c.Helper)}</c> through JNI; generated by NativeBinding).</summary>\n";
        var attrs = string.Concat(g.Obsolete.Select(a => "\t\t" + a + "\n"));
        var inner = doc + attrs + "\t\t" + head + "\n" + string.Join("\n", outLines) + "\n";
        return Nest(g.Namespace, g.TypeChain, inner);
    }

    static string LocalType(string t)
    {
        t = Regex.Replace(t, @"^\s*(\[[^\]]*\]\s*)*", "");
        return Regex.Replace(t, @"^params\s+", "").Trim();
    }

    static string Nest(string ns, IReadOnlyList<(string kind, string name)> chain, string inner)
    {
        var sb = new StringBuilder($"namespace {ns} {{\n");
        foreach (var (kind, name) in chain) sb.Append($"partial {kind} {name} {{\n");
        sb.Append(inner);
        foreach (var _ in chain) sb.Append("}\n");
        return sb.Append("}\n").ToString();
    }

    static List<(string type, string name)> SplitParams(string s)
    {
        var parts = new List<string>();
        int depth = 0, start = 0;
        for (int i = 0; i < s.Length; i++)
        {
            if (s[i] is '<' or '(' or '[') depth++;
            else if (s[i] is '>' or ')' or ']') depth--;
            else if (s[i] == ',' && depth == 0) { parts.Add(s[start..i]); start = i + 1; }
        }
        if (s.Trim().Length > 0) parts.Add(s[start..]);
        return parts.Select(p => p.Trim()).Where(p => p.Length > 0).Select(p =>
        {
            var cut = p.LastIndexOf(' ');
            return (p[..cut].Trim(), p[(cut + 1)..].Trim());
        }).ToList();
    }

    // ------------------------------------------------------------------ outputs

    /// <summary>Additions/NBDefaults.g.cs and the line range of each overload (for the compile fallback).</summary>
    public static (string text, List<(int start, int end, string signature)> lines) Source(IEnumerable<Overload> overloads)
    {
        var sb = new StringBuilder("// Generated by NativeBinding. Do not edit.\n// Shortened forms of Kotlin default arguments: each calls the Kotlin compiler's $default helper (or synthetic constructor) through JNI.\n#nullable enable\nusing System;\nusing Android.Runtime;\nusing Java.Interop;\n");
        var lines = new List<(int, int, string)>();
        int line = sb.ToString().Count(ch => ch == '\n');
        foreach (var o in overloads)
        {
            var start = line + 1;
            sb.Append(o.Text);
            line += o.Text.Count(ch => ch == '\n');
            lines.Add((start, line, o.Signature));
        }
        return (sb.ToString(), lines);
    }

    /// <summary>R8 consumer rules for the helpers the overloads call by name (one -keepclassmembers per helper, sorted).</summary>
    public static string KeepRules(IEnumerable<Overload> overloads)
    {
        var lines = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var o in overloads)
        {
            if (!SyntheticFacade.Proguard(o.HelperDescriptor, out var ps, out var ret)) continue;
            var cls = o.OwnerJvm.Replace('/', '.');
            lines.Add(o.Helper == "<init>"
                ? $"-keepclassmembers class {cls} {{ <init>({string.Join(",", ps)}); }}"
                : $"-keepclassmembers class {cls} {{ static {ret} {o.Helper}({string.Join(",", ps)}); }}");
        }
        return lines.Count == 0 ? "" : "# Generated by NativeBinding: Kotlin default-argument helpers called by name from the shortened-form overloads.\n" + string.Join("\n", lines) + "\n";
    }
}
