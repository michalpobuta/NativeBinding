namespace NativeBinding.Tool.Android;

/// <summary>A consumer rule file whose structure nbtool cannot follow (NB2020): it is not bundled, because an include
/// could stay in it or a keep rule could be lost.</summary>
public sealed class ConsumerRulesException(int line, string reason) : Exception($"line {line}: {reason}")
{
    public int Line { get; } = line;
    public string Reason { get; } = reason;
}

/// <summary>
/// Reads a ProGuard/R8 rule file as R8's parser does (com.android.tools.r8.shaking.ProguardConfigurationParser): a
/// stream of options over the whole file, whitespace and line breaks irrelevant, <c>#</c> at a token boundary starting a
/// comment to the end of the line. <c>@file</c> is an include (short for <c>-include file</c>) only where an option is
/// expected: at the start of the file or after a complete option. In a class specification (<c>-keep*</c>, <c>-if</c>,
/// <c>-assume*</c>, …) <c>@name</c> before the class keyword, after <c>extends</c>/<c>implements</c> and anywhere inside
/// the <c>{ … }</c> member block is an annotation type. What the rules of a bundled archive may not do is found by
/// position and removed token by token (<see cref="Removal"/>); a file whose structure cannot be followed is a
/// <see cref="ConsumerRulesException"/>.
/// </summary>
public static class ConsumerRules
{
    public enum Kind { File, SdkRefused }

    /// <summary>One removal: the 1-based line of its first token, its source text (whitespace collapsed), the character
    /// spans to blank out, and why.</summary>
    public sealed record Removal(int Line, string Text, List<(int start, int end)> Spans, Kind Kind, string Option);

    sealed record Tok(string Text, int Start, int End, int Line);

    static readonly HashSet<string> NotClassSpecKeep = new(StringComparer.Ordinal)
        { "-keepattributes", "-keeppackagenames", "-keepparameternames", "-keepdirectories", "-keepkotlinmetadata" };

    static readonly HashSet<string> ClassSpecOptions = new(StringComparer.Ordinal)
    {
        "-if", "-assumenosideeffects", "-assumenoexternalsideeffects", "-assumenoescapingparameters", "-assumenoexternalreturnvalues",
        "-assumevalues", "-whyareyoukeeping", "-checkdiscard", "-identifiernamestring", "-alwaysinline", "-neverinline",
        "-neverclassinline", "-nohorizontalclassmerging", "-noverticalclassmerging", "-noaccessmodification",
        "-noparametertypestrengthening", "-noreturntypestrengthening", "-reprocessclassinitializer", "-reprocessmethod",
        "-convertchecknotnull", "-checkenumstringsdiscarded", "-checkenumunboxed", "-keepconstantarguments", "-keepunusedarguments",
    };

    /// <summary>Options that take no class specification (filters, numbers, names, files or nothing): after their
    /// arguments the next <c>@</c> token is at option position.</summary>
    static readonly HashSet<string> SimpleOptions = new(StringComparer.Ordinal)
    {
        "-dontwarn", "-dontnote", "-ignorewarnings", "-dontobfuscate", "-dontoptimize", "-dontshrink", "-dontpreverify", "-verbose",
        "-allowaccessmodification", "-repackageclasses", "-flattenpackagehierarchy", "-keepattributes", "-keeppackagenames",
        "-keepparameternames", "-keepdirectories", "-keepkotlinmetadata", "-optimizations", "-optimizationpasses",
        "-renamesourcefileattribute", "-adaptclassstrings", "-adaptresourcefilenames", "-adaptresourcefilecontents",
        "-dontusemixedcaseclassnames", "-dontskipnonpubliclibraryclasses", "-skipnonpubliclibraryclasses",
        "-dontskipnonpubliclibraryclassmembers", "-overloadaggressively", "-useuniqueclassmembernames",
        "-mergeinterfacesaggressively", "-android", "-microedition", "-target", "-forceprocessing", "-optimizeaggressively",
        "-dontprocesskotlinmetadata", "-addconfigurationdebugging", "-allowunusedproguardoptions", "-dontshrinkduringoptimization",
    };

