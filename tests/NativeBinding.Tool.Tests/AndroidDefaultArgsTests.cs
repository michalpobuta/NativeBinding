using System.Text.Json.Nodes;
using NativeBinding.Tool.Android;
using Xunit;

namespace NativeBinding.Tool.Tests;

/// <summary>Shortened forms of Kotlin default arguments (DefaultArgsOverloads, experiment X2): which members get which
/// forms, the fail-closed rules, the JNI call each overload makes, clashes, keep rules. Run-time behaviour is proven on
/// the emulator (tests/declared/CorpusRuntime/RevenueCatAmplitude.cs, Debug and R8 Release).</summary>
public class AndroidDefaultArgsTests
{
    static string Generated => Path.Combine(Fixtures.TestDir(), "AndroidFixtures", "defaults-generated");

    static JsonObject Member(string jvm, string defaults, params string[] tags)
    {
        var o = new JsonObject { ["path"] = "p", ["kind"] = jvm.StartsWith("<init>") ? "constructor" : "method", ["jvm"] = jvm,
            ["tags"] = new JsonArray(tags.Append("default-args").Append("kotlin-function").Select(t => (JsonNode)t).ToArray()), ["disposition"] = "as-is-partial" };
        if (defaults.Length > 0) o["defaults"] = defaults;
        return o;
    }

    static JsonObject Stub(string jvm, bool isStatic = true) => new()
    {
        ["path"] = "p", ["kind"] = jvm.StartsWith("<init>") ? "constructor" : "method", ["jvm"] = jvm,
        ["tags"] = new JsonArray((isStatic ? new[] { "default-args-stub", "static" } : new[] { "default-args-stub" }).Select(t => (JsonNode)t).ToArray()),
        ["disposition"] = "excluded", ["reason"] = jvm.StartsWith("<init>") ? "synthetic" : "Kotlin default-argument stub",
    };

    static JsonObject Class(string jvm, string[] classTags, string javaKind, string kotlin, params JsonObject[] members) => new()
    {
        ["name"] = jvm.Replace('/', '.'), ["jvm"] = jvm, ["javaKind"] = javaKind, ["kotlin"] = kotlin, ["super"] = "java/lang/Object",
        ["interfaces"] = new JsonArray(), ["tags"] = new JsonArray(classTags.Select(t => (JsonNode)t).ToArray()), ["members"] = new JsonArray(members),
    };

    static JsonObject Census() => new()
    {
        ["classes"] = new JsonArray(
            Class("com/x/Greeter", new[] { "final" }, "class", "class",
                Member("<init>(Ljava/lang/String;I)V", "01"),
                Stub("<init>(Ljava/lang/String;IILkotlin/jvm/internal/DefaultConstructorMarker;)V", isStatic: false),
                Member("greet(Ljava/lang/String;IZ)Ljava/lang/String;", "011"),
                Stub("greet$default(Lcom/x/Greeter;Ljava/lang/String;IZILjava/lang/Object;)Ljava/lang/String;"),
                Member("greet(Ljava/lang/String;I)Ljava/lang/String;", "", "java-overload-of-the-above"),
                Member("tags(Ljava/util/List;J)V", "11", "static"),
                Stub("tags$default(Ljava/util/List;JILjava/lang/Object;)V"),
                Member("toString(Ljava/lang/String;)Ljava/lang/String;", "1"),
                Stub("toString$default(Lcom/x/Greeter;Ljava/lang/String;ILjava/lang/Object;)Ljava/lang/String;"),
                Member("middle(ILjava/lang/String;)V", "10"),
                Stub("middle$default(Lcom/x/Greeter;ILjava/lang/String;ILjava/lang/Object;)V"),
                Member("noHelper(I)V", "1"),
                Member("wrongHelper(I)V", "1"),
                Stub("wrongHelper$default(Lcom/x/Greeter;IJLjava/lang/Object;)V"),
                Member("load(ILkotlin/coroutines/Continuation;)Ljava/lang/Object;", "1", "suspend", "continuation-param"),
                Member("noFlags(I)V", "")),
            Class("com/x/Outer$Inner", new[] { "final", "inner" }, "class", "class",
                Member("<init>(Lcom/x/Outer;I)V", "01"),
                Stub("<init>(Lcom/x/Outer;IILkotlin/jvm/internal/DefaultConstructorMarker;)V", isStatic: false)),
            Class("com/x/Twins", new[] { "final" }, "class", "class",
                AmbiguousMember()),
            Class("com/x/Open", new string[0], "class", "class",
                Member("<init>(I)V", "1"),
                Stub("<init>(IILkotlin/jvm/internal/DefaultConstructorMarker;)V", isStatic: false)),
            Class("com/x/UtilsKt", new string[0], "class", "file-facade",
                Member("shout(Ljava/lang/String;I)Ljava/lang/String;", "1", "static", "extension", "top-level"),
                Stub("shout$default(Ljava/lang/String;IILjava/lang/Object;)Ljava/lang/String;"),
                Member("wide(" + string.Concat(Enumerable.Repeat("I", 33)) + ")V", new string('0', 31) + "11", "static", "top-level"),
                Stub("wide$default(" + string.Concat(Enumerable.Repeat("I", 33)) + "IILjava/lang/Object;)V")),
            Class("com/x/Api", new string[0], "interface", "interface",
                Member("call(I)V", "1"),
                Stub("call$default(Lcom/x/Api;IILjava/lang/Object;)V")))
    };

