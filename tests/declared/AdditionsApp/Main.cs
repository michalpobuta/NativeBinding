// KeychainAccess declared with SwiftAdditions (AdditionsApp.csproj): the checks call the library through its binding and
// the additions through the same binding (KeychainAccessAdditionsGlobals, KeychainEntry), passing the library's own C#
// types (Keychain, ItemClass) into the additions, and the members of the additions' extension of Keychain as members of
// the C# type Keychain.
using Foundation;
using KeychainAccessBinding;
using UIKit;

UIApplication.Main(args, null, typeof(AppDelegate));

[Register("AppDelegate")]
public class AppDelegate : UIApplicationDelegate, ISceneApp
{
    public override UIWindow? Window { get; set; }

    public override bool FinishedLaunching(UIApplication app, NSDictionary? options) => true;

    public void SceneConnected(UIWindowScene scene)
    {
        var root = new UIViewController();
        root.View!.BackgroundColor = UIColor.SystemBackground;
        Window = new UIWindow(scene) { RootViewController = root };
        Window.MakeKeyAndVisible();
        try
        {
            Check.Log("runtime=" + Check.Runtime());
            Run();
        }
        catch (Exception e) { Check.Crash(e); }
        Check.Done();
    }

    static void Run()
    {
        const string service = "dev.nbexp.additionsapp.test";
        var key = "nbtest-" + Guid.NewGuid().ToString("N")[..8];
        var keychain = Keychain.CreateWithService(service);
        var stored = keychain.Set("v1", key, true, out var err);
        Check.That("library: set succeeds", stored && err == null, err == null ? "" : $"error={err.Domain}/{err.Code}");

        // Keychain.allKeys(_:) is not bound (tuple); the addition returns structs
        var entries = KeychainAccessAdditionsGlobals.KeychainEntries(ItemClass.GenericPassword);
        var mine = entries.Where(e => e.Service == service && e.Key == key).ToList();
        Check.That("additions: tuple result as structs (Keychain.allKeys(_:) through KeychainEntry[])", mine.Count == 1,
            $"entries={entries.Length} matching={mine.Count}");
        Check.That("additions: the struct is the additions' C# type", entries.GetType() == typeof(KeychainEntry[]), entries.GetType().FullName ?? "");

        // Keychain.allItems() is not bound (nested collection); the addition takes the library's Keychain object
        var count = KeychainAccessAdditionsGlobals.KeychainItemCount(keychain);
        Check.That("additions: library object passed in (Keychain from the library's binding), nested collection counted", count >= 1, $"count={count}");

        // members of an extension of the library's Keychain (KeychainExtension.swift), called on the library's C# type
        var shared = Keychain.Shared(service);
        Check.That("additions extension: a static member on the library's type returns the library's type (Keychain.Shared)",
            shared != null && shared.GetType() == typeof(Keychain) && shared.Service == service, shared == null ? "null" : $"type={shared.GetType().FullName} service={shared.Service}");
        var own = keychain.AllEntries();
        Check.That("additions extension: an instance method on the library object (keychain.AllEntries) sees the stored key",
            own.Count(e => e.Service == service && e.Key == key) == 1 && own.GetType() == typeof(KeychainEntry[]), $"entries={own.Length}");
        Check.That("additions extension: a property on the library object (keychain.EntryCount)", keychain.EntryCount >= 1 && keychain.EntryCount == own.Length,
            $"count={keychain.EntryCount} entries={own.Length}");
        Check.That("additions extension: the library's type as a parameter (keychain.SameService(shared))",
            shared != null && keychain.SameService(shared) && !keychain.SameService(Keychain.CreateWithService(service + ".other")), "");
        Check.That("additions extension: the members are the C# type's own (no helper class)",
            typeof(Keychain).GetMethod("AllEntries") != null && typeof(Keychain).GetProperty("EntryCount") != null && typeof(Keychain).GetMethod("Shared") != null, "");

        var removed = keychain.Remove(key, out err);
        var after = KeychainAccessAdditionsGlobals.KeychainEntries(ItemClass.GenericPassword).Count(e => e.Service == service && e.Key == key);
        Check.That("additions: the removed key is gone from the addition's view", removed && after == 0, $"removed={removed} after={after}");
        Probe.Run();
    }
}

/// <summary>Replaced by scripts/verify.py when it edits the additions (a regenerated binding with a new Swift function).</summary>
static partial class Probe
{
    static partial void Edited();
    public static void Run() => Edited();
}
