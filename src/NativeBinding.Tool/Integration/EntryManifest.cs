using System.Security.Cryptography;

namespace NativeBinding.Tool.Integration;

/// <summary>
/// files.txt of a cache entry (review B1): one line "sha256 size relative-path" for every file under lib/ (binding
/// assemblies, their .resources.zip with the frameworks, anything else the app consumes). A hit requires every listed
/// file with its size and hash; the default cache location is purgeable, and an entry with a missing framework used to
/// count as complete (the app built and dyld failed at launch). Hashing is cheap next to a build: SHA-256 runs at about
/// 2 GB/s here, and the largest entry (RevenueCat) holds about 60 MB.
/// </summary>
public static class EntryManifest
{
    public const string FileName = "files.txt";

    /// <summary>Folders whose every file is listed: what the app consumes (assemblies and frameworks, resource bundles).</summary>
    static readonly string[] Listed = { "lib", "app-resources" };

    public static string Create(string entryDir)
    {
        var lines = Listed.Select(d => Path.Combine(entryDir, d)).Where(Directory.Exists)
            .SelectMany(d => Directory.GetFiles(d, "*", SearchOption.AllDirectories))
            .Select(f => (rel: Path.GetRelativePath(entryDir, f).Replace('\\', '/'), full: f))
            .OrderBy(x => x.rel, StringComparer.Ordinal)
            .Select(x => $"{HashFile(x.full)} {new FileInfo(x.full).Length} {x.rel}\n");
        return string.Concat(lines);
    }

    public static void Write(string entryDir) => File.WriteAllText(Path.Combine(entryDir, FileName), Create(entryDir));

    /// <summary>Null when every listed file is present and intact, else the first problem found.</summary>
    public static string? Verify(string entryDir, IEnumerable<string> required)
    {
        var mf = Path.Combine(entryDir, FileName);
        if (!File.Exists(mf)) return "no " + FileName;
        var listed = new HashSet<string>(StringComparer.Ordinal);
        foreach (var line in File.ReadAllLines(mf).Where(l => l.Length > 0))
        {
            var parts = line.Split(' ', 3);
            if (parts.Length != 3 || !long.TryParse(parts[1], out var size)) return "unreadable " + FileName;
            listed.Add(parts[2]);
            var f = Path.Combine(entryDir, parts[2]);
            if (!File.Exists(f)) return "missing " + parts[2];
            if (new FileInfo(f).Length != size) return "size changed: " + parts[2];
            if (HashFile(f) != parts[0]) return "content changed: " + parts[2];
        }
        foreach (var r in required)
            if (!listed.Contains(r)) return "not in " + FileName + ": " + r;
        return null;
    }

    static string HashFile(string f)
    {
        using var s = File.OpenRead(f);
        return Convert.ToHexString(SHA256.HashData(s)).ToLowerInvariant();
    }
}