    static JsonObject AmbiguousMember()
    {
        var m = Member("pick(I)V", "", "static");
        m["defaultsSkip"] = "the Kotlin function was matched by JVM name and arity, and another Kotlin function of the class has the same JVM name and arity";
        return m;
    }

    static Dictionary<string, DefaultArgsOverloads.Candidate> Candidates() => DefaultArgsOverloads.Candidates(Census()).ToDictionary(c => c.Key.Split('#')[1], c => c);

    [Fact]
    public void Trailing_forms_only_and_the_helper_must_have_the_exact_descriptor()
    {
        var c = Candidates();
        Assert.Equal(new[] { 2, 1 }, c["greet(Ljava/lang/String;IZ)Ljava/lang/String;"].Forms);
        Assert.Null(c["greet(Ljava/lang/String;IZ)Ljava/lang/String;"].Skip);
        Assert.Equal("greet$default", c["greet(Ljava/lang/String;IZ)Ljava/lang/String;"].Helper);
        Assert.Equal(new[] { 1, 0 }, c["tags(Ljava/util/List;J)V"].Forms);
        Assert.Equal(new[] { 1 }, c["<init>(Ljava/lang/String;I)V"].Forms);
        Assert.Equal("(Ljava/lang/String;IILkotlin/jvm/internal/DefaultConstructorMarker;)V", c["<init>(Ljava/lang/String;I)V"].HelperDescriptor);
        Assert.StartsWith("no trailing defaulted parameter", c["middle(ILjava/lang/String;)V"].Skip);
        Assert.StartsWith("no public static helper noHelper$default(Lcom/x/Greeter;IILjava/lang/Object;)V", c["noHelper(I)V"].Skip);
        Assert.StartsWith("no public static helper wrongHelper$default(Lcom/x/Greeter;IILjava/lang/Object;)V", c["wrongHelper(I)V"].Skip);
        Assert.StartsWith("suspend function", c["load(ILkotlin/coroutines/Continuation;)Ljava/lang/Object;"].Skip);
        Assert.StartsWith("no per-parameter default flags", c["noFlags(I)V"].Skip);
        Assert.StartsWith("constructor of a class that is not final", c["<init>(I)V"].Skip);
        Assert.StartsWith("interface member", c["call(I)V"].Skip);
        Assert.Empty(c["noHelper(I)V"].Forms);
    }

    [Fact]
    public void Extension_receiver_gets_no_mask_bit_and_33_parameters_take_two_mask_words()
    {
        var c = Candidates();
        var shout = c["shout(Ljava/lang/String;I)Ljava/lang/String;"];
        Assert.Null(shout.Skip);
        Assert.Equal(1, shout.Receiver);
        Assert.Equal(new[] { 0 }, shout.Forms);
        Assert.Equal(new[] { 1 }, DefaultArgsOverloads.Masks(1, 0));
        var wide = c["wide(" + string.Concat(Enumerable.Repeat("I", 33)) + ")V"];
        Assert.Null(wide.Skip);
        Assert.Equal(new[] { 32, 31 }, wide.Forms);
        Assert.Equal(new[] { 0, 1 }, DefaultArgsOverloads.Masks(33, 32));
        Assert.Equal(new[] { int.MinValue, 1 }, DefaultArgsOverloads.Masks(33, 31));
        Assert.Equal(new[] { 6 }, DefaultArgsOverloads.Masks(3, 1));   // greet(greeting): times bit 1, loud bit 2 (dotnet/android#13582's example)
    }

