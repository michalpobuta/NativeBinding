using System.Text.Json.Nodes;
using NativeBinding.Tool.Android;
using Xunit;

namespace NativeBinding.Tool.Tests;

/// <summary>Facade round of 2026-11-28 (review F1–F9, N1, A1, A2): coroutine runtime semantics, @JvmSynthetic facade,
/// typed Task results, generated-type parsing. Run-time behaviour is proven on the emulator (tests/declared/AndroidChecks).</summary>
public class AndroidFacadeTests
{
    static string Fixture(string name) => Path.Combine(Fixtures.TestDir(), "AndroidFixtures", name);
    static string Golden(string name) => Path.Combine(Fixtures.GoldenDir("Android"), name);

    static void AssertGolden(string name, string actual)
    {
        var path = Golden(name);
        if (Environment.GetEnvironmentVariable("UPDATE_GOLDEN") == "1") { Directory.CreateDirectory(Path.GetDirectoryName(path)!); File.WriteAllText(path, actual); }
        Assert.True(File.Exists(path), $"golden file {path} is missing (UPDATE_GOLDEN=1 creates it)");
        Assert.Equal(File.ReadAllText(path), actual);
    }

    [Theory]
    [InlineData("Coil_CoilNetworkOkhttp", "nativebinding.coil.coilnetworkokhttp")]
    [InlineData("Switch", "nativebinding.nbswitch")]
    [InlineData("Sdk_2", "nativebinding.sdk.nb2")]
    [InlineData("Lib_class_x", "nativebinding.lib.nbclass.x")]
    public void Helper_package_segments_are_valid_java_identifiers(string id, string pkg) => Assert.Equal(pkg, CoroutineFacade.JavaPackage(id));

    [Fact]
    public void Cancellation_completes_the_task_only_from_kotlin()
    {
        var cs = CoroutineFacade.CSharpRuntime("Lib", kotlinx: true, flow: false);
        // no TrySetCanceled in the registration: only Completion.OnError (Kotlin resumed with a CancellationException)
        Assert.DoesNotContain("TrySetCanceled (cancellationToken); call.Cancel", cs);
        Assert.Contains("if (cancellation && token.IsCancellationRequested) tcs.TrySetCanceled (token);", cs);
        // the Kotlin cancellation runs on a pool thread, not on the thread that cancels the token
        Assert.Contains("ThreadPool.UnsafeQueueUserWorkItem", cs);
        // a token cancelled before (or while registering) does not start Kotlin
        Assert.True(cs.IndexOf("if (cancellationToken.IsCancellationRequested) return Task.FromCanceled", StringComparison.Ordinal) < cs.IndexOf("invoke (call)", StringComparison.Ordinal));
        Assert.Contains("catch (Exception e) { tcs.TrySetException (e); }", cs);   // F5: any exception of the bound call
        Assert.DoesNotContain("NBFlowExtensions", cs);
        var plain = CoroutineFacade.CSharpRuntime("Plain", kotlinx: false, flow: false);
        Assert.DoesNotContain("UnsafeRegister", plain);
        Assert.Contains("Without kotlinx.coroutines a running call cannot be cancelled", plain);
    }

    [Fact]
    public void Java_helper_has_a_dispatcher_and_reads_flows_through_a_channel()
    {
        var j = CoroutineFacade.JavaHelper("Lib", kotlinx: true);
        Assert.Contains("this.context = dispatched ? job.plus(forCallingThread()) : job;", j);
        Assert.Contains("Looper.myLooper() == m ? mainImmediate() : Dispatchers.getDefault()", j);
        Assert.Contains("FlowKt.produceIn(FlowKt.buffer(f, capacity, BufferOverflow.SUSPEND)", j);
        Assert.Contains("callback.onError(t, t instanceof CancellationException);", j);
        var plain = CoroutineFacade.JavaHelper("Plain", kotlinx: false);
        Assert.DoesNotContain("import kotlinx", plain);
        Assert.DoesNotContain("android.os", plain);
        var cs = CoroutineFacade.CSharpRuntime("Lib", kotlinx: true, flow: true);
        Assert.Contains("AsAsyncEnumerable (this Xamarin.KotlinX.Coroutines.Flow.IFlow flow, int bufferCapacity", cs);
        Assert.Contains("finally { reader.Cancel (); }", cs);
    }

