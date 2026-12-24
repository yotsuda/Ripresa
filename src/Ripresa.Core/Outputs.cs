using System.Text.Json;

namespace Ripresa.Core;

// What `ripresa render` writes beside a video (<video>.render.json): which
// storyboard text it was made from, so a later text shows the video to be old.
// PreviewVideo is the same video with MP3 sound, for VS Code, whose webviews
// play no AAC; null when the video is silent.
public sealed record VideoManifest(string Film, string Format, string StoryboardSha256,
    string Video, string? PreviewVideo)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    // The video's file name without its extension. A film's name may hold what a file name may not
    // (`film <product>-feature`, a name not filled in yet).
    public static string NameFor(string film, string format) =>
        string.Concat($"{film}-{format}".Select(c => "<>:\"/\\|?*".Contains(c) || c < ' ' ? '-' : c));

    public static string PathFor(string videoPath) => Path.ChangeExtension(videoPath, ".render.json");

    public void Write(string videoPath) =>
        File.WriteAllText(PathFor(videoPath), JsonSerializer.Serialize(this, Json));

    // Null when there is none, or when it is being written right now.
    public static VideoManifest? Read(string path)
    {
        try { return JsonSerializer.Deserialize<VideoManifest>(File.ReadAllText(path), Json); }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { return null; }
    }
}

public sealed record RenderedVideo(string Path, DateTime WrittenUtc, string StoryboardSha256);

// Where the outputs of a storyboard are. The commands take any --out; an editor
// looks for `ripresa-out` beside the storyboard and in the folders above it.
public static class Outputs
{
    public const string FolderName = "ripresa-out";

    // The storyboard's own folder (ripresa-out/<file name>), or a ripresa-out that
    // holds this film; when there is neither, the own folder, to be made.
    public static string Folder(string storyboardPath, string film)
    {
        var full = Path.GetFullPath(storyboardPath);
        var home = Path.GetDirectoryName(full)!;
        var name = Path.GetFileNameWithoutExtension(full);
        var own = Path.Combine(home, FolderName, name);
        if (Directory.Exists(own)) return own;
        for (var dir = home; dir is not null; dir = Path.GetDirectoryName(dir))
        {
            var shared = Path.Combine(dir, FolderName);
            foreach (var candidate in new[] { Path.Combine(shared, name), shared })
                if (Holds(candidate, film)) return candidate;
        }
        return own;
    }

    // The newest video of a format: `render --format <name>` puts it into the
    // folder, `--format all` into a folder per format.
    public static RenderedVideo? Video(string folder, string film, string format)
    {
        RenderedVideo? newest = null;
        foreach (var dir in new[] { folder, Path.Combine(folder, format) })
        {
            var manifestPath = Path.Combine(dir, VideoManifest.NameFor(film, format) + ".render.json");
            if (!File.Exists(manifestPath) || VideoManifest.Read(manifestPath) is not { } manifest) continue;
            var video = Path.Combine(dir, manifest.PreviewVideo ?? manifest.Video);
            if (!File.Exists(video)) continue;
            var written = File.GetLastWriteTimeUtc(manifestPath);
            if (newest is null || written > newest.WrittenUtc)
                newest = new RenderedVideo(video, written, manifest.StoryboardSha256);
        }
        return newest;
    }

    private static bool Holds(string folder, string film)
    {
        if (!Directory.Exists(folder)) return false;
        try
        {
            var plan = Path.Combine(folder, "plan.json");
            if (File.Exists(plan))
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(plan));
                if (doc.RootElement.TryGetProperty("film", out var name) && name.GetString() == film) return true;
            }
            return Directory.EnumerateFiles(folder, "*.render.json", SearchOption.AllDirectories)
                .Any(path => VideoManifest.Read(path)?.Film == film);
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { return false; }
    }
}
