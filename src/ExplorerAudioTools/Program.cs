using System.IO;
using System.Text;
using System.Windows.Forms;

namespace ExplorerAudioTools;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        Application.EnableVisualStyles();

        try
        {
            // Default stays compatible with the currently installed Explorer verb.
            // The reverse operation uses an explicit opt-in argument.
            var arguments = new List<string>(args);
            var preview = false;
            var fromFilename = false;
            var grooveClean = false;
            var convertToMp3 = false;
            while (arguments.Count > 0)
            {
                if (arguments[0] == "--dry-run")
                    preview = true;
                else if (arguments[0] == "--tags-from-filename")
                    fromFilename = true;
                else if (arguments[0] == "--grooveclean")
                    grooveClean = true;
                else if (arguments[0] == "--convert-to-mp3")
                    convertToMp3 = true;
                else
                    break;
                arguments.RemoveAt(0);
            }

            if (new[] { fromFilename, grooveClean, convertToMp3 }.Count(active => active) > 1)
                throw new ArgumentException("Only one action per invocation is allowed.");

            string[] paths = arguments.ToArray();
            if (paths.Length > 0 && paths[0] == "--selection-file")
            {
                if (paths.Length != 2)
                    throw new ArgumentException("Invalid Explorer selection manifest parameters.");

                var manifestPath = Path.GetFullPath(paths[1]);
                try
                {
                    if (new FileInfo(manifestPath).Length > 16 * 1024 * 1024)
                        throw new InvalidDataException("The Explorer selection manifest is too large.");
                    paths = File.ReadAllLines(manifestPath, Encoding.Unicode);
                }
                finally
                {
                    try { File.Delete(manifestPath); } catch (IOException) { }
                    catch (UnauthorizedAccessException) { }
                }
            }

            if (paths.Length == 0 || paths.Any(string.IsNullOrWhiteSpace))
                throw new InvalidOperationException("Specify at least one valid audio file.");

            var normalized = paths.Select(Path.GetFullPath).ToArray();
            if (normalized.Distinct(StringComparer.OrdinalIgnoreCase).Count() != normalized.Length)
                throw new InvalidOperationException("The same file was supplied more than once. No changes were made.");

            if (convertToMp3)
            {
                var batch = ConvertToMp3.Prepare(normalized);
                if (preview)
                {
                    var summary = string.Join(Environment.NewLine,
                        batch.Plans.Select(p => $"{p.Source}  →  {p.Destination}"));
                    MessageBox.Show(summary, "ExplorerAudioTools – Preview (no changes)",
                        MessageBoxButtons.OK, MessageBoxIcon.Information);
                }
                else
                {
                    var bitrate = AudioProgress.SelectBitrate("Convert to MP3", "A new MP3 will be created. Original FLAC, WAV and AIFF files will remain unchanged.");
                    if (bitrate is null) return 0;
                    AudioProgress.Run("Convert to MP3", progress => ConvertToMp3.ApplyBatch(batch, bitrate.Value, progress));
                }
                return 0;
            }

            if (grooveClean)
            {
                var batch = GrooveClean.Prepare(normalized);
                if (preview)
                {
                    var summary = string.Join(Environment.NewLine,
                        batch.Plans.Select(p => $"{p.Source}  →  {p.Destination}"));
                    MessageBox.Show(summary, "ExplorerAudioTools – Preview (no changes)",
                        MessageBoxButtons.OK, MessageBoxIcon.Information);
                }
                else
                {
                    var bitrate = batch.Plans.Any(p => p.IsMp3) ? AudioProgress.SelectBitrate("GrooveClean MP3 encoding", "Verified output: -clean.mp3 / -clean.wav. Originals will be moved to the Recycle Bin.") : 320;
                    if (bitrate is null) return 0;
                    AudioProgress.Run("GrooveClean", progress => GrooveClean.ApplyBatch(batch, bitrate.Value, progress));
                }
                return 0;
            }

            if (fromFilename)
            {
                // Validate the ENTIRE selection before any ID3v2 tag is changed.
                var changes = normalized.Select(TagsFromFilename.Prepare).ToArray();
                if (preview)
                {
                    var summary = string.Join(Environment.NewLine,
                        changes.Select(p => $"{Path.GetFileName(p.Source)}  →  Artist: {p.Artist}; Title: {p.Title}"
                            + (p.NeedsUpdate ? "" : " (already correct)")));
                    MessageBox.Show(summary, "ExplorerAudioTools – Preview (no changes)",
                        MessageBoxButtons.OK, MessageBoxIcon.Information);
                }
                else
                {
                    TagsFromFilename.ApplyBatch(changes);
                }
                return 0;
            }

            // Existing, tested file-rename path is intentionally unchanged.
            var plans = new List<RenameFromTags.RenamePlan>();
            var destinations = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var path in normalized)
            {
                var candidate = RenameFromTags.Prepare(path);
                if (candidate is not { } plan)
                    continue;

                var destination = Path.Combine(Path.GetDirectoryName(plan.Source)!, plan.TargetName);
                if (!destinations.Add(destination))
                    throw new IOException("Multiple files would receive the same destination name: " + destination);
                plans.Add(plan);
            }

            if (preview)
            {
                var summary = plans.Count == 0
                    ? "No renames required."
                    : string.Join(Environment.NewLine,
                        plans.Select(p => $"{Path.GetFileName(p.Source)}  →  {p.TargetName}"));
                MessageBox.Show(summary, "ExplorerAudioTools – Preview (no changes)",
                    MessageBoxButtons.OK, MessageBoxIcon.Information);
                return 0;
            }

            if (plans.Count > 0)
                ShellRename.RenameBatch(plans);
            return 0;
        }
        catch (Exception ex)
        {
            MessageBox.Show(ex.Message, "ExplorerAudioTools",
                MessageBoxButtons.OK, MessageBoxIcon.Error);
            return 1;
        }
    }
}
