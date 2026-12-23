using System.Diagnostics;

namespace Ripresa.Core;

public sealed record ProcessResult(int ExitCode, string Output, string Error, bool TimedOut);

// Runs a command to its end and returns what it said. Both streams are read at
// the same time (a command that fills the one nobody reads would never end), and
// a command that takes too long is stopped with everything it started.
public static class Processes
{
    public static ProcessResult Run(string file, IEnumerable<string> arguments, TimeSpan timeout,
        string? workingDirectory = null, IReadOnlyDictionary<string, string>? environment = null)
    {
        var start = new ProcessStartInfo(file);
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        return Run(start, timeout, workingDirectory, environment);
    }

    // One command line, as typed into the system's shell.
    public static ProcessResult RunShell(string command, TimeSpan timeout,
        string? workingDirectory = null, IReadOnlyDictionary<string, string>? environment = null)
    {
        if (!OperatingSystem.IsWindows())
            return Run("/bin/sh", ["-c", command], timeout, workingDirectory, environment);
        // cmd reads its command line itself: with /s, what stands between the outer quotes, as it is.
        return Run(new ProcessStartInfo("cmd.exe", $"/d /s /c \"{command}\""), timeout, workingDirectory, environment);
    }

    private static ProcessResult Run(ProcessStartInfo start, TimeSpan timeout,
        string? workingDirectory, IReadOnlyDictionary<string, string>? environment)
    {
        start.UseShellExecute = false;
        start.RedirectStandardInput = start.RedirectStandardOutput = start.RedirectStandardError = true;
        if (workingDirectory is not null) start.WorkingDirectory = workingDirectory;
        foreach (var (name, value) in environment ?? new Dictionary<string, string>())
            start.Environment[name] = value;

        using var process = Process.Start(start)
            ?? throw new InvalidOperationException($"cannot start '{start.FileName}'");
        process.StandardInput.Close(); // nobody is there to answer a question
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit((int)timeout.TotalMilliseconds)
            || !Task.WaitAll([output, error], TimeSpan.FromSeconds(5)))
        {
            try { process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { } // it just ended
            return new ProcessResult(-1, output.IsCompletedSuccessfully ? output.Result : "",
                error.IsCompletedSuccessfully ? error.Result : "", TimedOut: true);
        }
        return new ProcessResult(process.ExitCode, output.Result, error.Result, TimedOut: false);
    }
}