    static JsonObject SyntheticCensus() => JsonNode.Parse("""
        {"classes": [
          {"name": "com.x.ExtensionsKt", "jvm": "com/x/ExtensionsKt", "kotlin": "file-facade", "tags": [], "interfaces": [], "members": [
            {"path": "com.x.ExtensionsKt.awaitThing(com.x.Api,kotlin.coroutines.Continuation)", "kind": "method", "jvm": "awaitThing(Lcom/x/Api;Lkotlin/coroutines/Continuation;)Ljava/lang/Object;", "kotlinReturn": "com/x/Thing", "tags": ["jvm-synthetic", "kotlin-function", "static", "suspend", "top-level"], "disposition": "needs-facade"},
            {"path": "com.x.ExtensionsKt.count(com.x.Api,int)", "kind": "method", "jvm": "count(Lcom/x/Api;I)I", "tags": ["jvm-synthetic", "kotlin-function", "static"], "disposition": "needs-facade"},
            {"path": "com.x.ExtensionsKt.visible()", "kind": "method", "jvm": "visible()V", "tags": ["kotlin-function", "static"], "disposition": "as-is"}
          ]},
          {"name": "com.x.Api", "jvm": "com/x/Api", "kotlin": "class", "tags": [], "interfaces": [], "members": [
            {"path": "com.x.Api.refresh(java.lang.String[],kotlin.coroutines.Continuation)", "kind": "method", "jvm": "refresh([Ljava/lang/String;Lkotlin/coroutines/Continuation;)Ljava/lang/Object;", "kotlinReturn": "kotlin/Unit", "tags": ["jvm-synthetic", "kotlin-function", "suspend"], "disposition": "needs-facade"}
          ]},
          {"name": "com.x.Api.Companion", "jvm": "com/x/Api$Companion", "kotlin": "companion", "tags": [], "interfaces": [], "members": [
            {"path": "com.x.Api.Companion.hidden()", "kind": "method", "jvm": "hidden()V", "tags": ["jvm-synthetic", "kotlin-function"], "disposition": "needs-facade"}
          ]}
        ]}
        """)!.AsObject();

    [Fact]
    public void Jvm_synthetic_members_get_a_reflection_facade_and_keep_rules()
    {
        var census = SyntheticCensus();
        var f = SyntheticFacade.Generate(census, new HashSet<string>());
        Assert.Equal(new[] { "com/x/ApiSynthetic.java", "com/x/ExtensionsKtSynthetic.java" }, f.Select(x => x.FileName).ToArray());
        var ext = f[1];
        AssertGolden("ExtensionsKtSynthetic.java", ext.Source);
        Assert.Equal(new[] { "awaitThing", "count" }, ext.Methods.Select(m => m.Name).ToArray());
        // each method's line holds its declaration (the fallback drops exactly that method)
        var lines = ext.Source.Split('\n');
        Assert.All(ext.Methods, m => Assert.Contains($" {m.Name}(", lines[m.Line - 1]));
        // an instance member takes the receiver first; the companion's member is left out (its instance is unreachable)
        var api = f[0];
        Assert.Equal("(Lcom/x/Api;[Ljava/lang/String;Lkotlin/coroutines/Continuation;)Ljava/lang/Object;", api.Methods.Single().FacadeDescriptor);
        Assert.Contains("nbFind(com.x.Api.class, \"refresh\", java.lang.String[].class, kotlin.coroutines.Continuation.class)", api.Source);
        Assert.DoesNotContain(" hidden(", string.Concat(f.Select(x => x.Source)));
        AssertGolden("synthetic-keep.pro", SyntheticFacade.KeepRules(f));
        // a dropped member is left out; generation is deterministic
        Assert.Equal(ext.Source, SyntheticFacade.Generate(census, new HashSet<string>())[1].Source);
        var without = SyntheticFacade.Generate(census, new HashSet<string> { "com/x/ExtensionsKt#count(Lcom/x/Api;I)I" });
        Assert.DoesNotContain(" count(", without[1].Source);
        // the companion facade never calls a synthetic member directly (javac cannot)
        Assert.Empty(CompanionFacade.Generate(census, new HashSet<string>()));
    }