    static DefaultArgsOverloads.Result Generate() =>
        DefaultArgsOverloads.Generate(DefaultArgsOverloads.Candidates(Census()), DefaultArgsOverloads.Parse(Generated), new Dictionary<string, List<string>>());

    [Fact]
    public void Overloads_call_the_helper_with_receiver_mask_and_null_marker()
    {
        var r = Generate();
        var greet = Assert.Single(r.Overloads, o => o.Key.EndsWith("#greet(Ljava/lang/String;IZ)Ljava/lang/String;"));
        Assert.Equal(1, greet.Kept);
        Assert.Contains("public unsafe string Greet (string greeting)\n", greet.Text);
        Assert.Contains("const string __id = \"greet$default.(Lcom/x/Greeter;Ljava/lang/String;IZILjava/lang/Object;)Ljava/lang/String;\";", greet.Text);
        Assert.Contains("int times = default!;", greet.Text);
        Assert.Contains("bool loud = default!;", greet.Text);
        Assert.Contains("JniArgumentValue* __args = stackalloc JniArgumentValue [6];", greet.Text);
        Assert.Contains("__args [1] = new JniArgumentValue (native_greeting);", greet.Text);
        Assert.Contains("__args [0] = new JniArgumentValue (this);", greet.Text);
        Assert.Contains("__args [4] = new JniArgumentValue (6);", greet.Text);
        Assert.Contains("__args [5] = new JniArgumentValue (IntPtr.Zero);", greet.Text);
        Assert.Contains("_members.StaticMethods.InvokeObjectMethod (__id, __args)", greet.Text);
        // the receiver stays alive until Java has returned (InstanceMethods.Invoke… did that for the full method)
        Assert.Contains("\t\t\t} finally {\n\t\t\t\tglobal::System.GC.KeepAlive (this);\n\t\t\t}\n\t\t}\n", greet.Text);
        Assert.True(greet.Text.IndexOf("try {", StringComparison.Ordinal) < greet.Text.IndexOf("InvokeObjectMethod", StringComparison.Ordinal));
        // Kotlin @Deprecated: the full method's [Obsolete] goes onto each form
        Assert.Contains("\t\t[global::System.Obsolete (@\"deprecated\")]\n\t\tpublic unsafe string Greet (string greeting)\n", greet.Text);
        Assert.DoesNotContain("InstanceMethods", greet.Text);
        Assert.DoesNotContain("virtual", greet.Text);
        Assert.Contains("namespace Com.X {\npartial class Greeter {\n", greet.Text);
        // the form keeping two parameters has the C# signature of the @JvmOverloads/Java overload greet(String, int)
        Assert.Contains("a member with the same C# signature exists", r.Skipped["com/x/Greeter#greet(Ljava/lang/String;IZ)Ljava/lang/String;"]);
    }

