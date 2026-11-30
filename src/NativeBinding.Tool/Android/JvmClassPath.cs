using System.IO.Compression;
using Xamarin.Android.Tools.Bytecode;

namespace NativeBinding.Tool.Android;

/// <summary>
/// Class files by JVM name from a list of .jar/.aar archives (an .aar's classes.jar and libs/*.jar) and android.jar, read
/// lazily with the Bytecode reader; the first archive that has a class wins (the order is fixed by the caller). Used by
/// the shortened-form rule that looks for superclass methods of the same name and parameter count
/// (<see cref="DefaultArgsOverloads"/>). Downloaded archives are read as data only.
/// </summary>
public sealed class JvmClassPath : IDisposable
{
    readonly Dictionary<string, ZipArchiveEntry> entries = new(StringComparer.Ordinal);
    readonly List<IDisposable> open = new();
    readonly Dictionary<string, (string? super, HashSet<string> methods)?> cache = new(StringComparer.Ordinal);

    public JvmClassPath(IEnumerable<string> archives)
    {
        Log.OnLog = (level, verbosity, message, a) => { };
        foreach (var path in archives)
        {
            if (!File.Exists(path)) continue;
            try
            {
                var fs = File.OpenRead(path);
                var zip = new ZipArchive(fs, ZipArchiveMode.Read);
                open.Add(zip); open.Add(fs);
                if (path.EndsWith(".aar", StringComparison.OrdinalIgnoreCase))
                {
                    foreach (var e in zip.Entries.Where(e => e.FullName == "classes.jar" || (e.FullName.StartsWith("libs/", StringComparison.Ordinal) && e.FullName.EndsWith(".jar", StringComparison.Ordinal)))
                                                 .OrderBy(e => e.FullName, StringComparer.Ordinal))
                    {
                        var ms = new MemoryStream();
                        using (var s = e.Open()) s.CopyTo(ms);
                        ms.Position = 0;
                        var inner = new ZipArchive(ms, ZipArchiveMode.Read);
                        open.Add(inner);
                        Index(inner);
                    }
                }
                else Index(zip);
            }
            catch (InvalidDataException) { }
        }
    }

    void Index(ZipArchive zip)
    {
        foreach (var e in zip.Entries)
        {
            if (!e.FullName.EndsWith(".class", StringComparison.Ordinal) || e.FullName.StartsWith("META-INF/", StringComparison.Ordinal)) continue;
            entries.TryAdd(e.FullName[..^6], e);
        }
    }

    /// <summary>The superclass (null for java/lang/Object) and the public or protected, non-synthetic, non-bridge methods
    /// ("name/parameter count") a class declares; null when the class is not on the class path or cannot be read.</summary>
    public (string? super, HashSet<string> methods)? Get(string jvmName)
    {
        if (cache.TryGetValue(jvmName, out var hit)) return hit;
        (string?, HashSet<string>)? res = null;
        if (entries.TryGetValue(jvmName, out var e))
        {
            try
            {
                var ms = new MemoryStream();
                using (var s = e.Open()) s.CopyTo(ms);
                ms.Position = 0;
                var c = new ClassFile(ms);
                var methods = new HashSet<string>(StringComparer.Ordinal);
                foreach (var m in c.Methods)
                {
                    if ((m.AccessFlags & (MethodAccessFlags.Public | MethodAccessFlags.Protected)) == 0) continue;
                    if ((m.AccessFlags & (MethodAccessFlags.Synthetic | MethodAccessFlags.Bridge)) != 0) continue;
                    if (m.Name is "<init>" or "<clinit>") continue;
                    methods.Add(m.Name + "/" + Arity(m.Descriptor));
                }
                res = (c.SuperClass?.Name.Value, methods);
            }
            catch (Exception) { res = null; }
        }
        cache[jvmName] = res;
        return res;
    }

    internal static int Arity(string desc)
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

    /// <summary>The superclass chain of a class whose direct superclass is <paramref name="super"/>: the first superclass that
    /// declares a public or protected method <paramref name="name"/> with <paramref name="arity"/> parameters, or the first
    /// superclass that cannot be read.</summary>
    public DefaultArgsOverloads.SuperclassLookup Lookup(string? super, string name, int arity)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (var cur = super; cur != null && seen.Add(cur);)
        {
            var info = Get(cur);
            if (info == null) return new DefaultArgsOverloads.SuperclassLookup(null, cur);
            if (info.Value.methods.Contains(name + "/" + arity)) return new DefaultArgsOverloads.SuperclassLookup(cur, null);
            cur = info.Value.super;
        }
        return new DefaultArgsOverloads.SuperclassLookup(null, null);
    }

    public void Dispose()
    {
        foreach (var d in open.AsEnumerable().Reverse()) d.Dispose();
        open.Clear();
    }
}