    [Fact]
    public void Synthetic_suspend_members_get_async_wrappers_on_their_own_type()
    {
        var members = new List<CoroutineFacade.GeneratedMember>
        {
            new("com/x/ExtensionsKtSynthetic", "awaitThing", "(Lcom/x/Api;Lkotlin/coroutines/Continuation;)Ljava/lang/Object;", "Com.X", new List<(string, string)> { ("class", "ExtensionsKtSynthetic") },
                "public static unsafe global::Java.Lang.Object? AwaitThing (global::Com.X.Api? p0, global::Kotlin.Coroutines.IContinuation? p1)"),
            new("com/x/ExtensionsKtSynthetic", "count", "(Lcom/x/Api;I)I", "Com.X", new List<(string, string)> { ("class", "ExtensionsKtSynthetic") },
                "public static unsafe int Count (global::Com.X.Api? p0, int p1)"),
            new("com/x/ApiSynthetic", "refresh", "(Lcom/x/Api;[Ljava/lang/String;Lkotlin/coroutines/Continuation;)Ljava/lang/Object;", "Com.X", new List<(string, string)> { ("class", "ApiSynthetic") },
                "public static unsafe global::Java.Lang.Object? Refresh (global::Com.X.Api? p0, string[]? p1, global::Kotlin.Coroutines.IContinuation? p2)"),
        };
        var types = new Dictionary<string, CoroutineFacade.BoundType>
        {
            ["com/x/ExtensionsKt"] = new("Com.X.ExtensionsKt", "class", true, "Com.X", new List<(string, string)> { ("class", "ExtensionsKt") }),
            ["com/x/Api"] = new("Com.X.Api", "class", true, "Com.X", new List<(string, string)> { ("class", "Api") }),
            ["com/x/Thing"] = new("Com.X.Thing", "class", true, "Com.X", new List<(string, string)> { ("class", "Thing") }),
        };
        var suspend = new Dictionary<string, string?>
        {
            ["com/x/ExtensionsKtSynthetic#awaitThing(Lcom/x/Api;Lkotlin/coroutines/Continuation;)Ljava/lang/Object;"] = "com/x/Thing",
            ["com/x/ApiSynthetic#refresh(Lcom/x/Api;[Ljava/lang/String;Lkotlin/coroutines/Continuation;)Ljava/lang/Object;"] = "kotlin/Unit",
        };
        var redirects = new Dictionary<string, CoroutineFacade.Redirect>
        {
            ["com/x/ExtensionsKtSynthetic#awaitThing(Lcom/x/Api;Lkotlin/coroutines/Continuation;)Ljava/lang/Object;"] = new("com/x/ExtensionsKt#awaitThing(Lcom/x/Api;Lkotlin/coroutines/Continuation;)Ljava/lang/Object;", "com/x/ExtensionsKt", false, true),
            ["com/x/ExtensionsKtSynthetic#count(Lcom/x/Api;I)I"] = new("com/x/ExtensionsKt#count(Lcom/x/Api;I)I", "com/x/ExtensionsKt", false, false),
            ["com/x/ApiSynthetic#refresh(Lcom/x/Api;[Ljava/lang/String;Lkotlin/coroutines/Continuation;)Ljava/lang/Object;"] = new("com/x/Api#refresh([Ljava/lang/String;Lkotlin/coroutines/Continuation;)Ljava/lang/Object;", "com/x/Api", true, true),
        };
        var w = CoroutineFacade.Wrappers("Lib", members, suspend, new HashSet<string>(), types, redirects);
        Assert.Equal(3, w.Count);
        var a = w.Single(x => x.Member == "awaitThing");
        Assert.Equal("com/x/ExtensionsKt#awaitThing(Lcom/x/Api;Lkotlin/coroutines/Continuation;)Ljava/lang/Object;", a.Key);
        Assert.Contains("partial class ExtensionsKt {", a.Text);
        Assert.Contains("public static global::System.Threading.Tasks.Task<global::Com.X.Thing> AwaitThingAsync (global::Com.X.Api? p0, global::System.Threading.CancellationToken cancellationToken = default)", a.Text);
        Assert.Contains("global::Com.X.ExtensionsKtSynthetic.AwaitThing (p0, __c)", a.Text);
        Assert.Null(a.Note);
        var r = w.Single(x => x.Member == "refresh");
        Assert.Contains("public global::System.Threading.Tasks.Task RefreshAsync (string[]? p1, global::System.Threading.CancellationToken cancellationToken = default)", r.Text);
        Assert.Contains("global::Com.X.ApiSynthetic.Refresh (this, p1, __c)", r.Text);
        var c = w.Single(x => x.Member == "count");
        Assert.False(c.Suspend);
        Assert.Contains("public static int Count (global::Com.X.Api? p0, int p1)", c.Text);
        Assert.Contains("=> global::Com.X.ExtensionsKtSynthetic.Count (p0, p1);", c.Text);
        AssertGolden("NBSynthetic.g.cs", string.Concat(w.Select(x => x.Text)));
    }

