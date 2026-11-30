using System.Diagnostics;
using System.IO;
using System.Text.RegularExpressions;

namespace SlideColours.Services;

/// <summary>
/// Creates the "Slide Colours" port through the Windows MIDI Services console.
///
/// A MIDI 2 loopback is a pair. Proclaim sends to the A side and this app listens on the B side,
/// which is the same cable as the pair made by hand in Loopback Setup. The single-name virtual
/// device needs the MIDI Services .NET projection, and that projection only builds for .NET 10.
/// This app is .NET 8, so the console tool — already how that pair gets made — is the creator.
/// </summary>
public static partial class MidiLoopback
{
    public const string RootName = "Slide Colours";
    public const string SendPortName = "Slide Colours (A)";
    public const string ListenPortName = "Slide Colours (B)";

    private const string UniqueId = "slidecolours";

    public static bool ToolsAvailable => FindConsole() != null;

    /// <summary>True when a pair with this root name is already in the service.</summary>
    public static bool PairExists()
    {
        if (FindConsole() is not { } exe)
            return false;
        string output = Run(exe, "loopback", "list");
        return output.Contains(SendPortName, StringComparison.Ordinal)
            && output.Contains(ListenPortName, StringComparison.Ordinal);
    }

    /// <summary>
    /// Makes sure the pair exists. A pair the user already saved, with the same names, is left
    /// alone. Returns false when the console is missing or the service refused to create one.
    /// </summary>
    public static bool Ensure(out bool created, out string? error)
    {
        created = false;
        error = null;

        if (FindConsole() is not { } exe)
        {
            error = "Windows MIDI Services tools aren't installed, so the Slide Colours port can't be created. Listen on an existing port instead.";
            return false;
        }

        if (PairExists())
            return true;

        string output = Run(exe, "loopback", "create",
            "--root-name", RootName,
            "--unique-identifier", UniqueId,
            "--save-to-config");

        if (PairExists())
        {
            created = true;
            return true;
        }

        string detail = string.IsNullOrWhiteSpace(output) ? "The MIDI service didn't create the port." : output.Trim();
        error = "Couldn't create the Slide Colours port. " + detail;
        return false;
    }

    /// <summary>Removes the pair this app created, including the saved copy. No-op when it's already gone.</summary>
    public static void Remove()
    {
        if (FindConsole() is not { } exe)
            return;

        string output = Run(exe, "loopback", "list");
        foreach (string line in output.Split('\n'))
        {
            if (!line.Contains(SendPortName, StringComparison.Ordinal))
                continue;
            Match match = GuidPattern().Match(line);
            if (!match.Success)
                continue;
            Run(exe, "loopback", "remove", "--association-id", match.Value, "--save-to-config");
            return;
        }
    }

    private static string? FindConsole()
    {
        string programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        string candidate = Path.Combine(programFiles, "Windows MIDI Services", "Tools", "midi.exe");
        if (File.Exists(candidate))
            return candidate;

        string x86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        candidate = Path.Combine(x86, "Windows MIDI Services", "Tools", "midi.exe");
        return File.Exists(candidate) ? candidate : null;
    }

    private static string Run(string exe, params string[] args)
    {
        try
        {
            var start = new ProcessStartInfo(exe)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            foreach (string arg in args)
                start.ArgumentList.Add(arg);

            using var process = Process.Start(start);
            if (process == null)
                return "";

            // Drain both pipes before waiting. Reading after WaitForExit deadlocks once a pipe fills.
            Task<string> stdout = process.StandardOutput.ReadToEndAsync();
            Task<string> stderr = process.StandardError.ReadToEndAsync();
            if (!process.WaitForExit(8000))
            {
                try { process.Kill(entireProcessTree: true); } catch { /* already gone */ }
                return "The MIDI console didn't answer.";
            }

            return stdout.Result + stderr.Result;
        }
        catch (Exception ex)
        {
            return ex.Message;
        }
    }

    [GeneratedRegex(@"\{[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}\}")]
    private static partial Regex GuidPattern();
}
