# ExplorerAudioTools

Extensible audio utilities integrated into Windows Explorer. The C# .NET 10 application uses a lightweight native C++ COM bridge to handle the complete Explorer selection without a PowerShell runtime dependency.

## Context menu

Commands (fixed registry order; only applicable commands are shown):

1. `<- Tags (rename)` — rename MP3 files to `Artist - Title.mp3` using ID3v2 only.
2. `-> Tags (write)` — write Artist and Title from the filename to ID3v1 and ID3v2.
3. `GrooveClean - Remove vinyl noise` — restore MP3 or WAV audio.
4. `Convert to MP3` — convert FLAC, WAV and AIFF audio to MP3.

MP3 files show commands 1–3. WAV files show commands 3–4. FLAC (`.flac`) and AIFF (`.aif`, `.aiff`) files show command 4 only. Future commands must be appended using increasing numeric registry key prefixes, preserving the existing positions.

### Metadata tools

- The rename operation uses ID3v2 exclusively (never ID3v1 as a fallback), validates the entire selection, rejects conflicts, and calls Windows `IFileOperation` to support the native Explorer undo history.
- The tag-writing operation splits filenames at the first ` - ` separator, updates Artist and Title in both ID3 versions, preserves other tags where possible, and creates independent backups before writing. ID3v1 has length/encoding limits. Tag edits cannot be undone through Explorer Ctrl+Z.
- Multiple selected MP3 files are passed in one invocation. File operations are not fully transactional; rollback is best-effort.

### GrooveClean

- MP3 input → `Artist - Title-clean.mp3`. Choose **320 kbps CBR** or **192 kbps CBR** in the English dialog before processing begins. FFmpeg decodes to temporary 32-bit floating-point WAV and encodes the cleaned MP3. The second lossy encoding is unavoidable; existing MP3 artifacts cannot be recovered. Standard metadata and attached cover artwork are mapped from the original through FFmpeg where supported; arbitrary/custom ID3 frames are not guaranteed to round-trip.
- WAV input → `Artist - Title-clean.wav`, keeping the sample rate, channel count and frame count. No bitrate dialog is needed.
- Only the final cleaned file is exposed in the source directory. The working WAVs, GrooveClean removed-audio file, report and verification files remain in a temporary directory on the same volume and are cleaned up after completion (best-effort). They are not published as separate files.
- Each result is checked before any originals are removed: the restored WAV must match the input frame count, sample rate and channel count; the encoded MP3 is fully decoded again and checked for those properties (within one MP3 frame of padding). Destination conflicts, read-only files, missing dependencies and changed input files cause an error rather than overwriting originals.
- For a multi-file selection, every result and an independent original backup are prepared first, then all cleaned results are published. Windows Shell `FOFX_RECYCLEONDELETE` moves the original WAV/MP3 files to the Recycle Bin at their original paths. If Windows warns that it cannot recycle a file, cancel rather than approving permanent deletion. If recycling or publication fails, the application attempts to restore missing originals from backups and remove published outputs. If recovery is incomplete, it retains backup/work folders and reports their paths. Successful recycling still occupies space until the Recycle Bin is emptied.
- GrooveClean 1.4.1 prints progress only to a terminal. A native Windows pseudoconsole (ConPTY) captures the actual processing percentage. The progress can pause until the next 61-second audio block completes; the GUI does not invent a timer-based percentage. Other phases display their status. The Windows runtime behavior of this updated terminal integration and batch recycling still needs local verification.

### Convert to MP3

- Supported inputs: `.flac`, `.wav`, `.aif` and `.aiff`. Choose **320 kbps CBR** or **192 kbps CBR** in the English dialog. The selection applies to every file in the batch.
- `Track.flac`, `Track.wav` or `Track.aiff` creates `Track.mp3` beside the source. **Original files are never modified or removed.** Existing MP3 files and duplicate destination names cause the entire batch to abort without overwriting anything.
- FFmpeg encodes directly using libmp3lame, retaining supported sample rates (32, 44.1 or 48 kHz) and mono/stereo; other rates are resampled to a compatible MPEG-1 rate, and audio with more than two channels is downmixed to stereo. Standard metadata and attached cover artwork are preserved where the MP3 format and FFmpeg support them; custom metadata may not round-trip. No GrooveClean processing is involved.
- FFprobe probes the complete selection before any output is created. Each converted MP3 is fully decoded for verification, and its bitrate, sample rate, channel count and duration are checked. All results are prepared in temporary directories, then published only when the entire batch succeeds. Target conflicts abort; publication rollback is best-effort. The original source files are always retained.
- The window displays genuine encoding progress from FFmpeg's processed audio time, not an elapsed-time estimate. Verification is displayed separately.
- Local runtime tests of the new Windows Explorer command, including mixed-format selection, are still required.

## Requirements

- Windows 10 version 1809 or later for ConPTY; Windows 11 is the target of existing Explorer testing.
- [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) to build; .NET 10 Desktop Runtime for the framework-dependent executable.
- Visual Studio C++ Build Tools, x64, for the COM bridge.
- TagLibSharp 2.3.0 (NuGet dependency).
- [GrooveClean](https://github.com/Booyaka101/grooveclean/releases): `grooveclean-win64.exe` or `grooveclean.exe` next to ExplorerAudioTools.exe, in PATH, or via `EXPLORERAUDIOTOOLS_GROOVECLEAN` (absolute executable path).
- [FFmpeg](https://ffmpeg.org/download.html) with the libmp3lame encoder for MP3 processing: `ffmpeg.exe` next to ExplorerAudioTools.exe, in PATH (for example via Scoop), or via `EXPLORERAUDIOTOOLS_FFMPEG` (absolute executable path). WAV-only cleanup does not require FFmpeg. Convert to MP3 also requires the companion `ffprobe.exe` (normally included in the FFmpeg distribution), located beside FFmpeg, beside ExplorerAudioTools.exe, in PATH, or via `EXPLORERAUDIOTOOLS_FFPROBE`.
- Dependencies are not downloaded automatically. The GrooveClean 1.4.1 Windows release contains a CPU-only runtime; `--device auto` allows compatible builds to select their own device.

## Build and install

From the repository root:

```powershell
dotnet publish .\src\ExplorerAudioTools\ExplorerAudioTools.csproj -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true
```

The executable is published to `src\ExplorerAudioTools\bin\Release\net10.0-windows\win-x64\publish\ExplorerAudioTools.exe`.

1. Run `Build-ShellBridge.cmd` to compile the native x64 bridge into the publish directory.
2. Run `Install-ExplorerAudioTools.cmd` to register the context menus for the current Windows user (no administrator rights required).
3. Right-click a supported audio file → Show more options → ExplorerAudioTools.

The installer resolves paths relative to its own directory. If you move the repository, rebuild or reinstall as required. Restart Explorer if the previously installed DLL is locked or the new PATH environment is not visible. The menu entries are registered under HKCU only.

For preview without modifying source files or creating outputs, from the publish directory:

```powershell
.\ExplorerAudioTools.exe --grooveclean --dry-run "C:\Music\Track.mp3" "C:\Music\Track2.wav"
```

For conversion preview:

```powershell
.\ExplorerAudioTools.exe --convert-to-mp3 --dry-run "C:\Music\Track.flac" "C:\Music\Other.aiff"
```

Use a single file or a batch, and test with copies before processing a music collection. Mixed-selection menu visibility in Explorer still needs testing.

## Uninstall

Run `Uninstall-ExplorerAudioTools.cmd`. It removes only the application's registry entries, not the program or audio files.

## License

MIT — see [LICENSE](LICENSE).