    [Fact]
    public void Result_types_come_from_the_binding_and_its_references()
    {
        var types = new Dictionary<string, CoroutineFacade.BoundType>
        {
            ["java/util/Locale"] = new("Java.Util.Locale", "class", false),
            ["coil3/request/ImageResult"] = new("Coil3.Request.IImageResult", "interface", true, "Coil3.Request", new List<(string, string)> { ("interface", "IImageResult") }),
            ["java/lang/CharSequence"] = new("Java.Lang.ICharSequence", "interface", false),
        };
        Assert.Equal("global::Java.Util.Locale", CoroutineFacade.ResultShape("java/util/Locale", types, "Lib").type);
        // the metadata reader gives class names with a trailing ';'
        Assert.Equal("global::Java.Util.Locale?", CoroutineFacade.ResultShape("java/util/Locale;?", types, "Lib").type);
        Assert.Equal("the Kotlin result type is a type parameter", CoroutineFacade.ResultShape("*", types, "Lib").note);
        var img = CoroutineFacade.ResultShape("coil3/request/ImageResult?", types, "Lib");
        Assert.Equal("global::Coil3.Request.IImageResult?", img.type);
        Assert.Equal("global::Lib.NBCoroutines.Cast<global::Coil3.Request.IImageResult> (__r)", img.call);
        Assert.Equal("global::Java.Lang.ICharSequence", CoroutineFacade.ResultShape("kotlin/CharSequence", types, "Lib").type);
        Assert.Equal("short?", CoroutineFacade.ResultShape("kotlin/Short?", types, "Lib").type);
        var list = CoroutineFacade.ResultShape("kotlin/collections/List", types, "Lib");
        Assert.Equal("global::Java.Lang.Object?", list.type);
        Assert.Contains("kotlin/collections/List has no rule", list.note);
        Assert.Contains("com.x.Missing has no C# type", CoroutineFacade.ResultShape("com/x/Missing", types, "Lib").note);
    }

