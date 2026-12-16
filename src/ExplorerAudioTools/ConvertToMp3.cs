using System.Globalization;
using System.IO;
using System.Text.Json;

namespace ExplorerAudioTools;

internal static class ConvertToMp3
{
    internal sealed record Plan(string Source, string Destination, long Length, DateTime LastWriteUtc);
    internal sealed record Batch(string FFmpeg, string FFprobe, Plan[] Plans);
    private sealed record AudioInfo(string Format, string Codec, int SampleRate, int Channels, double Duration, long Bitrate);
    private sealed record Prepared(Plan Plan, AudioInfo Input, int SampleRate, int Channels);

    internal static Batch Prepare(string[] sources)
    {
        var plans = new List<Plan>();
        var occupied = new HashSet<string>(sources, StringComparer.OrdinalIgnoreCase);
        foreach (var source in sources)
        {
            if (Path.GetExtension(source).ToLowerInvariant() is not (".flac" or ".wav" or ".aiff" or ".aif"))
                throw new InvalidOperationException("Convert to MP3 supports FLAC, WAV and AIFF files only: " + source);
            var info = new FileInfo(source);
            if (!info.Exists) throw new FileNotFoundException("Audio file not found.", source);
            using (var stream = File.Open(source, FileMode.Open, FileAccess.Read, FileShare.Read))
                if (stream.Length == 0) throw new InvalidDataException("Empty audio file: " + source);
            var destination = Path.ChangeExtension(source, ".mp3");
            if (!occupied.Add(destination) || File.Exists(destination) || Directory.Exists(destination))
                throw new IOException("Destination conflict; no files will be overwritten: " + destination);
            plans.Add(new Plan(source, destination, info.Length, info.LastWriteTimeUtc));
        }
        var ffmpeg = ExternalAudioTool.FindExecutable("EXPLORERAUDIOTOOLS_FFMPEG", "ffmpeg.exe");
        var ffprobe = ExternalAudioTool.FindCompanion("EXPLORERAUDIOTOOLS_FFPROBE", ffmpeg, "ffprobe.exe");
        return new Batch(ffmpeg, ffprobe, plans.ToArray());
    }

    private static void EnsureUnchanged(Plan plan)
    {
        var info = new FileInfo(plan.Source);
        if (!info.Exists || info.Length != plan.Length || info.LastWriteTimeUtc != plan.LastWriteUtc)
            throw new IOException("The original file has changed since validation: " + plan.Source);
    }

    private static string Field(JsonElement element, string name) => element.TryGetProperty(name, out var value)
        ? value.ValueKind == JsonValueKind.String ? value.GetString() ?? "" : value.GetRawText() : "";
    private static double Number(JsonElement element, string name) => double.TryParse(Field(element, name),
        NumberStyles.Float, CultureInfo.InvariantCulture, out var n) && double.IsFinite(n) ? n : 0;
    private static int Integer(JsonElement element, string name) => int.TryParse(Field(element, name),
        NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) ? n : 0;