    static bool IsClassSpecOption(string name) =>
        ClassSpecOptions.Contains(name) || (name.StartsWith("-keep", StringComparison.Ordinal) && !NotClassSpecKeep.Contains(name));

    static bool IsPunct(char c) => c is '{' or '}' or ';' or ',' or '(' or ')';

    static List<Tok> Tokens(string text)
    {
        var res = new List<Tok>();
        int i = 0, line = 1;
        while (i < text.Length)
        {
            var c = text[i];
            if (c == '\n') { line++; i++; continue; }
            if (char.IsWhiteSpace(c)) { i++; continue; }
            if (c == '#') { while (i < text.Length && text[i] != '\n') i++; continue; }
            int s = i;
            if (IsPunct(c)) { res.Add(new(c.ToString(), s, s + 1, line)); i++; continue; }
            if (c is '"' or '\'')
            {
                var q = c; i++;
                while (i < text.Length && text[i] != q && text[i] != '\n') i++;
                if (i >= text.Length || text[i] != q) throw new ConsumerRulesException(line, "a quoted name is not closed on its line");
                i++;
                res.Add(new(text[s..i], s, i, line));
                continue;
            }
            // a word ends at whitespace, punctuation or '#': R8 reads a name up to a character that cannot be part of
            // it and then skips whitespace and a comment from there
            while (i < text.Length && !char.IsWhiteSpace(text[i]) && !IsPunct(text[i]) && text[i] != '#') i++;
            res.Add(new(text[s..i], s, i, line));
        }
        return res;
    }

    static bool IsAnnotation(Tok t) => t.Text.StartsWith("@", StringComparison.Ordinal) && t.Text != "@interface";
    static bool IsClassKeyword(string w) => w.TrimStart('!') is "class" or "interface" or "enum" or "@interface";

