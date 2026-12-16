using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;

namespace ExplorerAudioTools;

internal static class GrooveClean
{
    internal sealed record Plan(string Source, string Destination, bool IsMp3, long Length, DateTime LastWriteUtc);
    internal sealed record Batch(string Executable, string? FFmpeg, Plan[] Plans);
    internal sealed record ProgressUpdate(string Status, double? Percent = null);
    private sealed record Staged(Plan Plan, string Output, string Backup);

    internal static Batch Prepare(string[] sources)
    {
        var plans = new List<Plan>();
        var occupied = new HashSet<string>(sources, StringComparer.OrdinalIgnoreCase);
        foreach (var source in sources)
        {
            var extension = Path.GetExtension(source);
            var mp3 = extension.Equals(".mp3", StringComparison.OrdinalIgnoreCase);
            if (!mp3 && !extension.Equals(".wav", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("GrooveClean supports MP3 and WAV files only: " + source);
            var info = new FileInfo(source);
            if (!info.Exists) throw new FileNotFoundException("Audio file not found.", source);
            if ((info.Attributes & FileAttributes.ReadOnly) != 0)
                throw new IOException("Read-only file: " + source);
            using (var stream = File.Open(source, FileMode.Open, FileAccess.Read, FileShare.Read))
                if (stream.Length == 0) throw new InvalidDataException("Empty audio file: " + source);
            var destination = Path.Combine(Path.GetDirectoryName(source)!, Path.GetFileNameWithoutExtension(source) + "-clean" + (mp3 ? ".mp3" : ".wav"));
            if (!occupied.Add(destination) || File.Exists(destination) || Directory.Exists(destination))
                throw new IOException("Destination conflict; no files will be overwritten: " + destination);
            plans.Add(new Plan(source, destination, mp3, info.Length, info.LastWriteTimeUtc));
        }
        var grooveClean = FindExecutable("EXPLORERAUDIOTOOLS_GROOVECLEAN", "grooveclean-win64.exe", "grooveclean.exe");
        var ffmpeg = plans.Any(p => p.IsMp3) ? FindExecutable("EXPLORERAUDIOTOOLS_FFMPEG", "ffmpeg.exe") : null;
        return new Batch(grooveClean, ffmpeg, plans.ToArray());
    }

    private static string FindExecutable(string variable, params string[] names)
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

    private static void EnsureUnchanged(Plan plan)
    {
        var info = new FileInfo(plan.Source);
        if (!info.Exists || info.Length != plan.Length || info.LastWriteTimeUtc != plan.LastWriteUtc)
            throw new IOException("The original file has changed since validation: " + plan.Source);
    }

    internal static void ApplyBatch(Batch batch, int mp3Bitrate, IProgress<ProgressUpdate>? progress = null)
    {
        if (mp3Bitrate is not (192 or 320)) throw new ArgumentOutOfRangeException(nameof(mp3Bitrate));
        var stagingFolders = new List<string>();
        var staged = new List<Staged>();
        var published = new List<string>();
        var recyclingStarted = false;
        var preserveBackups = false;
        try
        {
            // Prepare every result and original backup before publishing or recycling anything.
            for (var index = 0; index < batch.Plans.Length; index++)
            {
                var plan = batch.Plans[index];
                EnsureUnchanged(plan);
                var prefix = $"{index + 1}/{batch.Plans.Length}: {Path.GetFileName(plan.Source)}";
                var folder = Path.Combine(Path.GetDirectoryName(plan.Source)!, ".ExplorerAudioTools-" + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(folder);
                stagingFolders.Add(folder);
                var source = plan.Source;
                if (plan.IsMp3)
                {
                    progress?.Report(new(prefix + " – Decoding MP3"));
                    source = Path.Combine(folder, "decoded-input.wav");
                    Decode(batch.FFmpeg!, plan.Source, source);
                }
                if (!WaveAudioInfo.TryRead(source, out var inputInfo))
                    throw new InvalidDataException("Cannot verify the input WAV sample count: " + plan.Source);

                var cleaned = Path.Combine(folder, "restored.wav");
                var status = prefix + Environment.NewLine + "GrooveClean is processing audio";
                progress?.Report(new(status + " (waiting for first block)"));
                GrooveCleanTerminal.Run(batch.Executable, ["clean", source, "-o", cleaned, "--device", "auto"],
                    percent => progress?.Report(new(status, percent)));
                foreach (var output in new[] { cleaned, Path.Combine(folder, "restored.removed.wav"), Path.Combine(folder, "restored.report.json") })
                    if (!File.Exists(output) || new FileInfo(output).Length == 0)
                        throw new IOException("GrooveClean did not create an expected output: " + output);
                if (!WaveAudioInfo.TryRead(cleaned, out var cleanedInfo) || cleanedInfo != inputInfo)
                    throw new InvalidDataException("Cleaned WAV sample count, sample rate or channels do not match the input: " + plan.Source);

                var result = cleaned;
                if (plan.IsMp3)
                {
                    progress?.Report(new(prefix + $" – Encoding {mp3Bitrate} kbps CBR MP3"));
                    result = Path.Combine(folder, "restored.mp3");
                    Run(batch.FFmpeg!, ["-nostdin", "-hide_banner", "-loglevel", "error", "-xerror", "-n", "-i", cleaned,
                        "-i", plan.Source, "-map", "0:a:0", "-map", "1:v?", "-map_metadata", "1", "-map_chapters", "1",
                        "-c:a", "libmp3lame", "-b:a", $"{mp3Bitrate}k", "-abr", "0", "-c:v", "copy", "-id3v2_version", "3",
                        "-write_id3v1", "1", result]);
                    progress?.Report(new(prefix + " – Verifying encoded MP3"));
                    var verified = Path.Combine(folder, "verified.wav");
                    Decode(batch.FFmpeg!, result, verified);
                    if (!WaveAudioInfo.TryRead(verified, out var check) || check.SampleRate != inputInfo.SampleRate ||
                        check.Channels != inputInfo.Channels || Math.Abs(check.Frames - inputInfo.Frames) > 1152)
                        throw new InvalidDataException("Encoded MP3 duration, sample rate or channel count differs from the restored WAV: " + plan.Source);
                    File.Delete(verified);
                }
                EnsureUnchanged(plan);
                var backup = Path.Combine(folder, "original-backup" + Path.GetExtension(plan.Source));
                File.Copy(plan.Source, backup);
                if (new FileInfo(backup).Length != plan.Length) throw new IOException("Incomplete original backup: " + plan.Source);
                EnsureUnchanged(plan);
                staged.Add(new Staged(plan, result, backup));
                progress?.Report(new(prefix + " – Verified", 100));
            }

            foreach (var item in staged)
            {
                EnsureUnchanged(item.Plan);
                if (File.Exists(item.Plan.Destination) || Directory.Exists(item.Plan.Destination))
                    throw new IOException("Destination conflict: " + item.Plan.Destination);
            }
            progress?.Report(new("Saving all verified results…", 100));
            foreach (var item in staged)
            {
                File.Move(item.Output, item.Plan.Destination); // never overwrite
                published.Add(item.Plan.Destination);
            }
            foreach (var item in staged) EnsureUnchanged(item.Plan);
            progress?.Report(new("Moving originals to the Recycle Bin…", 100));
            recyclingStarted = true;
            ShellRename.RecycleBatch(staged.Select(item => item.Plan.Source).ToArray());
            if (staged.Any(item => File.Exists(item.Plan.Source)))
                throw new IOException("At least one original was not moved to the Recycle Bin.");
        }
        catch (Exception ex)
        {
            var failures = new List<string>();
            // Originals which the Shell already moved can be restored from independent backups.
            if (recyclingStarted)
                foreach (var item in staged)
                {
                    try
                    {
                        if (!File.Exists(item.Plan.Source)) File.Copy(item.Backup, item.Plan.Source, overwrite: false);
                        else EnsureUnchanged(item.Plan);
                    }
                    catch (Exception restoreError) { failures.Add(item.Plan.Source + ": " + restoreError.Message); }
                }
            // If originals cannot all be recovered, retain verified outputs AND backups.
            if (failures.Count == 0)
                foreach (var file in published.AsEnumerable().Reverse())
                {
                    try { File.Delete(file); }
                    catch (Exception deleteError) { failures.Add(file + ": " + deleteError.Message); }
                }
            if (failures.Count > 0)
            {
                preserveBackups = true;
                throw new IOException(ex.Message + Environment.NewLine + "Rollback incomplete. Backup/work folders retained:" +
                    Environment.NewLine + string.Join(Environment.NewLine, stagingFolders) + Environment.NewLine + string.Join(Environment.NewLine, failures), ex);
            }
            throw;
        }
        finally
        {
            if (!preserveBackups)
                foreach (var folder in stagingFolders)
                {
                    try { Directory.Delete(folder, recursive: true); }
                    catch (IOException) { }
                    catch (UnauthorizedAccessException) { }
                }
        }
    }

    private static void Decode(string ffmpeg, string source, string destination) => Run(ffmpeg,
        ["-nostdin", "-hide_banner", "-loglevel", "error", "-xerror", "-n", "-i", source,
         "-map", "0:a:0", "-vn", "-c:a", "pcm_f32le", destination]);

    private static void Run(string executable, string[] arguments)
    {
        var info = new ProcessStartInfo(executable)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
            WorkingDirectory = Path.GetDirectoryName(executable)!
        };
        foreach (var argument in arguments) info.ArgumentList.Add(argument);
        var log = new ConcurrentQueue<string>();
        void Receive(string? line)
        {
            if (string.IsNullOrWhiteSpace(line)) return;
            log.Enqueue(line.Trim());
            while (log.Count > 30) log.TryDequeue(out _);
        }
        using var process = new Process { StartInfo = info };
        process.OutputDataReceived += (_, e) => Receive(e.Data);
        process.ErrorDataReceived += (_, e) => Receive(e.Data);
        if (!process.Start()) throw new IOException("Failed to start: " + executable);
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        process.WaitForExit();
        if (process.ExitCode != 0)
            throw new IOException($"{Path.GetFileName(executable)} failed (exit code {process.ExitCode})." +
                Environment.NewLine + string.Join(Environment.NewLine, log));
    }
}
