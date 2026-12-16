using System.Diagnostics;
using System.Text;

namespace ThixCleaner.Core.Infrastructure;

/// <summary>What a program printed and how it ended.</summary>
public sealed record ProcessResult(int ExitCode, string Output, string Error)
{
    public bool Succeeded => ExitCode == 0;

    /// <summary>The error output, or the output when there is none (for messages).</summary>
    public string Message => (Error.Trim().Length > 0 ? Error : Output).Trim();
}

/// <summary>
/// Runs the programs ThixCleaner steers (winget, brew, mas, ipconfig, osascript, launchctl, mdfind) without a window: the output line by line for progress, all of it
/// for the result. Some Windows programs write UTF-16 instead of UTF-8: the output is
/// decoded by what it is (<see cref="Decode"/>). Tests replace the runner (<see cref="ForTests"/>).
/// </summary>
internal static class ProcessRunner
{
    /// <summary>How long the output may still come after the program ended (a child that kept the pipe open must not hang the caller).</summary>
    private static readonly TimeSpan OutputGrace = TimeSpan.FromSeconds(5);

    /// <summary>Tests: answers instead of real programs (file, arguments → result).</summary>
    internal static Func<string, IReadOnlyList<string>, ProcessResult>? ForTests { get; set; }

    public static async Task<ProcessResult> RunAsync(string fileName, IReadOnlyList<string> arguments, Action<string>? onLine = null, string? standardInput = null,
        IReadOnlyDictionary<string, string>? environment = null, string? workingDirectory = null, CancellationToken cancellationToken = default)
    {
        if (ForTests is { } fake)
        {
            var result = fake(fileName, arguments);
            foreach (var line in result.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries))
            {
                onLine?.Invoke(line.TrimEnd('\r'));
            }

            return result;
        }