    [Fact]
    public void Static_and_constructor_overloads_keep_the_generator_marshalling()
    {
        var r = Generate();
        var tags = r.Overloads.Where(o => o.Key.EndsWith("#tags(Ljava/util/List;J)V")).ToList();
        Assert.Equal(new[] { 1, 0 }, tags.Select(t => t.Kept));
        Assert.Contains("public static unsafe void Tags ()\n", tags[1].Text);
        Assert.Contains("global::System.Collections.Generic.IList<string>? names = default!;", tags[1].Text);
        Assert.Contains("JavaList<string>.ToLocalJniHandle (names)", tags[1].Text);
        Assert.Contains("__args [2] = new JniArgumentValue (3);", tags[1].Text);
        Assert.Contains("__args [3] = new JniArgumentValue (IntPtr.Zero);", tags[1].Text);
        Assert.Contains("_members.StaticMethods.InvokeVoidMethod (__id, __args)", tags[1].Text);
        var ctor = Assert.Single(r.Overloads, o => o.Helper == "<init>");
        Assert.Contains("public unsafe Greeter (string? name) : base (IntPtr.Zero, JniHandleOwnership.DoNotTransfer)\n", ctor.Text);
        Assert.Contains("const string __id = \"(Ljava/lang/String;IILkotlin/jvm/internal/DefaultConstructorMarker;)V\";", ctor.Text);
        Assert.Contains("__args [2] = new JniArgumentValue (2);", ctor.Text);
        Assert.Contains("StartCreateInstance (__id, ((object) this).GetType (), __args)", ctor.Text);
        Assert.Contains("FinishCreateInstance (__id, this, __args)", ctor.Text);
        Assert.DoesNotContain("[Register", ctor.Text);
        Assert.DoesNotContain("KeepAlive (this)", ctor.Text);
        Assert.DoesNotContain("KeepAlive (this)", tags[1].Text);
        Assert.DoesNotContain("Obsolete", tags[1].Text);
        // ToString() would hide Java.Lang.Object.ToString
        Assert.Contains("Java.Lang.Object member", r.Skipped["com/x/Greeter#toString(Ljava/lang/String;)Ljava/lang/String;"]);
        Assert.DoesNotContain(r.Overloads, o => o.Text.Contains(" ToString ("));
    }

    [Fact]
    public void Output_is_deterministic_and_keep_rules_name_each_helper()
    {
        var a = DefaultArgsOverloads.Source(Generate().Overloads).text;
        var b = DefaultArgsOverloads.Source(Generate().Overloads).text;
        Assert.Equal(a, b);
        var rules = DefaultArgsOverloads.KeepRules(Generate().Overloads);
        Assert.Equal(
            "# Generated by NativeBinding: Kotlin default-argument helpers called by name from the shortened-form overloads.\n" +
            "-keepclassmembers class com.x.Greeter { <init>(java.lang.String,int,int,kotlin.jvm.internal.DefaultConstructorMarker); }\n" +
            "-keepclassmembers class com.x.Greeter { static java.lang.String greet$default(com.x.Greeter,java.lang.String,int,boolean,int,java.lang.Object); }\n" +
            "-keepclassmembers class com.x.Greeter { static void tags$default(java.util.List,long,int,java.lang.Object); }\n", rules);
    }

    [Fact]
    public void Compile_fallback_skips_a_dropped_form_and_errors_in_the_file_are_recognised()
    {
        var first = Generate();
        var dropped = first.Overloads.First(o => o.Key.EndsWith("#tags(Ljava/util/List;J)V"));
        var r = DefaultArgsOverloads.Generate(DefaultArgsOverloads.Candidates(Census()), DefaultArgsOverloads.Parse(Generated), new Dictionary<string, List<string>>(),
            new HashSet<string> { dropped.Signature });
        Assert.Single(r.Overloads, o => o.Key.EndsWith("#tags(Ljava/util/List;J)V"));
        Assert.Contains("dropped by the compile fallback", r.Skipped["com/x/Greeter#tags(Ljava/util/List;J)V"]);
        Assert.Equal("defaults", AndroidBinding.ErrorKind("Additions/NBDefaults.g.cs", "CS0111"));
        Assert.Equal("defaults", AndroidBinding.ErrorKind(@"C:\b\Additions\NBDefaults.g.cs", "CS0246"));
        var (text, lines) = DefaultArgsOverloads.Source(first.Overloads);
        Assert.Equal(first.Overloads.Count, lines.Count);
        var textLines = text.Split('\n');
        foreach (var (start, end, sig) in lines)
            Assert.StartsWith("namespace ", textLines[start - 1]);
    }

    [Fact]
    public void Facade_shape_defaults_is_on_by_default_and_can_be_switched_off()
    {
        Assert.Contains("defaults", AndroidCommands.Facades(""));
        Assert.DoesNotContain("defaults", AndroidCommands.Facades("companion;suspend;flow"));
        Assert.Equal(new[] { "defaults" }, AndroidCommands.Facades("defaults"));
    }