    /// <summary>What a bundled copy must not keep, in file order. Throws <see cref="ConsumerRulesException"/> when the
    /// file's structure cannot be followed: a brace that does not match, a token at option position that is neither an
    /// option nor an include, an incomplete class specification, or an <c>@</c> after the arguments of an option nbtool
    /// does not know (it cannot tell an annotation from an include there).</summary>
    public static List<Removal> Analyze(string rules)
    {
        var text = rules.Replace("\r\n", "\n");
        var t = Tokens(text);
        var res = new List<Removal>();
        int i = 0;
        string Src(int a, int b) => string.Join(" ", text[t[a].Start..t[b].End].Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        Removal Remove(int a, int b, Kind k, string option) =>
            new(t[a].Line, Src(a, b), new() { (t[a].Start, t[b].End) }, k, option);
        Exception Fail(int at, string why) => new ConsumerRulesException(at < t.Count ? t[at].Line : (t.Count > 0 ? t[^1].Line : 1), why);

        // skips a { … } block starting at i (t[i] is "{"); returns the index after the matching "}"
        int Block(int at)
        {
            int depth = 0;
            for (int k = at; k < t.Count; k++)
            {
                if (t[k].Text == "{") depth++;
                else if (t[k].Text == "}" && --depth == 0) return k + 1;
            }
            throw Fail(at, "a '{' is not closed");
        }
        bool AtOption(int k) => k >= t.Count || t[k].Text.StartsWith("-", StringComparison.Ordinal) || IsAnnotation(t[k]);

        while (i < t.Count)
        {
            var tok = t[i];
            if (IsAnnotation(tok))
            {
                // an include at option position: "@file", or "@" and the file name as the next token
                int end = tok.Text == "@" ? i + 1 : i;
                if (end >= t.Count) throw Fail(i, "'@' without a file name");
                res.Add(Remove(i, end, Kind.File, "@"));
                i = end + 1;
                continue;
            }
            if (!tok.Text.StartsWith("-", StringComparison.Ordinal))
                throw Fail(i, $"'{Short(tok.Text)}' where an option is expected");
            var name = tok.Text;
            int start = i++;
            // ",modifier" list of the option name (-keep,allowshrinking,…)
            while (i + 1 < t.Count && t[i].Text == ",") i += 2;
            if (IsClassSpecOption(name))
            {
                // [@annotation | flag]* class-keyword name[,name]* [extends|implements [@annotation] name] [{ … }]
                while (i < t.Count && !IsClassKeyword(t[i].Text))
                {
                    if (IsAnnotation(t[i]) || System.Text.RegularExpressions.Regex.IsMatch(t[i].Text, "^!?[a-z]+$") || t[i].Text == "!") { i++; continue; }
                    throw Fail(i, $"'{Short(t[i].Text)}' in the class specification of {name}");
                }
                if (i >= t.Count) throw Fail(start, $"{name} has no class specification");
                i++;
                if (i >= t.Count || IsPunct(t[i].Text[0]) || t[i].Text.StartsWith("-", StringComparison.Ordinal)) throw Fail(i - 1, $"{name}: no class name after '{t[i - 1].Text}'");
                i++;
                while (i + 1 < t.Count && t[i].Text == ",") i += 2;
                if (i < t.Count && t[i].Text is "extends" or "implements")
                {
                    i++;
                    if (i < t.Count && IsAnnotation(t[i])) i++;
                    if (i >= t.Count || IsPunct(t[i].Text[0])) throw Fail(i - 1, $"{name}: no class name after extends/implements");
                    i++;
                }
                if (i < t.Count && t[i].Text == "{") i = Block(i);
                if (!AtOption(i)) throw Fail(i, $"'{Short(t[i].Text)}' after the class specification of {name}");
                continue;
            }
            // any other option: its arguments run to the next token at option position; braces are skipped whole
            int argEnd = i - 1;
            while (i < t.Count && !AtOption(i))
            {
                if (t[i].Text == "{") { i = Block(i); argEnd = i - 1; continue; }
                if (t[i].Text == "}") throw Fail(i, "a '}' without its '{'");
                argEnd = i++;
            }
            bool known = SimpleOptions.Contains(name) || AndroidHost.FileOptions.Contains(name, StringComparer.Ordinal) || AndroidHost.SdkRefusedGlobalOptions.Contains(name, StringComparer.Ordinal);
            if (!known && i < t.Count && IsAnnotation(t[i]))
                throw Fail(i, $"'{Short(t[i].Text)}' after the option {name}, which NativeBinding does not know: an annotation or an include");
            if (AndroidHost.FileOptions.Contains(name, StringComparer.Ordinal)) res.Add(Remove(start, argEnd, Kind.File, name));
            else if (AndroidHost.SdkRefusedGlobalOptions.Contains(name, StringComparer.Ordinal)) res.Add(Remove(start, argEnd, Kind.SdkRefused, name));
        }
        return res;
    }

    static string Short(string s) => s.Length > 60 ? s[..60] + "…" : s;

    /// <summary>The file with every removal blanked out (line breaks kept, so every other rule keeps its line) and, at the
    /// end of the line of each removal, a comment saying what was removed and why.</summary>
    public static string Rewrite(string rules, List<Removal> removals)
    {
        var chars = rules.Replace("\r\n", "\n").ToCharArray();
        foreach (var r in removals)
            foreach (var (s, e) in r.Spans)
                for (int k = s; k < e; k++) if (chars[k] != '\n') chars[k] = ' ';
        var lines = new string(chars).Split('\n');
        foreach (var g in removals.GroupBy(r => r.Line))
        {
            var notes = string.Join(" ", g.Select(r => r.Kind == Kind.File
                ? $"# removed by NativeBinding (reads or writes a file): {r.Text}"
                : $"# removed by NativeBinding ({r.Option}: the .NET for Android SDK would skip this whole file, XA4322)"));
            var l = lines[g.Key - 1].TrimEnd();
            lines[g.Key - 1] = l.Trim().Length == 0 ? notes : l + " " + notes;
        }
        return string.Join("\n", lines);
    }
}