    private static AudioInfo Probe(string ffprobe, string path)
    {
        var json = ExternalAudioTool.Run(ffprobe, ["-v", "error", "-select_streams", "a:0", "-show_entries",
            "stream=codec_name,sample_rate,channels,duration,bit_rate:format=format_name,duration", "-of", "json", "-i", path], captureStdout: true);
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        if (!root.TryGetProperty("streams", out var streams) || streams.GetArrayLength() != 1 ||
            !root.TryGetProperty("format", out var format)) throw new InvalidDataException("Cannot identify the audio stream: " + path);
        var audio = streams[0];
        var duration = Number(audio, "duration");
        if (duration <= 0) duration = Number(format, "duration");
        var sampleRate = Integer(audio, "sample_rate");
        var channels = Integer(audio, "channels");
        if (duration <= 0 || sampleRate <= 0 || channels <= 0)
            throw new InvalidDataException("Cannot verify the audio duration, sample rate or channels: " + path);
        return new AudioInfo(Field(format, "format_name"), Field(audio, "codec_name"), sampleRate, channels, duration,
            long.TryParse(Field(audio, "bit_rate"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var bitrate) ? bitrate : 0);
    }

    // Both offered CBR bitrates require MPEG-1 sample rates. Retain a compatible
    // source rate; otherwise select its usual 44.1/48/32 kHz family.
    private static int CompatibleRate(int rate)
    {
        if (rate is 32000 or 44100 or 48000) return rate;
        if (rate % 11025 == 0) return 44100;
        if (rate % 12000 == 0) return 48000;
        if (rate % 8000 == 0) return 32000;
        return rate < 38050 ? 32000 : rate < 46050 ? 44100 : 48000;
    }

    internal static void ApplyBatch(Batch batch, int bitrate, IProgress<AudioProgressUpdate>? progress = null)
    {
        if (bitrate is not (192 or 320)) throw new ArgumentOutOfRangeException(nameof(bitrate));
        var prepared = new List<Prepared>();
        // Probe the complete selection BEFORE creating any intermediate or final output.
        for (var i = 0; i < batch.Plans.Length; i++)
        {
            var plan = batch.Plans[i];
            progress?.Report(new($"Validating {i + 1}/{batch.Plans.Length}: {Path.GetFileName(plan.Source)}"));
            EnsureUnchanged(plan);
            var input = Probe(batch.FFprobe, plan.Source);
            var expectedFormat = Path.GetExtension(plan.Source).ToLowerInvariant() switch
            {
                ".flac" => "flac", ".wav" => "wav", _ => "aiff"
            };
            if (!input.Format.Split(',').Contains(expectedFormat, StringComparer.OrdinalIgnoreCase))
                throw new InvalidDataException("File content does not match the supported audio format: " + plan.Source);
            prepared.Add(new(plan, input, CompatibleRate(input.SampleRate), Math.Min(2, input.Channels)));
        }
        var folders = new List<string>();
        var staged = new List<(Prepared Item, string Output)>();
        var published = new List<string>();
        try
        {
            for (var i = 0; i < prepared.Count; i++)
            {
                var item = prepared[i];
                EnsureUnchanged(item.Plan);
                var folder = Path.Combine(Path.GetDirectoryName(item.Plan.Source)!, ".ExplorerAudioTools-" + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(folder);
                folders.Add(folder);
                var temp = Path.Combine(folder, "converted.mp3");
                var title = $"{i + 1}/{prepared.Count}: {Path.GetFileName(item.Plan.Source)}" + Environment.NewLine +
                    $"Encoding {bitrate} kbps CBR MP3";
                progress?.Report(new(title, 0));
                var lastPercent = 0.0;
                void OnProgress(string line)
                {
                    if (!line.StartsWith("out_time_us=", StringComparison.Ordinal) ||
                        !long.TryParse(line.AsSpan("out_time_us=".Length), NumberStyles.Integer, CultureInfo.InvariantCulture, out var time)) return;
                    var percent = Math.Clamp(100.0 * time / 1_000_000.0 / item.Input.Duration, 0, 99.9);
                    if (percent <= lastPercent) return;
                    lastPercent = percent;
                    progress?.Report(new(title, percent));
                }
                ExternalAudioTool.Run(batch.FFmpeg, ["-nostdin", "-hide_banner", "-loglevel", "error", "-xerror", "-n",
                    "-progress", "pipe:1", "-nostats", "-stats_period", "0.25", "-i", item.Plan.Source,
                    "-map", "0:a:0", "-map", "0:v?", "-map_metadata", "0", "-map_chapters", "0",
                    "-c:a", "libmp3lame", "-b:a", $"{bitrate}k", "-abr", "0",
                    "-ar", item.SampleRate.ToString(CultureInfo.InvariantCulture), "-ac", item.Channels.ToString(CultureInfo.InvariantCulture),
                    "-c:v", "copy", "-id3v2_version", "3", "-write_id3v1", "1", temp], onStdout: OnProgress);
                progress?.Report(new($"{i + 1}/{prepared.Count}: Verifying {Path.GetFileName(item.Plan.Destination)}"));
                // Decode the entire output to verify that it is readable, then check format, bitrate and duration.
                ExternalAudioTool.Run(batch.FFmpeg, ["-nostdin", "-hide_banner", "-loglevel", "error", "-xerror", "-i", temp,
                    "-map", "0:a:0", "-f", "null", "-"]);
                var output = Probe(batch.FFprobe, temp);
                if (output.Codec != "mp3" || output.SampleRate != item.SampleRate || output.Channels != item.Channels ||
                    output.Bitrate != bitrate * 1000L || Math.Abs(output.Duration - item.Input.Duration) > 0.25)
                    throw new InvalidDataException("MP3 verification failed (format, bitrate, sample rate, channels or duration): " + item.Plan.Source);
                EnsureUnchanged(item.Plan);
                staged.Add((item, temp));
                progress?.Report(new($"{i + 1}/{prepared.Count}: Verified {Path.GetFileName(item.Plan.Destination)}", 100));
            }
            // Publish only after every selected conversion is complete and verified.
            foreach (var entry in staged)
            {
                EnsureUnchanged(entry.Item.Plan);
                var destination = entry.Item.Plan.Destination;
                if (File.Exists(destination) || Directory.Exists(destination)) throw new IOException("Destination conflict: " + destination);
            }
            progress?.Report(new("Saving all verified MP3 files…", 100));
            foreach (var entry in staged)
            {
                var destination = entry.Item.Plan.Destination;
                File.Move(entry.Output, destination);
                published.Add(destination);
            }
        }
        catch (Exception ex)
        {
            var remaining = new List<string>();
            foreach (var file in published.AsEnumerable().Reverse())
            {
                try { File.Delete(file); }
                catch (IOException) { remaining.Add(file); }
                catch (UnauthorizedAccessException) { remaining.Add(file); }
            }
            if (remaining.Count > 0) throw new IOException(ex.Message + Environment.NewLine +
                "Rollback incomplete. Remaining MP3 files:" + Environment.NewLine + string.Join(Environment.NewLine, remaining), ex);
            throw;
        }
        finally
        {
            foreach (var folder in folders)
            {
                try { Directory.Delete(folder, recursive: true); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
    }
}
