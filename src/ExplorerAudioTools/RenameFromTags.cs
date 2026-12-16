using System.IO;

namespace ExplorerAudioTools;

internal static class RenameFromTags
{
    internal readonly record struct RenamePlan(string Source, string TargetName);

    internal static RenamePlan? Prepare(string suppliedPath)
    {
        var source = Path.GetFullPath(suppliedPath);
        if (!File.Exists(source))
            throw new FileNotFoundException("MP3 file not found.", source);
        if (!string.Equals(Path.GetExtension(source), ".mp3", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Only MP3 files are currently supported.");
        if ((File.GetAttributes(source) & FileAttributes.ReadOnly) != 0)
            throw new IOException("The MP3 file is read-only.");

        string artist;
        string title;

        using (var audio = TagLib.File.Create(source))
        {
            // Crucial: Do not use audio.Tag, which merges ID3v1 and ID3v2.
            // Request the ID3v2 tag explicitly and NEVER create a missing tag.
            var tag = audio.GetTag(TagLib.TagTypes.Id3v2, false) as TagLib.Id3v2.Tag;
            if (tag is null)
                throw new InvalidOperationException("No ID3v2 tag found (ID3v1 is ignored).");

            artist = string.Join("; ", tag.Performers ?? Array.Empty<string>()).Trim();
            title = (tag.Title ?? string.Empty).Trim();
        }

        if (string.IsNullOrWhiteSpace(artist) || string.IsNullOrWhiteSpace(title))
            throw new InvalidOperationException(
                "ID3v2 artist or title is missing. No files were renamed.");

        var newName = $"{artist} - {title}.mp3";
        if (newName.Length > 255 || newName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
            newName.EndsWith(' ') || newName.EndsWith('.'))
            throw new InvalidOperationException("Invalid or excessively long filename from ID3v2 tags: " + newName);

        var currentName = Path.GetFileName(source);
        if (string.Equals(newName, currentName, StringComparison.Ordinal))
            return null;

        var destination = Path.Combine(Path.GetDirectoryName(source)!, newName);
        // Case-only renames are permitted; Windows file systems are generally case insensitive.
        if (!string.Equals(source, destination, StringComparison.OrdinalIgnoreCase) &&
            (File.Exists(destination) || Directory.Exists(destination)))
            throw new IOException("Destination already exists. No rename performed: " + destination);

        return new RenamePlan(source, newName);
    }
}
