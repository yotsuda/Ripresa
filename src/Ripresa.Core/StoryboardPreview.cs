using System.Text.Json;
using System.Text.Json.Nodes;

namespace Ripresa.Core;

// What an editor's preview needs of a storyboard: per format the timeline with
// the picture of every scene (the recorded frame, else the card the renderer
// draws) and the video rendered last; per scene its clauses and findings with
// their lines, so the preview can lead back to the text.
public static class StoryboardPreview
{
    // path: where the text is saved; without it there are no outputs to look for.
    public static JsonNode Build(string text, string? path = null)
    {
        var tree = Parser.Parse(text);
        var board = Model.Build(tree);
        int Line(int offset) => tree.LineColumn(offset).Line;
        int LineOf(SyntaxNode node) => Line(
            node.Tokens().FirstOrDefault(t => t.Kind != SyntaxKind.Trivia)?.Position ?? node.Position);

        var declared = board.Film is { Formats.Count: > 0 };
        IReadOnlyList<FilmFormat> formats = declared
            ? board.Film!.Formats : [new FilmFormat("default", "16:9", null, true)];
        var findings = Check.Run(tree).Select(d => (Line: Line(d.Start), Finding: (object)new
        {
            severity = d.Severity.ToString().ToLowerInvariant(),
            code = d.Code, message = d.Message, line = Line(d.Start),
        })).ToList();
        var ranges = board.Scenes
            .Select(s => (First: LineOf(s.Node), Last: Line(Math.Max(s.Node.Position, s.Node.End - 1)))).ToList();

        var sha256 = Freshness.StoryboardHash(text);
        var folder = path is null ? null : Outputs.Folder(path, board.Film?.Name ?? "(unnamed)");
        var frames = folder is null ? null : Path.Combine(folder, "frames");
        var events = folder is null ? null : ReadEvents(Path.Combine(folder, "events.jsonl"));

        return JsonSerializer.SerializeToNode(new
        {
            title = board.Film?.Title ?? board.Film?.Name,
            output = folder,
            formats = formats.Select(format =>
            {
                var timeline = Renderer.Compile(board, events, frames, declared ? format.Name : null);
                var shown = Enumerable.Range(0, board.Scenes.Count)
                    .Where(i => !declared || board.Scenes[i].InFormat(format.Name)).ToList();
                var (width, height) = format.Size;
                var video = folder is null ? null : Outputs.Video(folder, timeline.Film, format.Name);
                // Old: made from another text, or before a frame that is there now.
                var stale = video is not null && (video.StoryboardSha256 != sha256
                    || timeline.Scenes.SelectMany(s => new[] { s.FrameFile, s.ClipFile })
                        .Any(f => f is not null && File.GetLastWriteTimeUtc(f) > video.WrittenUtc));
                return new
                {
                    name = format.Name, aspect = format.Aspect, width, height, declared,
                    budgetSeconds = format.DurationSeconds, totalSeconds = timeline.TotalSeconds,
                    video = video is null ? null : new { file = FileOf(video.Path), stale },
                    shots = timeline.Scenes.Select((s, i) => new
                    {
                        scene = shown[i], start = s.StartSeconds, seconds = s.Seconds,
                        svg = Renderer.FrameSvg(timeline, s, width, height),
                        frame = FileOf(s.FrameFile), clip = s.ClipFile is not null,
                        // What the renderer adds to a frame: SceneEncoder.
                        caption = s.Caption,
                        captionSize = s.Caption is null ? 0 : SceneEncoder.FitSize(s.Caption, 40, width * 0.94),
                        camera = s.Camera?.Contains("push") == true ? "push"
                            : s.Camera?.Contains("pull") == true ? "pull" : null,
                    }),
                };
            }),
            scenes = board.Scenes.Select((s, i) => new
            {
                name = s.Name, line = ranges[i].First, lastLine = ranges[i].Last,
                clauses = s.Clauses.Select(c => new
                {
                    keyword = c.Keyword, text = c.RestText, line = LineOf(c.Node),
                }),
                findings = findings.Where(f => f.Line >= ranges[i].First && f.Line <= ranges[i].Last)
                    .Select(f => f.Finding),
            }),
            // Findings of the film, not of one scene.
            findings = findings.Where(f => !ranges.Any(r => f.Line >= r.First && f.Line <= r.Last))
                .Select(f => f.Finding),
        })!;
    }

    // version: the page loads a file anew when it was written again.
    private static object? FileOf(string? path) => path is null ? null
        : new { path, version = File.GetLastWriteTimeUtc(path).Ticks.ToString() };

    private static IReadOnlyList<CaptureEvent>? ReadEvents(string path)
    {
        try { return File.Exists(path) ? Freshness.ReadEvents(File.ReadAllText(path)) : null; }
        catch (Exception ex) when (ex is IOException or JsonException or InvalidOperationException) { return null; }
    }
}