    [Fact]
    public void Property_only_types_are_generated_types_and_getters_are_not_members()
    {
        var dir = Path.Combine(Path.GetTempPath(), "nb-facade-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            File.WriteAllText(Path.Combine(dir, "Coil3.Request.IImageResult.cs"), """
                namespace Coil3.Request {

                	[Register ("coil3/request/ImageResult", "", "Coil3.Request.IImageResultInvoker")]
                	public partial interface IImageResult : IJavaObject, IJavaPeerable {
                		global::Coil3.Request.ImageRequest Request {
                			// Metadata.xml XPath method reference: path="/api/package[@name='coil3.request']/interface[@name='ImageResult']/method[@name='getRequest' and count(parameter)=0]"
                			[Register ("getRequest", "()Lcoil3/request/ImageRequest;", "GetGetRequestHandler:Coil3.Request.IImageResultInvoker, Coil")]
                			get;
                		}

                	}

                	[global::Android.Runtime.Register ("coil3/request/ImageResult", DoNotGenerateAcw=true)]
                	internal partial class IImageResultInvoker : global::Java.Lang.Object, IImageResult {
                		public unsafe global::Coil3.Request.ImageRequest Request {
                			[Register ("getRequest", "()Lcoil3/request/ImageRequest;", "GetGetRequestHandler")]
                			get { return null!; }
                		}
                		public void Other () { }
                	}
                }
                """);
            var types = CoroutineFacade.GeneratedTypes(dir);
            var t = Assert.Single(types);
            Assert.Equal("coil3/request/ImageResult", t.Key);
            Assert.Equal("Coil3.Request.IImageResult", t.Value.FullName);
            Assert.Equal("interface", t.Value.Kind);
            Assert.Empty(CoroutineFacade.GeneratedMembers(dir));   // the getter is not attributed to Other ()
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void Compile_references_are_read_from_the_csc_command_line()
    {
        var log = Path.GetTempFileName();
        try
        {
            File.WriteAllText(log, "  /usr/local/share/dotnet/dotnet exec \"/x/csc.dll\" /noconfig /reference:/p/Mono.Android.dll /reference:\"/p q/Xamarin.Kotlin.StdLib.dll\" /out:obj/X.dll\nother line /reference:/p/not-a-dll.txt\n");
            Assert.Equal(new[] { "/p q/Xamarin.Kotlin.StdLib.dll", "/p/Mono.Android.dll" }, AndroidBinding.CompileReferences(log));
            Assert.Empty(AndroidBinding.CompileReferences(null));
        }
        finally { File.Delete(log); }
    }

    [Fact]
    public void Registered_types_of_mono_android_include_java_util_locale()
    {
        var packs = Path.Combine(Path.GetDirectoryName(AndroidHost.DefaultDotnet())!, "packs");
        var mono = Directory.Exists(packs) ? Directory.GetFiles(packs, "Mono.Android.dll", SearchOption.AllDirectories).Where(f => f.Contains("Microsoft.Android.Ref", StringComparison.Ordinal)).OrderBy(f => f, StringComparer.Ordinal).LastOrDefault() : null;
        Assert.True(mono != null, $"no Mono.Android.dll of an installed Android ref pack under {packs}");
        var t = RegisterDump.Types(new[] { mono! });
        Assert.Equal(("Java.Util.Locale", "class"), t["java/util/Locale"]);
        Assert.Equal("interface", t["java/lang/CharSequence"].kind);
        Assert.Equal("interface", t["java/lang/Runnable"].kind);   // the interface, not a class registered under that name
    }

    [Fact]
    public void Companion_facade_methods_know_their_line()
    {
        var census = JsonNode.Parse(File.ReadAllText(Fixture("greeter-census.json")))!.AsObject();
        var r = CompanionFacade.Generate(census, new HashSet<string>()).Single();
        var lines = r.Source.Split('\n');
        Assert.All(r.Methods, m => Assert.Contains($"public static ", lines[m.Line - 1]));
        Assert.All(r.Methods, m => Assert.Contains($" {m.Name}(", lines[m.Line - 1]));
    }
}
