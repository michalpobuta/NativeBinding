using System.Runtime.InteropServices;

/// <summary>Every runtime check prints one machine-readable line; scripts/run_app.py collects them.</summary>
static class Check
{
    [DllImport("/usr/lib/libSystem.dylib")] static extern void exit(int code);
    static int pass, fail;

    public static void Log(string s) => Console.WriteLine("NBTEST " + s);

    public static void That(string name, bool ok, string detail = "")
    {
        if (ok) pass++; else fail++;
        Log($"CHECK {name} {(ok ? "PASS" : "FAIL")} {detail}".TrimEnd());
    }

    public static void Equal<T>(string name, T expected, T actual) =>
        That(name, EqualityComparer<T>.Default.Equals(expected, actual), $"expected={expected} actual={actual}");

    public static void Done()
    {
        Log($"DONE pass={pass} fail={fail}");
        exit(fail == 0 ? 0 : 1);
    }

    public static void Crash(Exception e)
    {
        Log("FAIL exception " + e.ToString().Replace('\n', ' '));
        exit(1);
    }

    // Mono.RuntimeStructs exists only in Mono's System.Private.CoreLib (the test dotnet/runtime itself uses); the
    // Mono.Runtime type this line used to look for does not exist in .NET 5+ Mono either, so it always printed False
    public static string Runtime() =>
        RuntimeInformation.FrameworkDescription + " mono=" + (Type.GetType("Mono.RuntimeStructs") != null);
}
