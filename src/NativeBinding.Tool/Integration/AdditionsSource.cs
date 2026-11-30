using System.Security.Cryptography;
using System.Text;

namespace NativeBinding.Tool.Integration;

/// <summary>
/// User additions (item metadata <c>SwiftAdditions</c> on iOS, <c>JavaAdditions</c> on Android): a directory of source files
/// the developer wrote next to the app, compiled together with the declared library and bound with the same rules
/// (docs/design-notes.md, "User additions"). This class is the part both platforms share: which files belong to the
/// additions, in which order, and the content hash that goes into the binding's cache key.
/// <list type="bullet">
/// <item>Files: every file with the extension (".swift" or ".java") below the directory, recursively; directories named
/// <c>.build</c>, <c>.swiftpm</c>, <c>.git</c> and other hidden directories are not searched, hidden files are not taken.
/// A symbolic link (file or directory) is refused: what is compiled must be what is hashed.</item>
/// <item>Order: ordinal order of the relative path with '/' separators, so the enumeration order of the file system never
/// changes the hash or the copy.</item>
/// <item>Hash: SHA-256 over "relative path\0" + SHA-256(bytes) + "\n" per file: a renamed, moved, added, removed or edited
/// file changes it; the location of the directory does not.</item>
/// </list>
/// </summary>
public sealed class AdditionsSource
{
    /// <summary>The directory as the user wrote it (for messages and report.json; not part of any key).</summary>
    public required string Declared { get; init; }
    /// <summary>The absolute directory.</summary>
    public required string Directory { get; init; }
    /// <summary>(relative path with '/', absolute path), ordinal order of the relative path.</summary>
    public required IReadOnlyList<(string rel, string full)> Files { get; init; }
    public required string Hash { get; init; }

    static readonly HashSet<string> SkipDirs = new(StringComparer.Ordinal) { ".build", ".swiftpm", ".git" };

    /// <summary>
    /// Reads the additions directory. <paramref name="declared"/> is the metadata value (relative to
    /// <paramref name="projectDir"/> unless rooted), <paramref name="extension"/> ".swift" or ".java", <paramref name="what"/> the
    /// metadata name for messages. Null and <paramref name="error"/> when the directory is missing, not a directory, cannot
    /// be read, contains a symbolic link, or holds no file with the extension.
    /// </summary>
    public static AdditionsSource? Read(string declared, string projectDir, string extension, string what, out string? error)
    {
        error = null;
        var dir = Path.GetFullPath(Path.IsPathRooted(declared) ? declared : Path.Combine(projectDir, declared));
        if (File.Exists(dir)) { error = $"{what} '{declared}' is a file; it must be a directory with {extension} files ({dir})"; return null; }
        if (!System.IO.Directory.Exists(dir)) { error = $"{what} '{declared}': the directory {dir} does not exist"; return null; }
        var files = new List<(string rel, string full)>();
        try
        {
            if (new DirectoryInfo(dir).LinkTarget != null) { error = $"{what} '{declared}' is a symbolic link; name the directory itself"; return null; }
            if (Walk(dir, "", extension, files) is { } link) { error = $"{what} '{declared}': {link} is a symbolic link; additions must be plain files and directories"; return null; }
        }
        catch (Exception e) when (e is UnauthorizedAccessException or IOException)
        {
            error = $"{what} '{declared}': the directory {dir} cannot be read ({e.Message})";
            return null;
        }
        if (files.Count == 0) { error = $"{what} '{declared}': no {extension} file in {dir}"; return null; }
        files.Sort((a, b) => string.CompareOrdinal(a.rel, b.rel));
        string hash;
        try { hash = HashOf(files.Select(f => (f.rel, File.ReadAllBytes(f.full)))); }
        catch (Exception e) when (e is UnauthorizedAccessException or IOException)
        {
            error = $"{what} '{declared}': a file cannot be read ({e.Message})";
            return null;
        }
        return new AdditionsSource { Declared = declared, Directory = dir, Files = files, Hash = hash };
    }

    /// <summary>The content hash of (relative path, bytes) pairs, independent of the order they are given in.</summary>
    public static string HashOf(IEnumerable<(string rel, byte[] bytes)> files)
    {
        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (var (rel, bytes) in files.OrderBy(f => f.rel, StringComparer.Ordinal))
        {
            sha.AppendData(Encoding.UTF8.GetBytes(rel + "\0"));
            sha.AppendData(SHA256.HashData(bytes));
            sha.AppendData("\n"u8);
        }
        return Convert.ToHexString(sha.GetHashAndReset()).ToLowerInvariant();
    }

    /// <summary>Copies the files to <paramref name="destination"/> with their relative paths (the directory is emptied first).</summary>
    public void CopyTo(string destination)
    {
        if (System.IO.Directory.Exists(destination)) System.IO.Directory.Delete(destination, true);
        System.IO.Directory.CreateDirectory(destination);
        foreach (var (rel, full) in Files)
        {
            var dst = Path.Combine(destination, rel.Replace('/', Path.DirectorySeparatorChar));
            System.IO.Directory.CreateDirectory(Path.GetDirectoryName(dst)!);
            File.Copy(full, dst, true);
        }
    }

    /// <summary>The relative path as the user knows it: "&lt;declared directory&gt;/&lt;rel&gt;" with '/'.</summary>
    public string UserPath(string rel) => Declared.TrimEnd('/', '\\').Replace('\\', '/') + "/" + rel;

    /// <summary>Collects the files; returns the relative path of a symbolic link found, else null.</summary>
    static string? Walk(string dir, string rel, string extension, List<(string, string)> files)
    {
        foreach (var f in System.IO.Directory.GetFiles(dir))
        {
            var n = Path.GetFileName(f);
            if (n.StartsWith('.') || !n.EndsWith(extension, StringComparison.Ordinal)) continue;
            if (new FileInfo(f).LinkTarget != null) return rel + n;
            files.Add((rel + n, f));
        }
        foreach (var d in System.IO.Directory.GetDirectories(dir))
        {
            var n = Path.GetFileName(d);
            if (n.StartsWith('.') || SkipDirs.Contains(n)) continue;
            if (new DirectoryInfo(d).LinkTarget != null) return rel + n + "/";
            if (Walk(d, rel + n + "/", extension, files) is { } link) return link;
        }
        return null;
    }
}
