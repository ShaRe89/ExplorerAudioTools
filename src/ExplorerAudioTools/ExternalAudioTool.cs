using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Text;

namespace ExplorerAudioTools;

internal static class ExternalAudioTool
{
    internal static string FindExecutable(string variable, params string[] names)
    {
        var configured = Environment.GetEnvironmentVariable(variable);
        if (!string.IsNullOrWhiteSpace(configured))
        {
            var path = configured.Trim().Trim('"');
            if (Path.IsPathFullyQualified(path) && File.Exists(path)) return path;
            throw new FileNotFoundException($"{variable} does not point to an existing executable: {path}");
        }
        var directories = new[] { AppContext.BaseDirectory }.Concat(
            (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator));
        foreach (var directory in directories)
        {
            var folder = directory.Trim().Trim('"');
            if (folder.Length == 0 || !Path.IsPathFullyQualified(folder)) continue;
            foreach (var name in names)
            {
                var path = Path.Combine(folder, name);
                if (File.Exists(path)) return path;
            }
        }
        throw new FileNotFoundException($"{names[0]} not found. Place it next to ExplorerAudioTools.exe, add it to PATH or set {variable}.");
    }

    internal static string FindCompanion(string variable, string existingExecutable, string name)
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(variable)))
        {
            var sibling = Path.Combine(Path.GetDirectoryName(existingExecutable)!, name);
            if (File.Exists(sibling)) return sibling;
        }
        return FindExecutable(variable, name);
    }

    internal static string Run(string executable, string[] arguments, bool captureStdout = false, Action<string>? onStdout = null)
    {
        var info = new ProcessStartInfo(executable)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
            WorkingDirectory = Path.GetDirectoryName(executable)!
        };
        foreach (var argument in arguments) info.ArgumentList.Add(argument);
        var log = new ConcurrentQueue<string>();
        var stdout = new StringBuilder();
        void Receive(string? line)
        {
            if (string.IsNullOrWhiteSpace(line)) return;
            log.Enqueue(line.Trim());
            while (log.Count > 30) log.TryDequeue(out _);
        }
        using var process = new Process { StartInfo = info };
        process.OutputDataReceived += (_, e) =>
        {
            if (e.Data is null) return;
            if (captureStdout) stdout.AppendLine(e.Data);
            onStdout?.Invoke(e.Data);
            Receive(e.Data);
        };
        process.ErrorDataReceived += (_, e) => Receive(e.Data);
        if (!process.Start()) throw new IOException("Failed to start: " + executable);
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        process.WaitForExit();
        if (process.ExitCode != 0)
            throw new IOException($"{Path.GetFileName(executable)} failed (exit code {process.ExitCode})." +
                Environment.NewLine + string.Join(Environment.NewLine, log));
        return stdout.ToString();
    }
}
