namespace Ripresa.Core;

// The sandbox: a copy of the storyboard folder that a shoot may change. The
// original is never touched, so a path that leads out of the copy is refused.
public static class Sandbox
{
    private static readonly StringComparison PathComparison =
        OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;

    // The full path of `path` inside the sandbox; throws when it leads out.
    public static string Resolve(string sandboxDirectory, string path)
    {
        var root = Normalize(sandboxDirectory);
        var full = Path.GetFullPath(Path.Combine(root, path));
        if (!SamePath(full, root)
            && !full.StartsWith(root + Path.DirectorySeparatorChar, PathComparison))
            throw new InvalidOperationException($"path leads out of the sandbox: {path}");
        return full;
    }

    // Copies the storyboard folder. The output folder and the sandbox itself may
    // lie inside it; neither is copied, or the copy would never end.
    public static void CopyTree(string source, string sandbox, string? outputDirectory = null)
    {
        Directory.CreateDirectory(sandbox);
        foreach (var file in Directory.GetFiles(source))
            File.Copy(file, Path.Combine(sandbox, Path.GetFileName(file)), overwrite: true);
        CopyDirectories(source, sandbox,
            // What was made from the storyboards is no part of the demo.
            dir => Path.GetFileName(dir) == Outputs.FolderName || SamePath(dir, sandbox) || (outputDirectory is not null && SamePath(dir, outputDirectory)));
    }

    private static void CopyDirectories(string source, string target, Func<string, bool> skip)
    {
        foreach (var dir in Directory.GetDirectories(source))
        {
            if (skip(dir)) continue;
            var copy = Path.Combine(target, Path.GetFileName(dir));
            Directory.CreateDirectory(copy);
            foreach (var file in Directory.GetFiles(dir))
                File.Copy(file, Path.Combine(copy, Path.GetFileName(file)), overwrite: true);
            CopyDirectories(dir, copy, skip);
        }
    }

    private static string Normalize(string path) =>
        Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));

    private static bool SamePath(string a, string b) =>
        string.Equals(Normalize(a), Normalize(b), PathComparison);
}