        var startInfo = new ProcessStartInfo(fileName)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = standardInput is not null,
            CreateNoWindow = true,
        };
        if (workingDirectory is not null)
        {
            startInfo.WorkingDirectory = workingDirectory;
        }

        foreach (var argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        foreach (var (name, value) in environment ?? new Dictionary<string, string>())
        {
            startInfo.Environment[name] = value;
        }

        var output = new StringBuilder();
        var error = new StringBuilder();
        using var process = new Process { StartInfo = startInfo };
        try
        {
            process.Start();
        }
        catch (System.ComponentModel.Win32Exception exception)
        {
            return new ProcessResult(-1, "", F("{0} wurde nicht gefunden ({1}).", "{0} was not found ({1}).", Path.GetFileName(fileName), exception.Message));
        }

        // every await in here goes on without the caller's thread (ConfigureAwait(false)): a caller may block that thread waiting for the result
        var reading = Task.WhenAll(
            Task.Run(() => PumpAsync(process.StandardOutput.BaseStream, output, onLine), CancellationToken.None),
            Task.Run(() => PumpAsync(process.StandardError.BaseStream, error, onLine), CancellationToken.None));
        try
        {
            if (standardInput is not null)
            {
                await WriteInputAsync(process, standardInput, cancellationToken).ConfigureAwait(false);
            }

            await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            try
            {
                process.Kill(entireProcessTree: true);
            }
            catch (InvalidOperationException)
            {
            }

            throw;
        }

        // the output of a program that ended is read to its end (a child that keeps the pipe open gets a few seconds)
        await Task.WhenAny(reading, Task.Delay(OutputGrace, CancellationToken.None)).ConfigureAwait(false);
        lock (output)
        {
            lock (error)
            {
                return new ProcessResult(process.ExitCode, output.ToString(), error.ToString());
            }
        }
    }

    /// <summary>
    /// Hands the text to the program's standard input. A program that ends before it read everything (it refused the input) closes the pipe:
    /// that is no failure of ThixCleaner – its exit code and error output say why, so the caller gets them as the result.
    /// </summary>
    private static async Task WriteInputAsync(Process process, string standardInput, CancellationToken cancellationToken)
    {
        try
        {
            await process.StandardInput.WriteAsync(standardInput.AsMemory(), cancellationToken).ConfigureAwait(false);
            await process.StandardInput.FlushAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (IOException)
        {
            // the program stopped reading
        }

        try
        {
            process.StandardInput.Close();
        }
        catch (IOException)
        {
            // the program stopped reading: closing flushes into a broken pipe
        }
    }

    /// <summary>Reads a stream of the program to its end: decoded by <see cref="Decode"/>'s rule, cut into lines.</summary>
    private static async Task PumpAsync(Stream stream, StringBuilder all, Action<string>? onLine)
    {
        var buffer = new byte[4096];
        var line = new StringBuilder();
        Decoder? decoder = null;
        char[] chars = [];
        try
        {
            int read;
            while ((read = await stream.ReadAsync(buffer).ConfigureAwait(false)) > 0)
            {
                var offset = 0;
                if (decoder is null)
                {
                    var encoding = Sniff(buffer.AsSpan(0, read), out offset);
                    decoder = encoding.GetDecoder();
                    chars = new char[encoding.GetMaxCharCount(buffer.Length)];
                }

                var count = decoder.GetChars(buffer, offset, read - offset, chars, 0);
                for (var index = 0; index < count; index++)
                {
                    if (chars[index] == '\n')
                    {
                        Emit(line, all, onLine);
                    }
                    else
                    {
                        line.Append(chars[index]);
                    }
                }
            }
        }
        catch (Exception exception) when (exception is IOException or ObjectDisposedException)
        {
            // the pipe went away with the program
        }

        if (line.Length > 0)
        {
            Emit(line, all, onLine);
        }
    }

    private static void Emit(StringBuilder line, StringBuilder all, Action<string>? onLine)
    {
        var text = line.ToString().TrimEnd('\r');
        line.Clear();
        lock (all)
        {
            all.Append(text).Append('\n');
        }

        onLine?.Invoke(text);
    }

    /// <summary>
    /// The text of a program's output: UTF-16 (little endian) when it starts with its byte order mark or its first character has a zero high
    /// byte; UTF-8 when it is valid UTF-8; else (Windows) the code page of the console – schtasks, ipconfig and other tools of Windows write
    /// that (850 on a German Windows: "Nächste Laufzeit", "C:\Users\Jürgen").
    /// </summary>
    internal static string Decode(ReadOnlySpan<byte> bytes, int? oemCodePage = null)
    {
        var encoding = Sniff(bytes, out var offset, oemCodePage);
        return encoding.GetString(bytes[offset..]);
    }

    private static Encoding Sniff(ReadOnlySpan<byte> start, out int byteOrderMark, int? oemCodePage = null)
    {
        if (start.Length >= 2 && start[0] == 0xFF && start[1] == 0xFE)
        {
            byteOrderMark = 2;
            return Encoding.Unicode;
        }

        if (start.Length >= 3 && start[0] == 0xEF && start[1] == 0xBB && start[2] == 0xBF)
        {
            byteOrderMark = 3;
            return Encoding.UTF8;
        }

        byteOrderMark = 0;
        if (start.Length >= 2 && start[0] != 0 && start[1] == 0)
        {
            return Encoding.Unicode;
        }

        // the chunk may end in the middle of a character: only what lies before its last ASCII byte decides
        var lastAscii = start.LastIndexOfAnyInRange((byte)0, (byte)0x7F);
        var decided = lastAscii < 0 ? start : start[..(lastAscii + 1)];
        if (System.Text.Unicode.Utf8.IsValid(decided))
        {
            return Encoding.UTF8;
        }

        return OemEncoding(oemCodePage) ?? Encoding.UTF8;
    }

    /// <summary>The OEM code page of the console (Windows), null when it is UTF-8 or unknown.</summary>
    private static Encoding? OemEncoding(int? codePage)
    {
        var page = codePage ?? (OperatingSystem.IsWindows() ? (int)GetOEMCP() : 0);
        if (page is 0 or 65001)
        {
            return null;
        }

        try
        {
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
            return Encoding.GetEncoding(page);
        }
        catch (Exception exception) when (exception is ArgumentException or NotSupportedException)
        {
            return null;
        }
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll")]
    private static extern uint GetOEMCP();

    /// <summary>The full path of a program: the first of <paramref name="candidates"/> that exists, else the first one found in PATH, else null.</summary>
    public static string? Find(string name, params string[] candidates)
    {
        foreach (var candidate in candidates)
        {
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }

        var extensions = OperatingSystem.IsWindows() ? new[] { ".exe", ".cmd", "" } : [""];
        foreach (var folder in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            foreach (var extension in extensions)
            {
                var path = Path.Combine(folder.Trim(), name + extension);
                if (File.Exists(path))
                {
                    return path;
                }
            }
        }

        return null;
    }
}