    [Fact]
    public void Generated_member_without_a_body_or_with_another_shape_is_skipped()
    {
        var census = Census();
        var dir = Path.Combine(Path.GetTempPath(), "nb-defaults-" + Environment.ProcessId);
        Directory.CreateDirectory(dir);
        try
        {
            var src = File.ReadAllText(Path.Combine(Generated, "Com.X.Greeter.cs"))
                .Replace("_members.StaticMethods.InvokeVoidMethod (__id, __args);", "_members.StaticMethods.InvokeVoidMethod (__id, __args);\n\t\t\t\t_members.StaticMethods.InvokeVoidMethod (__id, __args);");
            File.WriteAllText(Path.Combine(dir, "Com.X.Greeter.cs"), src);
            var r = DefaultArgsOverloads.Generate(DefaultArgsOverloads.Candidates(census), DefaultArgsOverloads.Parse(dir), new Dictionary<string, List<string>>());
            Assert.DoesNotContain(r.Overloads, o => o.Key.EndsWith("#tags(Ljava/util/List;J)V"));
            Assert.Contains("unexpected shape", r.Skipped["com/x/Greeter#tags(Ljava/util/List;J)V"]);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void Inner_class_constructors_and_ambiguous_name_arity_matches_get_no_forms()
    {
        var c = Candidates();
        Assert.StartsWith("constructor of an inner class", c["<init>(Lcom/x/Outer;I)V"].Skip);
        Assert.Empty(c["<init>(Lcom/x/Outer;I)V"].Forms);
        Assert.StartsWith("the Kotlin function was matched by JVM name and arity", c["pick(I)V"].Skip);
        // census keys: "name(descriptor" (by signature) and "?name/arity" (fallback)
        Assert.True(DefaultArgsOverloads.FallbackAmbiguous(new[] { "?pick/1", "pick(J)V" }, "pick", 1));
        Assert.False(DefaultArgsOverloads.FallbackAmbiguous(new[] { "?pick/1", "pick(JJ)V", "other(I)V" }, "pick", 1));
        Assert.True(DefaultArgsOverloads.FallbackAmbiguous(new[] { "pick([Ljava/lang/String;)V" }, "pick", 1));
    }

    [Fact]
    public void A_superclass_method_of_the_same_name_and_parameter_count_or_an_unreadable_superclass_removes_the_form()
    {
        var calls = new List<(string, string, int)>();
        var r = DefaultArgsOverloads.Generate(DefaultArgsOverloads.Candidates(Census()), DefaultArgsOverloads.Parse(Generated), new Dictionary<string, List<string>>(), null,
            (owner, name, arity) =>
            {
                calls.Add((owner, name, arity));
                return (name, arity) switch
                {
                    ("greet", 1) => new DefaultArgsOverloads.SuperclassLookup("com/x/Base", null),
                    ("tags", _) => new DefaultArgsOverloads.SuperclassLookup(null, "com/y/Missing"),
                    _ => new DefaultArgsOverloads.SuperclassLookup(null, null),
                };
            });
        Assert.DoesNotContain(r.Overloads, o => o.Key.EndsWith("#greet(Ljava/lang/String;IZ)Ljava/lang/String;"));
        Assert.Contains("a superclass method with the same name and parameter count: com.x.Base.greet/1", r.Skipped["com/x/Greeter#greet(Ljava/lang/String;IZ)Ljava/lang/String;"]);
        Assert.DoesNotContain(r.Overloads, o => o.Key.EndsWith("#tags(Ljava/util/List;J)V"));
        Assert.Contains("the superclass com.y.Missing of com.x.Greeter cannot be read", r.Skipped["com/x/Greeter#tags(Ljava/util/List;J)V"]);
        Assert.Equal(1, r.SuperclassClashForms);
        Assert.Single(r.SuperclassClashMembers);
        Assert.Equal(new[] { "com/x/Greeter" }, r.UnreadableSuperclassClasses);
        // constructors are not inherited: no lookup for them; the constructor form stays
        Assert.DoesNotContain(calls, x => x.Item2 == "<init>");
        Assert.Single(r.Overloads, o => o.Helper == "<init>");
        Assert.Equal(4, JvmClassPath.Arity("(IJ[[Ljava/lang/String;Ljava/util/List;)V"));
    }
}
