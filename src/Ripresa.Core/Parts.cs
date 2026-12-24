using System.Security.Cryptography;
using System.Text;

namespace Ripresa.Core;

// The picture of a film in parts, one file per scene, each kept under a name made
// from all that it is made of. After a change only the scenes that look different
// are drawn again; the rest is put together as it is.
//
// The moment in which the scene before melts away is a part of its own: it needs
// that scene's last picture, and nothing else of the two scenes needs the other.
public sealed class SceneParts(SceneEncoder encoder, Timeline timeline, string folder, string ffmpegVersion,
    Func<string, bool> ffmpeg)
{
    private const string X264 = "-c:v libx264 -crf 18 -pix_fmt yuv420p -color_primaries bt709 -color_trc bt709 " +
        "-colorspace bt709 -color_range tv -video_track_timescale 15360";

    private sealed record Part(string Key, string Arguments, bool HasLast);

    // A list of the parts for ffmpeg's concat, or null when one could not be made.
    public string? Make(Action<string> say)
    {
        Directory.CreateDirectory(folder);
        var count = timeline.Scenes.Count;
        // What the filters say is written down first: this part is not for many threads.
        var bodies = Enumerable.Range(0, count).Select(Body).ToList();
        if (!Draw(bodies, say)) return null;
        var melts = Enumerable.Range(0, count).Select(i => MeltFrames(i) > 0 ? Melting(i, bodies[i - 1]) : null).ToList();
        if (!Draw(melts, _ => { })) return null;

        var inOrder = melts.Zip(bodies, (melt, body) => new[] { melt, body }).SelectMany(p => p).OfType<Part>().ToList();
        var used = inOrder.Select(p => p.Key).ToHashSet();
        foreach (var file in Directory.GetFiles(folder, "*part-*"))
            if (!used.Contains(Path.GetFileNameWithoutExtension(file))) File.Delete(file);
        var list = Path.Combine(folder, "parts.txt");
        File.WriteAllLines(list, inOrder.Select(p => $"file '{p.Key}.mp4'"));
        return list;
    }

    private int MeltFrames(int index) => !SceneEncoder.GoesOn(timeline, index) ? 0
        : Math.Min(SceneEncoder.MeltFrames, SceneEncoder.Frames(timeline.Scenes[index]) - 1);

    private Part Body(int index)
    {
        var scene = timeline.Scenes[index];
        var hasLast = SceneEncoder.GoesOn(timeline, index + 1);
        var filters = encoder.Filters(index, timeline) +
            $";[v]trim=start_frame={MeltFrames(index)}:end_frame={SceneEncoder.Frames(scene)},setpts=PTS-STARTPTS[part]";
        return New(filters, encoder.Input(scene), [scene.ClipFile ?? scene.FrameFile], hasLast);
    }

    private Part Melting(int index, Part before)
    {
        var scene = timeline.Scenes[index];
        var last = PathOf(before.Key, ".png");
        var filters = encoder.MeltingFilters(index, timeline) + $";[v]trim=end_frame={MeltFrames(index)}[part]";
        return New(filters, $"{encoder.Input(scene)}-i \"{last}\" ", [scene.ClipFile ?? scene.FrameFile, last], false);
    }

    private Part New(string filters, string inputs, IEnumerable<string?> files, bool hasLast)
    {
        // A file counts by what is in it, not by where it is. A drawn scene has no
        // file, and its input says all there is.
        var made = new StringBuilder($"{ffmpegVersion}\n{X264}\n{filters}\n");
        foreach (var file in files)
            made.Append(file is null ? inputs : Hash(File.ReadAllBytes(file))).Append('\n');
        var key = "part-" + Hash(Encoding.UTF8.GetBytes(made.ToString()))[..24];
        return new Part(key, $"-y {inputs}-filter_complex \"{filters}\" -map \"[part]\" {X264} \"{PathOf("making-" + key, ".mp4")}\"" +
            (hasLast ? $" -map \"[last]\" -frames:v 1 -update 1 \"{PathOf("making-" + key, ".png")}\"" : ""), hasLast);
    }

    private bool Draw(IReadOnlyList<Part?> parts, Action<string> say)
    {
        var missing = parts.Select((part, i) => (part, i)).Where(p => p.part is { } part && !IsThere(part)).ToList();
        say(missing.Count == 0 ? "no scene looks different" : missing.Count == parts.Count ? $"drawing {parts.Count} scenes"
            : "drawing again: " + string.Join(", ", missing.Select(p => timeline.Scenes[p.i].Name)));
        var good = true;
        // Two scenes that are the same are one part.
        Parallel.ForEach(missing.Select(p => p.part!).DistinctBy(p => p.Key),
            new ParallelOptions { MaxDegreeOfParallelism = Math.Clamp(Environment.ProcessorCount / 4, 1, 4) },
            (part, state) =>
            {
                if (!ffmpeg(part.Arguments)) { good = false; state.Stop(); return; }
                // It has its name only when it is complete; the film's part comes last.
                foreach (var kind in part.HasLast ? new[] { ".png", ".mp4" } : [".mp4"])
                    File.Move(PathOf("making-" + part.Key, kind), PathOf(part.Key, kind), overwrite: true);
            });
        return good;
    }

    private bool IsThere(Part part) => File.Exists(PathOf(part.Key, ".mp4")) && (!part.HasLast || File.Exists(PathOf(part.Key, ".png")));

    private string PathOf(string name, string kind) => Path.GetFullPath(Path.Combine(folder, name + kind));

    private static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
}
