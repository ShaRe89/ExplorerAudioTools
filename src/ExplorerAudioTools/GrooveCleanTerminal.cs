using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32.SafeHandles;

namespace ExplorerAudioTools;

// GrooveClean 1.4.1 suppresses progress when stderr is redirected to a normal
// pipe. Windows ConPTY supplies a real console without opening a console window.
internal static class GrooveCleanTerminal
{
    private const uint ExtendedStartupInfoPresent = 0x00080000;
    private const int PseudoConsoleAttribute = 0x00020016;
    private const uint Infinite = 0xffffffff;

    internal static void Run(string executable, string[] arguments, Action<double> progress)
    {
        SafeFileHandle? inputRead = null, inputWrite = null, outputRead = null, outputWrite = null;
        IntPtr console = IntPtr.Zero, attributes = IntPtr.Zero;
        var initialized = false;
        ProcessInformation process = default;
        Task? reader = null;
        var terminal = new TerminalText(progress);
        uint exitCode = 1;
        try
        {
            Check(CreatePipe(out inputRead, out inputWrite, IntPtr.Zero, 0));
            Check(CreatePipe(out outputRead, out outputWrite, IntPtr.Zero, 0));
            var hr = CreatePseudoConsole(new Coord { X = 160, Y = 40 }, inputRead, outputWrite, 0, out console);
            if (hr < 0) Marshal.ThrowExceptionForHR(hr);
            IntPtr size = IntPtr.Zero;
            InitializeProcThreadAttributeList(IntPtr.Zero, 1, 0, ref size);
            if (size == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error());
            attributes = Marshal.AllocHGlobal(size);
            Check(InitializeProcThreadAttributeList(attributes, 1, 0, ref size));
            initialized = true;
            Check(UpdateProcThreadAttribute(attributes, 0, (IntPtr)PseudoConsoleAttribute, console,
                (IntPtr)IntPtr.Size, IntPtr.Zero, IntPtr.Zero));
            var startup = new StartupInfoEx { Info = new StartupInfo { Cb = Marshal.SizeOf<StartupInfoEx>() }, Attributes = attributes };
            var command = new StringBuilder(string.Join(" ", new[] { executable }.Concat(arguments).Select(Quote)));

            // Drain output on another thread during execution AND during ClosePseudoConsole.
            // Older Windows versions can deadlock if the output pipe is not drained.
            var captured = outputRead ?? throw new IOException("Could not open the terminal output pipe.");
            reader = Task.Factory.StartNew(() =>
            {
                try
                {
                    using var stream = new FileStream(captured, FileAccess.Read, 4096, false);
                    using var text = new StreamReader(stream, Encoding.UTF8, false);
                    var buffer = new char[4096];
                    int count;
                    while ((count = text.Read(buffer, 0, buffer.Length)) > 0)
                        terminal.Append(buffer.AsSpan(0, count));
                }
                catch (IOException) { /* ConPTY closes the stream when the session ends. */ }
                finally { terminal.Finish(); captured.Dispose(); }
            }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
            outputRead = null; // the reader owns this handle
            Check(CreateProcessW(executable, command, IntPtr.Zero, IntPtr.Zero, false,
                ExtendedStartupInfoPresent, IntPtr.Zero, Path.GetDirectoryName(executable)!, ref startup, out process));
            inputRead.Dispose(); inputRead = null;
            outputWrite.Dispose(); outputWrite = null;
            if (WaitForSingleObject(process.Process, Infinite) != 0)
                throw new Win32Exception(Marshal.GetLastWin32Error());
            Check(GetExitCodeProcess(process.Process, out exitCode));
        }
        finally
        {
            inputRead?.Dispose(); outputWrite?.Dispose(); inputWrite?.Dispose(); outputRead?.Dispose();
            // Closing the session releases its output pipe. Keep the reader alive until EOF.
            if (console != IntPtr.Zero) ClosePseudoConsole(console);
            try { reader?.GetAwaiter().GetResult(); }
            finally
            {
                if (process.Thread != IntPtr.Zero) CloseHandle(process.Thread);
                if (process.Process != IntPtr.Zero) CloseHandle(process.Process);
                if (initialized) DeleteProcThreadAttributeList(attributes);
                if (attributes != IntPtr.Zero) Marshal.FreeHGlobal(attributes);
            }
        }
        if (exitCode != 0)
            throw new IOException($"GrooveClean failed (exit code {exitCode})." + Environment.NewLine + terminal.Log);
    }

    private static void Check(bool success)
    {
        if (!success) throw new Win32Exception(Marshal.GetLastWin32Error());
    }

    // CreateProcessW requires a Windows command-line string, not a string array.
    private static string Quote(string argument)
    {
        var result = new StringBuilder("\"");
        var slashes = 0;
        foreach (var ch in argument)
        {
            if (ch == '\\') { slashes++; continue; }
            result.Append('\\', ch == '"' ? slashes * 2 + 1 : slashes);
            result.Append(ch);
            slashes = 0;
        }
        return result.Append('\\', slashes * 2).Append('"').ToString();
    }

    // The console can send a full CR-overwritten line or cursor-positioned
    // updates. Keep the current rendered line, including partially updated
    // columns, and recognize only GrooveClean's leading NN.N% progress line.
    private sealed class TerminalText(Action<double> progress)
    {
        private readonly StringBuilder line = new();
        private readonly StringBuilder sequence = new();
        private readonly Queue<string> log = new();
        private int column, row, state;
        private double lastPercent = -1;
        private static readonly Regex Percent = new(@"^\s*(\d{1,3}\.\d)%", RegexOptions.CultureInvariant);
        internal string Log => string.Join(Environment.NewLine, log);

        internal void Append(ReadOnlySpan<char> data)
        {
            foreach (var ch in data)
            {
                if (state == 1)
                {
                    state = ch == '[' ? 2 : ch == ']' ? 3 : 0;
                    sequence.Clear();
                    continue;
                }
                if (state == 2)
                {
                    if (ch is >= '@' and <= '~') { ApplyCsi(ch); state = 0; }
                    else if (sequence.Length < 64) sequence.Append(ch);
                    continue;
                }
                if (state == 3) { if (ch == '\a') state = 0; else if (ch == '\x1b') state = 4; continue; }
                if (state == 4) { state = ch == '\\' ? 0 : 3; continue; }
                switch (ch)
                {
                    case '\x1b': state = 1; break;
                    case '\r': EmitProgress(); column = 0; break;
                    case '\n': FinishLine(); row++; break;
                    case '\b': column = Math.Max(0, column - 1); break;
                    default:
                        if (ch < ' ' || column >= 4096) break;
                        while (line.Length <= column) line.Append(' ');
                        line[column++] = ch;
                        break;
                }
            }
            EmitProgress();
        }

        private void ApplyCsi(char command)
        {
            var parts = sequence.ToString().Split(';');
            int Param(int index, int fallback = 1) => index < parts.Length && int.TryParse(parts[index], out var value) && value >= 0
                ? Math.Min(value, 4096) : fallback;
            switch (command)
            {
                case 'H': case 'f':
                    var nextRow = Math.Max(0, Param(0) - 1);
                    if (nextRow != row) FinishLine();
                    row = nextRow; column = Math.Max(0, Param(1) - 1); break;
                case 'G': case '`': column = Math.Max(0, Param(0) - 1); break;
                case 'C': column = Math.Min(4096, column + Param(0)); break;
                case 'D': column = Math.Max(0, column - Param(0)); break;
                case 'A': FinishLine(); row = Math.Max(0, row - Param(0)); break;
                case 'B': FinishLine(); row += Param(0); break;
                case 'E': FinishLine(); row += Param(0); break;
                case 'F': FinishLine(); row = Math.Max(0, row - Param(0)); break;
                case 'J': FinishLine(); break;
                case 'K':
                    if (Param(0, 0) == 2) line.Clear();
                    else if (Param(0, 0) == 0 && column < line.Length) line.Length = column;
                    else if (Param(0, 0) == 1) for (var i = 0; i <= column && i < line.Length; i++) line[i] = ' ';
                    break;
            }
        }

        private void EmitProgress()
        {
            var match = Percent.Match(line.ToString());
            if (!match.Success || !double.TryParse(match.Groups[1].Value, NumberStyles.AllowDecimalPoint,
                    CultureInfo.InvariantCulture, out var value) || value <= lastPercent || value > 100) return;
            lastPercent = value;
            progress(value);
        }

        private void FinishLine()
        {
            EmitProgress();
            var text = line.ToString().Trim();
            if (text.Length != 0 && !Percent.IsMatch(text))
            {
                log.Enqueue(text);
                while (log.Count > 30) log.Dequeue();
            }
            line.Clear(); column = 0;
        }
        internal void Finish() => FinishLine();
    }

    [StructLayout(LayoutKind.Sequential)] private struct Coord { public short X, Y; }
    [StructLayout(LayoutKind.Sequential)] private struct StartupInfo
    {
        public int Cb;
        public IntPtr Reserved, Desktop, Title;
        public uint X, Y, XSize, YSize, XCountChars, YCountChars, FillAttribute, Flags;
        public ushort ShowWindow, Reserved2Size;
        public IntPtr Reserved2, StdInput, StdOutput, StdError;
    }
    [StructLayout(LayoutKind.Sequential)] private struct StartupInfoEx { public StartupInfo Info; public IntPtr Attributes; }
    [StructLayout(LayoutKind.Sequential)] private struct ProcessInformation { public IntPtr Process, Thread; public uint ProcessId, ThreadId; }

    [DllImport("kernel32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreatePipe(out SafeFileHandle read, out SafeFileHandle write, IntPtr security, uint size);
    [DllImport("kernel32.dll")] private static extern int CreatePseudoConsole(Coord size, SafeFileHandle input, SafeFileHandle output, uint flags, out IntPtr console);
    [DllImport("kernel32.dll")] private static extern void ClosePseudoConsole(IntPtr console);
    [DllImport("kernel32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool InitializeProcThreadAttributeList(IntPtr list, int count, uint flags, ref IntPtr size);
    [DllImport("kernel32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UpdateProcThreadAttribute(IntPtr list, uint flags, IntPtr attribute, IntPtr value, IntPtr size, IntPtr previous, IntPtr returnSize);
    [DllImport("kernel32.dll")] private static extern void DeleteProcThreadAttributeList(IntPtr list);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreateProcessW(string application, StringBuilder command, IntPtr processAttributes, IntPtr threadAttributes,
        [MarshalAs(UnmanagedType.Bool)] bool inheritHandles, uint creationFlags, IntPtr environment, string directory,
        ref StartupInfoEx startup, out ProcessInformation process);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern uint WaitForSingleObject(IntPtr handle, uint timeout);
    [DllImport("kernel32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool GetExitCodeProcess(IntPtr process, out uint exitCode);
    [DllImport("kernel32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool CloseHandle(IntPtr handle);
}
