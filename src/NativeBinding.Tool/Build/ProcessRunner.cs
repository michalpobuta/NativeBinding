using System.Diagnostics;
using System.Text;

namespace NativeBinding.Tool.Build;

public sealed record ProcResult(int ExitCode, string Output, bool TimedOut, double Seconds)
{
    public bool Stalled { get; init; }
    public string? StallDiagnosis { get; init; }
}

public static class ProcessRunner
{
    /// <summary>When set, one line per started process is written here (the MSBuild integration prints it to the build log,
    /// which is how a build proves that no native build was started). This class is the only place the tool starts processes.</summary>
    public static TextWriter? Trace;
    /// <summary>Every process started in this nbtool run ("file arg arg ..."), for the run record of nbtool resolve.</summary>
    public static readonly System.Collections.Concurrent.ConcurrentQueue<string> Started = new();

    /// <summary>
    /// Variables an enclosing MSBuild / dotnet CLI build puts into the environment of every Exec'd process
    /// (measured with <c>env</c> inside an Exec task of SDK 10.0.303: DOTNET_HOST_PATH, MSBuildExtensionsPath,
    /// MSBuildSDKsPath, MSBuildLoadMicrosoftTargetsReadOnly, MSBUILDUSESERVER, MSBUILDFAILONDRIVEENUMERATINGWILDCARD,
    /// _MSBUILDTLENABLED). They describe the *outer* build; a nested <c>dotnet build</c> that inherits them loads the outer
    /// SDK's targets instead of resolving its own. Rule: every variable whose name starts with MSBUILD or _MSBUILD
    /// (any case) and DOTNET_HOST_PATH is removed from every child process; nothing else is touched.
    /// </summary>
    public static bool IsBuildHostVariable(string name) =>
        name.StartsWith("MSBUILD", StringComparison.OrdinalIgnoreCase) ||
        name.StartsWith("_MSBUILD", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(name, "DOTNET_HOST_PATH", StringComparison.OrdinalIgnoreCase);

    /// <summary>Runs a process, captures stdout+stderr, kills the whole tree on timeout.</summary>
    public static ProcResult Run(string file, IEnumerable<string> args, string? cwd = null, TimeSpan? timeout = null,
        IDictionary<string, string>? env = null, string? logPath = null, System.Text.RegularExpressions.Regex? killOn = null, TimeSpan? idleLimit = null,
        Func<int, string>? beforeIdleKill = null)
    {
        var psi = new ProcessStartInfo(file)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            WorkingDirectory = cwd ?? Environment.CurrentDirectory,
        };
        foreach (var a in args) psi.ArgumentList.Add(a);
        foreach (var k in psi.Environment.Keys.Where(IsBuildHostVariable).ToList()) psi.Environment.Remove(k);
        Started.Enqueue($"{Path.GetFileName(file)} {string.Join(" ", psi.ArgumentList.Take(6))}");
        Trace?.WriteLine($"NativeBinding: start {Path.GetFileName(file)} {string.Join(" ", psi.ArgumentList.Take(6))}");
        Trace?.Flush();
        psi.Environment["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1";
        psi.Environment["DOTNET_NOLOGO"] = "1";
        psi.Environment["DOTNET_CLI_UI_LANGUAGE"] = "en";
        if (env != null) foreach (var (k, v) in env) psi.Environment[k] = v;
        var sb = new StringBuilder();
        var sw = Stopwatch.StartNew();
        using var p = new Process { StartInfo = psi };
        var stop = new ManualResetEventSlim(false);
        string? killedBy = null;
        var lastOutput = Stopwatch.StartNew();
        void OnLine(string? line)
        {
            if (line == null) return;
            lock (lastOutput) lastOutput.Restart();
            lock (sb) sb.AppendLine(line);
            if (killOn != null && killedBy == null && killOn.IsMatch(line)) { killedBy = line; stop.Set(); }
        }
        p.OutputDataReceived += (_, e) => OnLine(e.Data);
        p.ErrorDataReceived += (_, e) => OnLine(e.Data);
        p.Start();
        p.BeginOutputReadLine();
        p.BeginErrorReadLine();
        var limit = timeout ?? TimeSpan.FromMinutes(15);
        bool timedOut = false;
        var exited = Task.Run(() => p.WaitForExit((int)limit.TotalMilliseconds));
        bool idle = false;
        while (!exited.IsCompleted && !stop.IsSet)
        {
            stop.Wait(200);
            if (idleLimit != null) lock (lastOutput) if (lastOutput.Elapsed > idleLimit.Value) { idle = true; break; }
        }
        string? idleDiagnosis = null;
        if (idle)
        {
            killedBy = $"no output for {idleLimit!.Value.TotalSeconds:F0}s";
            // read-only look at the stalled process before it is killed (e.g. `sample`)
            if (beforeIdleKill != null) try { idleDiagnosis = beforeIdleKill(p.Id); } catch (Exception e) { idleDiagnosis = "diagnosis failed: " + e.Message; }
            stop.Set();
        }
        if (stop.IsSet && !p.HasExited)
        {
            try { p.Kill(entireProcessTree: true); } catch { /* already gone */ }
            p.WaitForExit(30_000);
        }
        else if (!exited.Result)
        {
            timedOut = true;
            try { p.Kill(entireProcessTree: true); } catch { /* already gone */ }
            p.WaitForExit(30_000);
        }
        else p.WaitForExit();
        string output;
        lock (sb) output = sb.ToString();
        if (timedOut) output += $"\n[nbtool] TIMEOUT after {limit.TotalSeconds:F0}s: process tree killed\n";
        if (killedBy != null) output += $"\n[nbtool] KILLED on output line: {killedBy}\n";
        if (logPath != null)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(logPath)!);
            File.WriteAllText(logPath, $"$ {file} {string.Join(" ", psi.ArgumentList)}\n(cwd {psi.WorkingDirectory})\n\n{output}");
        }
        return new ProcResult(timedOut || killedBy != null ? -1 : p.ExitCode, output, timedOut, sw.Elapsed.TotalSeconds) { Stalled = idle, StallDiagnosis = idleDiagnosis };
    }
}
