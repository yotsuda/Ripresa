using System.Text.Json.Nodes;
using Ripresa.Core;

// Self-test console app: no test-framework dependency, exits non-zero on failure.

var failures = 0;
void Assert(bool condition, string name)
{
    Console.WriteLine($"{(condition ? "ok  " : "FAIL")} {name}");
    if (!condition) failures++;
}

const string sample = """
# comment line
film demo
  title "Demo"
  promise "It works"
  seed 42
  format loop 16:9 9s silent

scene open 4s
  claim "It opens"
  show grid
  caption "開く"
  expect check passes

scene close 5s
  claim "It closes"
  show title
  caption "閉じる"
  expect title visible
""";

// Red-green tree is full-fidelity.
var tree = Parser.Parse(sample);
Assert(tree.Root.ToFullText() == sample, "tree round-trips source exactly");
Assert(tree.Root.Width == sample.Length, "root width equals source length");

// Red nodes carry parent and position; green nodes do not.
var sceneNode = tree.Root.Children().First(n => n.Kind == SyntaxKind.SceneDecl);
Assert(sceneNode.Parent?.Kind == SyntaxKind.CompilationUnit, "red node knows its parent");
Assert(sample[sceneNode.Position..].StartsWith("scene open"), "red node position is absolute");

// Model extraction.
var board = Model.Build(tree);
Assert(board.Film?.Title == "Demo", "film title");
Assert(board.Scenes.Count == 2 && board.Scenes[0].DurationSeconds == 4, "scenes and durations");
Assert(board.Film?.Formats[0].Aspect == "16:9", "format aspect");

// Clean sample passes check.
Assert(Check.Run(tree).Count == 0, "clean storyboard has no diagnostics");

// Claim without expect is an error.
var noExpect = Parser.Parse(sample.Replace("  expect check passes\n", ""));
Assert(Check.Run(noExpect).Any(d => d.Code == "ripresa140" && d.Severity == Severity.Error),
    "claim without expect errors");

// Duplicate scene names error.
var dup = Parser.Parse(sample.Replace("scene close", "scene open"));
Assert(Check.Run(dup).Any(d => d.Code == "ripresa110"), "duplicate scene name errors");

// Caption too long for the scene warns.
var fast = Parser.Parse(sample.Replace("caption \"開く\"",
    "caption \"これは四秒ではとても読み切れないくらい長い字幕で、視聴者は置いていかれてしまいます。誰も読めません\""));
Assert(Check.Run(fast).Any(d => d.Code == "ripresa150"), "unreadable caption warns");

// Secrets must not be filmed.
var secret = Parser.Parse(sample.Replace("show grid", "do type \"password=hunter2\""));
Assert(Check.Run(secret).Any(d => d.Code == "ripresa160"), "secret in a clause errors");
foreach (var typed in new[] { "api key: abc123", "here is sk-abcdefghijklmnopqrstuvwxyz123456" })
    Assert(Check.Run(Parser.Parse(sample.Replace("show grid", $"do type \"{typed}\""))).Any(d => d.Code == "ripresa160"),
        $"secret errors: {typed}");
// A prompt that asks for one, and a value shown as asterisks, are not secrets.
foreach (var shown in new[] { "API key: ", "password: ********" })
    Assert(!Check.Run(Parser.Parse(sample.Replace("show grid", $"caption \"{shown}\""))).Any(d => d.Code == "ripresa160"),
        $"no secret: {shown}");

// Unknown clause errors, unknown text never crashes the parser.
var unknown = Parser.Parse("scene x 1s\n  frobnicate the thing\n");
Assert(Check.Run(unknown).Any(d => d.Code == "ripresa120"), "unknown clause errors");
Assert(Parser.Parse("!!! ???\n").Root.ToFullText() == "!!! ???\n", "garbage still round-trips");

// Duration budget mismatch warns.
var over = Parser.Parse(sample.Replace("9s silent", "30s silent"));
Assert(Check.Run(over).Any(d => d.Code == "ripresa170"), "format budget mismatch warns");


// Capture plan: steps in scene order, timing accumulates.
var shootBoard = Model.Build(Parser.Parse("""
film demo
  title "Demo"
  promise "It works"
  format loop 16:9 9s silent
scene open 4s
  claim "It opens"
  do vscode.open "demo/access.log"
  show grid
  caption "開く"
  expect rows > 2
scene place 5s
  claim "Place the book"
  do copy "demo/investigation.soro" to "demo/logs/"
  caption "置くだけ"
  expect title visible
"""));
var plan = CapturePlanner.Compile(shootBoard);
Assert(plan.Steps.Count == 7 && plan.TotalSeconds == 9, "plan steps and total time");
Assert(plan.Steps[0].Action == "vscode.open" && plan.Steps[4].SceneStartSeconds == 4,
    "plan order and scene timing");
Assert(plan.ToJson().Contains("\"film\": \"demo\""), "plan serialises to JSON");

// Dry run mutates nothing and leaves expects pending.
var tmp = Directory.CreateDirectory(
    Path.Combine(Path.GetTempPath(), "ripresa-test-" + Guid.NewGuid().ToString("N"))).FullName;
Directory.CreateDirectory(Path.Combine(tmp, "demo", "logs"));
File.WriteAllText(Path.Combine(tmp, "demo", "access.log"), "a\nb\nc\n");
File.WriteAllText(Path.Combine(tmp, "demo", "investigation.soro"), "# book\n");
var dry = CaptureRunner.Run(plan, new DryRunAdapter(tmp));
Assert(dry.Completed && !File.Exists(Path.Combine(tmp, "demo", "logs", "investigation.soro")),
    "dry run completes without mutating");
Assert(dry.Events.Any(e => e.Kind == "expect" && e.Message.StartsWith("pending")),
    "dry run leaves expects pending");

// Real shoot performs file actions and evaluates observable expects.
var real = CaptureRunner.Run(plan, new FileSystemAdapter(tmp));
Assert(real.Completed && File.Exists(Path.Combine(tmp, "demo", "logs", "investigation.soro")),
    "real shoot copies the book");
Assert(real.Events.Any(e => e.Message.Contains("rows = 3")), "rows expect is evaluated");
Assert(real.ToJsonLines().Split('\n').Length == plan.Steps.Count, "event log has one line per step");

// An expect the adapter cannot observe stops the shoot; it never passes silently.
var unobservable = CapturePlanner.Compile(Model.Build(Parser.Parse("""
film demo
  title "Demo"
  promise "It works"
  format loop 16:9 4s silent
scene open 4s
  claim "It opens"
  show grid
  caption "開く"
  expect check passes
  show title
""")));
var stopped = CaptureRunner.Run(unobservable, new FileSystemAdapter(tmp));
Assert(!stopped.Completed && stopped.Events.Count == 3,
    "unobservable expect stops the shoot");

// Unknown actions are refused, not filmed.
var unknownAction = CapturePlanner.Compile(Model.Build(Parser.Parse(
    "scene x 1s\n  claim \"x\"\n  do frobnicate \"y\"\n  caption \"x\"\n  expect title visible\n")));
Assert(!CaptureRunner.Run(unknownAction, new DryRunAdapter(tmp)).Completed,
    "unknown action refused in dry run");
Directory.Delete(tmp, recursive: true);


// Soro adapter: product expects are observed through the probe, and a file
// change invalidates the previous observation.
var soroTmp = Directory.CreateDirectory(
    Path.Combine(Path.GetTempPath(), "ripresa-soro-" + Guid.NewGuid().ToString("N"))).FullName;
Directory.CreateDirectory(Path.Combine(soroTmp, "demo", "logs"));
File.WriteAllText(Path.Combine(soroTmp, "demo", "logs", "access.log"), "a\nb\n");
File.WriteAllText(Path.Combine(soroTmp, "demo", "logs", "access-v2.log"), "v2\n");
File.WriteAllText(Path.Combine(soroTmp, "demo", "investigation.soro"), "# book\n");
var probe = new FakeSoroProbe();
var soroPlan = CapturePlanner.Compile(Model.Build(Parser.Parse("""
film demo
  title "Demo"
  promise "It works"
  format loop 16:9 18s silent
scene place 6s
  claim "Place the book"
  do copy "demo/investigation.soro" to "demo/logs/"
  do vscode.open "demo/logs/investigation.soro"
  caption "置くだけ"
  expect check passes
scene break 6s
  claim "Format drift stops"
  do replace "demo/logs/access.log" with "demo/logs/access-v2.log"
  caption "止まる"
  expect diagnostic contains "column"
scene edit 6s
  claim "Only affected cells recalculate"
  caption "直した所だけ"
  expect recalculated < total
""")));
var soroRun = CaptureRunner.Run(soroPlan, new SoroAdapter(soroTmp, probe));
Assert(soroRun.Events.Any(e => e.Message.StartsWith("soro check passed")),
    "check passes observed through Soro probe");
Assert(soroRun.Events.Any(e => e.Message.Contains("diagnostic observed")),
    "diagnostic contains observed through Soro probe");
Assert(probe.Calls == 2, "file change invalidates the cached observation");
Assert(!soroRun.Completed
    && soroRun.Events[^1].Message.Contains("not exposed"),
    "recalculated count stops the shoot until Soro exposes it");
Directory.Delete(soroTmp, recursive: true);


// Renderer: timeline timing, evidence from the event log, frames, preview.
var timeline = Renderer.Compile(shootBoard, real.Events);
Assert(timeline.TotalSeconds == 9 && timeline.Scenes[1].StartSeconds == 4,
    "timeline timing accumulates");
Assert(timeline.Scenes[0].Evidence.Any(e => e.Contains("rows = 3")),
    "evidence from the shoot lands in the timeline");
Assert(Renderer.FrameSvg(timeline, timeline.Scenes[0]).Contains("開く"),
    "frame card carries the caption");
Assert(Renderer.PreviewHtml(timeline).Contains("置くだけ"),
    "animated preview carries captions");
Assert(timeline.ToJson().Contains("\"totalSeconds\": 9"), "timeline serialises");


// Expanded check: each new rule fires on its own example, and the clean
// sample above still passes (asserted earlier).
bool Has(string src, string code) => Check.Run(Parser.Parse(src)).Any(d => d.Code == code);
string Scene(string body) =>
    "film demo\n  title \"Demo\"\n  promise \"It works\"\n  seed 42\n  format loop 16:9 4s silent\n" +
    "scene open 4s\n" + body;
Assert(Has(Scene("  claim \"世界最速のログ分析\"\n  show grid\n  caption \"速い\"\n  expect check passes\n"), "ripresa142"),
    "superlative claim warns");
Assert(Has(Scene("  claim \"x\"\n  show hologram\n  caption \"x\"\n  expect title visible\n"), "ripresa143"),
    "unknown show target warns");
Assert(Has(Scene("  claim \"x\"\n  show grid\n  caption \"x\"\n  expect title visible\n  camera push sidebar\n"), "ripresa144"),
    "camera to unshown surface warns");
Assert(Has(Scene("  claim \"x\"\n  show grid\n  caption \"x\"\n  expect vibes are good\n"), "ripresa145"),
    "unobservable expect form warns");
Assert(Has(Scene("  claim \"x\"\n  do frobnicate \"y\"\n  show grid\n  caption \"x\"\n  expect title visible\n"), "ripresa146"),
    "unknown action errors at check time");
Assert(Has(Scene("  claim \"x\"\n  do web.click at 120,340\n  show browser\n  caption \"x\"\n  expect title visible\n"), "ripresa147"),
    "coordinate click warns");
Assert(Has(Scene("  claim \"x\"\n  show grid\n  caption \"x\"\n  voice \"これは四秒ではとても読み切れないくらい長いナレーションで、視聴者は置いていかれてしまいます\"\n  expect title visible\n"), "ripresa151"),
    "unreadable narration warns");
Assert(Has(Scene("  claim \"x\"\n  do vscode.open \"/Users/someone/secret.log\"\n  show grid\n  caption \"x\"\n  expect title visible\n"), "ripresa161"),
    "personal path errors");
Assert(Has("film demo\n  title \"Demo\"\n  promise \"p\"\n  format loop 16:9 4s silent\nmusic \"assets/calm.mp3\"\nscene open 4s\n  claim \"x\"\n  show title\n  caption \"x\"\n  expect title visible\n", "ripresa162"),
    "music without license warns");
Assert(Has(Scene("  claim \"x\"\n  show grid\n  expect title visible\n"), "ripresa175"),
    "silent scene without caption warns");
Assert(Has(Scene("  claim \"x\"\n  show grid\n  caption \"x\"\n  expect title visible\n"), "ripresa176"),
    "loop not closing on title warns");


// Real frames: a recorder screenshot replaces the card for its scene only.
var framesTmp = Directory.CreateDirectory(
    Path.Combine(Path.GetTempPath(), "ripresa-frames-" + Guid.NewGuid().ToString("N"))).FullName;
File.WriteAllBytes(Path.Combine(framesTmp, "open.png"), [0x89, 0x50]);
var withFrames = Renderer.Compile(shootBoard, real.Events, framesTmp);
Assert(withFrames.Scenes[0].FrameFile is not null && withFrames.Scenes[1].FrameFile is null,
    "real frame replaces only its scene's card");
Assert(withFrames.ToJson().Contains("open.png"), "timeline names the real frame");
Directory.Delete(framesTmp, recursive: true);


// Recorder: marker protocol with a simulated editor and screenshotter.
var recordTmp = Directory.CreateDirectory(
    Path.Combine(Path.GetTempPath(), "ripresa-record-" + Guid.NewGuid().ToString("N"))).FullName;
var fakeShot = new FakeScreenshotter();
var editor = Task.Run(() =>
{
    var markers = Path.Combine(recordTmp, "markers");
    while (!Directory.Exists(markers)) Thread.Sleep(20);
    foreach (var scene in new[] { "open", "place" })
    {
        File.WriteAllText(Path.Combine(markers, scene + ".ready"), "ready");
        while (!File.Exists(Path.Combine(markers, scene + ".ack"))) Thread.Sleep(20);
    }
    File.WriteAllText(Path.Combine(markers, "done"), "done");
});
var (recordOk, _) = Recorder.Run(shootBoard, ".", recordTmp, fakeShot,
    new RecordEnvironment("linux", "Default Dark Modern", 1280, 720, null),
    TimeSpan.FromSeconds(30));
editor.Wait();
Assert(recordOk && fakeShot.Shots.Count == 2, "recorder photographs each scene on its marker");
Assert(File.Exists(Path.Combine(recordTmp, "plan.json"))
    && File.Exists(Path.Combine(recordTmp, "environment.json"))
    && File.Exists(Path.Combine(recordTmp, "frames", "open.png")),
    "recorder writes plan, environment and frames");
Assert(Recorder.LaunchCommand("code", "/tmp/p", "/tmp/w").Contains("--user-data-dir"),
    "launch command isolates the editor profile");
Directory.Delete(recordTmp, recursive: true);


// Takes: only scenes whose picture is made from something else are filmed again.
var takeTmp = Directory.CreateTempSubdirectory("ripresa-take-").FullName;
const string takeText = "scene a 3s\n  do open \"a.log\"\n  caption \"one\"\n  expect rows > 1\nscene b 3s\n  do vscode.command \"x\"\nscene c 3s\n  do vscode.command \"y\"\n";
(bool Ok, string Message, IReadOnlyList<string> Shots) TakeAll(string text, string setting = "s", string? failAt = null, bool all = false)
{
    var board = Model.Build(Parser.Parse(text));
    var shots = new FakeScreenshotter();
    void Editor()
    {
        using var written = System.Text.Json.JsonDocument.Parse(File.ReadAllText(Path.Combine(takeTmp, "plan.json")));
        var filming = written.RootElement.GetProperty("filming") is { ValueKind: System.Text.Json.JsonValueKind.Array } some
            ? some.EnumerateArray().Select(s => s.GetString()!).ToList() : board.Scenes.Select(s => s.Name).ToList();
        Task.Run(() =>
        {
            foreach (var scene in filming.TakeWhile(s => s != failAt))
            {
                File.WriteAllText(Path.Combine(takeTmp, "markers", scene + ".ready"), "ready");
                while (!File.Exists(Path.Combine(takeTmp, "markers", scene + ".ack"))) Thread.Sleep(20);
            }
            File.WriteAllText(Path.Combine(takeTmp, "events.jsonl"), new CaptureRun([.. CapturePlanner.Compile(board).Steps.Where(s => filming.Contains(s.Scene))
                .Select(s => new CaptureEvent(s.Index, s.Scene, s.SceneStartSeconds, s.Kind.ToString().ToLowerInvariant(), s.Action, s.Text, s.Scene != failAt, "seen " + s.Text))], true).ToJsonLines());
            File.WriteAllText(Path.Combine(takeTmp, "markers", failAt is null ? "done" : "failed"), "x");
        });
    }
    var (ok, message) = Recorder.Run(board, ".", takeTmp, shots, new RecordEnvironment("windows", "x", 1, 1, null), TimeSpan.FromSeconds(30),
        planWritten: Editor, setting: setting, all: all);
    return (ok, message, [.. shots.Shots.Select(s => Path.GetFileNameWithoutExtension(s))]);
}
Assert(TakeAll(takeText, failAt: "c") is { Ok: false, Shots: ["a", "b"] } && TakeAll(takeText) is { Ok: true, Shots: ["c"] }, "after a failure only what is missing is filmed");
Assert(TakeAll(takeText.Replace("one", "two")) is { Ok: true, Shots: [] } && File.ReadAllText(Path.Combine(takeTmp, "events.jsonl")).Contains("two"), "a new caption films nothing");
Assert(TakeAll(takeText.Replace("a 3s", "a 4s")) is { Ok: true, Shots: ["a"] }, "a longer scene is filmed again, and those after it are not");
var takeLog = Freshness.ReadEvents(File.ReadAllText(Path.Combine(takeTmp, "events.jsonl")));
Assert(takeLog.Count == 5 && takeLog[2].Message == "seen rows > 1" && takeLog[4].AtSeconds == 7, "the log is of the whole film");
Assert(TakeAll(takeText.Replace("a 3s", "a 4s").Replace("\"x\"", "\"z\"")) is { Ok: true, Shots: ["b", "c"] }, "what is done in a scene counts for those after it");
Assert(TakeAll(takeText, "other").Shots.Count == 3 && TakeAll(takeText, "other", all: true).Shots.Count == 3, "another product films all, and so does --all");
Directory.Delete(takeTmp, recursive: true);


var typingBoard = Model.Build(Parser.Parse(
    "film demo\n  title \"Demo\"\n  promise \"p\"\n  format loop 16:9 4s silent\n" +
    "scene edit 4s\n  claim \"x\"\n  do edit \"col 合計 = 数量 * 単価\"\n  show grid\n  caption \"x\"\n  expect title visible\n"));
Assert(Renderer.Compile(typingBoard).Scenes[0].Typing == "col 合計 = 数量 * 単価",
    "typing text derived from do edit");


// Freshness: same shoot is fresh; a broken expect names its scene.
var baselineEvents = real.Events;
Assert(Freshness.Compare(baselineEvents, baselineEvents).Fresh,
    "identical shoot is fresh");
var broken = baselineEvents.Select(e =>
    e.Scene == "place" && e.Kind == "expect"
        ? e with { Ok = false, Message = "check failed: column missing" } : e).ToList();
var staleReport = Freshness.Compare(baselineEvents, broken);
Assert(!staleReport.Fresh && staleReport.Stale.Count == 1
    && staleReport.Stale[0].Scene == "place",
    "broken expect marks only its scene stale");
var roundTrip = Freshness.ReadEvents(real.ToJsonLines());
Assert(roundTrip.Count == baselineEvents.Count
    && Freshness.Compare(baselineEvents, roundTrip).Fresh,
    "events survive a jsonl round trip");


// Formats: only/except select scenes per format; unknown format errors.
var formatBoard = Model.Build(Parser.Parse(
    "film demo\n  title \"Demo\"\n  promise \"p\"\n" +
    "  format loop 16:9 8s silent\n  format social 9:16 4s silent\n" +
    "scene open 4s\n  claim \"x\"\n  show title\n  caption \"x\"\n  expect title visible\n" +
    "scene detail 4s\n  except social\n  claim \"y\"\n  show grid\n  caption \"y\"\n  expect title visible\n"));
Assert(Renderer.Compile(formatBoard, null, null, "social").Scenes.Count == 1
    && Renderer.Compile(formatBoard, null, null, "loop").Scenes.Count == 2,
    "except drops a scene from one format only");
Assert(Check.Run(Parser.Parse(
    "film demo\n  title \"Demo\"\n  promise \"p\"\n  format loop 16:9 4s silent\n" +
    "scene open 4s\n  only nowhere\n  claim \"x\"\n  show title\n  caption \"x\"\n  expect title visible\n"))
    .Any(d => d.Code == "ripresa177"), "only naming no format errors");


// Frame inspection with a fake OCR: secrets in the picture are found.
var inspectTmp = Directory.CreateDirectory(
    Path.Combine(Path.GetTempPath(), "ripresa-inspect-" + Guid.NewGuid().ToString("N"))).FullName;
File.WriteAllBytes(Path.Combine(inspectTmp, "open.png"), [0x89, 0x50]);
var (findings, inspectError) = FrameInspector.Inspect(
    shootBoard, inspectTmp, new FakeOcr("token = abc123 and 20 rows"));
Assert(inspectError is null
    && findings.Any(f => f.Kind == "secret-in-frame" && f.Scene == "open")
    && findings.Any(f => f.Kind == "missing-frame"),
    "inspector finds secret in frame and missing frames");
Directory.Delete(inspectTmp, recursive: true);
Assert(Check.Run(Parser.Parse(
    "film demo\n  title \"Demo\"\n  promise \"p\"\n  format social 9:16 4s silent\n" +
    "scene open 4s\n  claim \"x\"\n  show grid\n" +
    "  caption \"これは縦画面では二行に収まらないくらい長い字幕で、スマホでは読めなくなってしまいます\"\n" +
    "  expect title visible\n")).Any(d => d.Code == "ripresa178"),
    "overlong caption for 9:16 warns");


var seeded = Model.Build(Parser.Parse(
    "film demo\n  title \"Demo\"\n  promise \"p\"\n  seed 42\n  freeze \"2026-12-22T09:00:00\"\n" +
    "  format loop 16:9 4s silent\nscene open 4s\n  claim \"x\"\n  show title\n  caption \"x\"\n  expect title visible\n"));
Assert(seeded.Film?.Seed == "42" && seeded.Film?.FrozenAt == "2026-12-22T09:00:00",
    "seed and freeze parse");


Assert(Templates.All.Values.All(tpl =>
    !Check.Run(Parser.Parse(tpl)).Any(d => d.Severity == Severity.Error)),
    "every template is check-clean");
Assert(VideoManifest.NameFor("<product>-feature", "youtube") == "-product--feature-youtube",
    "a film whose name is not filled in yet has a file name");
// An empty filter (";;") makes ffmpeg refuse the whole graph.
foreach (var (name, template) in Templates.All)
{
    var cards = Renderer.Compile(Model.Build(Parser.Parse(template)));
    var unfilmed = new SceneEncoder(1280, 720, Path.GetTempPath(), null);
    Assert(cards.Scenes.Select((_, i) => unfilmed.Filters(i, cards)).All(f => f.EndsWith("[v]") && !f.Contains(";;")),
        $"the cards of the template '{name}' are drawn before anything is filmed");
}
Assert(Renderer.PreviewHtml(timeline).Contains("id=scrub"),
    "preview carries a scrub bar");


var audioBoard = Model.Build(Parser.Parse(
    "film demo\n  title \"Demo\"\n  promise \"p\"\n  seed 42\n" +
    "  format youtube 16:9 9s\nmusic \"bgm.mp3\" license \"CC0\"\n" +
    "scene open 4s\n  claim \"x\"\n  show grid\n  caption \"x\"\n  voice \"hello\"\n  expect title visible\n" +
    "scene close 5s\n  claim \"y\"\n  show title\n  caption \"y\"\n  voice \"bye\"\n  expect title visible\n"));
var audioPlan = AudioPlanner.Plan(audioBoard, "youtube");
Assert(audioPlan.Lines.Count == 2 && audioPlan.Lines[1].StartSeconds == 4.3
    && audioPlan.Music?.File == "bgm.mp3", "audio plan places voice at scene starts");
var graph = AudioPlanner.FilterGraph(audioPlan, 9);
Assert(graph.Contains("sidechaincompress") && graph.Contains("loudnorm")
    && graph.Contains("adelay=4300"), "filter graph ducks music and normalises");
Assert(!AudioPlanner.FilterGraph(audioPlan with { Music = null }, 9).Contains("[music]")
    && AudioPlanner.FilterGraph(audioPlan with { Lines = [] }, 9).EndsWith("[music]alimiter=limit=0.84:level=0[aout]"),
    "filter graph with the voice alone, and with the music alone");
var heardBoard = Model.Build(Parser.Parse("film demo\n  title \"Demo\"\nmusic \"bgm.mp3\" license \"CC0\"\nscene a 5s\n  show title\n" +
    "scene b 9s\n  do press \"up\"\n  play \"song.mp3\" from 8s after 0.4s volume -3dB\n  do press \"down\"\nscene c 5s\n  play \"song.mp3\" for 7.5s\n  show title\n"));
var heardPlan = AudioPlanner.Plan(heardBoard, null);
var pressed = 5 + GestureTiming.Of(heardBoard.Scenes[1], null).Times[1][0] + 0.4;
Assert(heardPlan.Sounds is [{ From: 8, Source: { File: "song.mp3", Volume: -3 } } first, { StartSeconds: 14, Seconds: 7.5, From: 0 }]
    && Math.Abs(first.StartSeconds - pressed) < 1e-6 && Math.Abs(first.StartSeconds + first.Seconds - 14) < 1e-6,
    "what a scene plays begins with its gesture and ends with the scene");
var heardGraph = AudioPlanner.FilterGraph(heardPlan, 19);
Assert(heardGraph.Contains("[2:a]") && heardGraph.Contains("atrim=8:") && heardGraph.Contains(":eval=frame") && heardGraph.EndsWith("[music][played]amix=inputs=2:normalize=0,alimiter=limit=0.84:level=0[aout]"),
    "the music is silent while a scene plays something");
Assert(Model.Build(Parser.Parse("film demo\nscene a 5s\n  do right-click \"song.mp3\"\n")).Scenes[0].FindAll("do").Select(Gesture.Of).Single()
    is { Action: "right-click", Text: "song.mp3", InWindow: true }, "a right-click is a gesture in the window");
var waiting = Model.Build(Parser.Parse("film demo\n  title \"t\"\nscene a 14s\n  claim \"c\"\n  show editor\n  do go to terminal \"AI\"\n  do type \"hello\"\n  do wait for \"x\" in editor\n  do press \"enter\"\n  do wait for \"y\" in editor\n"));
var timed = Gesture.In(waiting.Scenes[0]);
Assert(timed.Count == 3 && timed[0] is { Action: "go", Target: "to terminal", Text: "AI" } && timed[1].Pause == 0
    && timed[2] is { Pause: Awaited.Seen, After: Awaited.Seen + Awaited.Read }, "what is waited for in a scene has its time");
var slots = GestureTiming.Schedule(timed, 14);
Assert(slots[2][0] - slots[1][^1] >= Awaited.Seen && slots[2][^1] <= 14 - Awaited.Seen - Awaited.Read, "the scene leaves time for what is waited for");
Assert(Awaited.Of("wait for \"ready\" in editor") is { Text: "ready", Target: "editor" } && Awaited.Of("wait \"ready\"") is null
    && Has("film demo\nscene open 4s\n  do wait \"ready\"\n  show title\n", "ripresa190"), "wait for a text");
var inConsoles = "film demo\n  title \"t\"\nscene a 14s\n  claim \"c\"\n  show terminal\n  do console.open \"AI\" \"cmd.exe\"\n  do go to console \"AI\"\n  do press \"enter\"\n  do wait for console \"Shell\"\n  do wait for \"x\" in console \"Shell\"\n";
Assert(ConsoleStage.Names(Model.Build(Parser.Parse(inConsoles))) is ["AI", "Shell"] && !Has(inConsoles, "ripresa193") && !Has(inConsoles, "ripresa190"), "a storyboard's consoles are the opened and the awaited ones");
Assert(Has(inConsoles + "  do go to console \"Other\"\n", "ripresa193") && Has(inConsoles + "  do wait for \"x\" in console \"Other\"\n", "ripresa193"), "a console nobody opens errors");
Assert(Awaited.Of("wait for console \"S\"") is { Target: "console", Text: "S", Console: null } && Awaited.Of("wait for \"x\" in console \"S\"") is { Target: null, Text: "x", Console: "S" }
    && Awaited.Of("wait for console \"S\" in editor") is null, "wait for a console, and for a text in one");
var stands = ConsoleStage.Layout(1484, 1666, 2);
Assert(stands.Slots.Count == 2 && Math.Abs(stands.Width / (double)stands.Height - 16 / 9.0) < 0.01 && stands.Slots[0].X > 0
    && stands.Slots[1].X > stands.Slots[0].X + 1484 && stands.Slots[1].X + 1484 < stands.Width && stands.Slots[0].Y + 1666 < stands.Height, "the consoles stand side by side in a 16:9 picture");
Assert(ConsoleHand.Knows("enter") && ConsoleHand.Knows("ctrl+c") && !ConsoleHand.Knows("ctrl+shift+up"), "keys a console takes");
Assert(Has("film demo\nscene open 4s\n  play\n  show title\n", "ripresa156"), "play without a file errors");
Assert(new Music("a.mp3", 0, 30).Plays(100) == 4 && new Music("a.mp3", 0, 98).Plays(100) == 1
    && new Music("a.mp3", 0, 300).Plays(100) == 1, "music begins again when it ends, but not for the last seconds");
Assert(new Music("a.mp3", 0, 30, -20).Gain(true) == -10 && new Music("a.mp3", -3, 30, -10).Gain(false) == -9,
    "music is brought to its level from how loud it is");
Music? MusicOf(string clause) => AudioPlanner.Plan(Model.Build(Parser.Parse(
    $"film demo\n  title \"Demo\"\n{clause}\nscene open 4s\n  show title\n")), null).Music;
Assert(MusicOf("music \"a.lys\" license \"own, volume 9dB\" volume -3.5dB") is { File: "a.lys", Volume: -3.5 }
    && MusicOf("music \"a.lys\" license \"own\" volume +2dB")?.Volume == 2
    && MusicOf("music \"a.lys\" license \"own, volume 9dB\"")?.Volume == 0, "music says its volume");
var cued = Model.Build(Parser.Parse("film demo\n  title \"Demo\"\nscene open 4s\n  cue \"first\"\n  show title\n" +
    "scene work 9s\n  do go after \"a\"\n  do type \"bb\"\n  cue \"seen\"\n  do point at \"c\"\n  cue \"over\"\n"));
var (planned, none) = Cues.Of(cued, null, null);
var workTimes = GestureTiming.Of(cued.Scenes[1], null).Times;
Assert(none.Count == 0 && planned.Select(c => c.Text).SequenceEqual(["first", "seen", "over"]) && planned[0].Seconds == 0
    && planned[1].Seconds == Math.Round(4 + workTimes[2][0], 2) && planned[2].Seconds == Math.Round(4 + workTimes[2][1], 2),
    "a cue is the moment of the gesture it is written before");
var cueTmp = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "ripresa-cues-" + Guid.NewGuid().ToString("N"))).FullName;
File.WriteAllText(Path.Combine(cueTmp, "work.times.json"), "[[1],[2,2.1],[3.25,5]]");
var (filmed, ofTake) = Cues.Of(cued, null, cueTmp);
Assert(filmed[1].Seconds == 7.25 && ofTake.SetEquals(["work"]), "a cue goes by the take, where there is one");
File.WriteAllText(Path.Combine(cueTmp, "work.times.json"), "[[1]]");
Assert(Cues.Of(cued, null, cueTmp).Cues[1].Seconds == planned[1].Seconds, "a take of other gestures is not used for the cues");
Directory.Delete(cueTmp, recursive: true);
var spans = Cues.Spans([7.0, 33.7, 72.0, 89.8, 96.0], 104);
Assert(spans.Count == 6 && spans.All(s => Math.Abs(s.Ends - s.To) < 0.15 && s.Tempo is >= 90 and <= 110) && spans[0].Beats == 12 && spans[^1].To == 101,
    "bars and tempos lead from cue to cue without drifting");
Assert(Cues.Spans([0, 6], 18, 100, 3).All(s => s.Beats % 3 == 0), "a waltz keeps its bars whole");
Assert(Has("film demo\nscene open 4s\n  cue\n  show title\n", "ripresa155"), "a cue without words errors");
Assert(LilySound.Newest(["x-0.4.0-win32-x64", "x-0.20.0-win32-x64", "x-soundfont"]) == "x-0.20.0-win32-x64",
    "the newest Lily# is taken by its number, not by its letters");


var clipTmp = Directory.CreateDirectory(
    Path.Combine(Path.GetTempPath(), "ripresa-clip-" + Guid.NewGuid().ToString("N"))).FullName;
File.WriteAllBytes(Path.Combine(clipTmp, "open.mp4"), [0]);
File.WriteAllBytes(Path.Combine(clipTmp, "open.png"), [0]);
var clipTimeline = Renderer.Compile(shootBoard, null, clipTmp);
Assert(clipTimeline.Scenes[0].ClipFile is not null,
    "recorded clip wins over still frame");
Directory.Delete(clipTmp, recursive: true);


// Lily# adapter with a fake probe.
var lilyTmp = Directory.CreateDirectory(
    Path.Combine(Path.GetTempPath(), "ripresa-lily-" + Guid.NewGuid().ToString("N"))).FullName;
File.WriteAllText(Path.Combine(lilyTmp, "melody.lys"), "title \"x\"");
var lilyBoard = Model.Build(Parser.Parse(
    "film demo\n  title \"Demo\"\n  promise \"p\"\n  seed 42\n" +
    "  format loop 16:9 8s silent\n" +
    "scene open 4s\n  claim \"x\"\n  do vscode.open \"melody.lys\"\n  show preview\n  caption \"x\"\n  expect check passes\n" +
    "scene close 4s\n  claim \"y\"\n  show title\n  caption \"y\"\n  expect notes > 8\n"));
var lilyRun = CaptureRunner.Run(CapturePlanner.Compile(lilyBoard),
    new LilyAdapter(lilyTmp, new FakeLilyProbe()));
Assert(lilyRun.Completed, "lily adapter observes check and note count");
Directory.Delete(lilyTmp, recursive: true);


var kakiTmp = Directory.CreateDirectory(
    Path.Combine(Path.GetTempPath(), "ripresa-kaki-" + Guid.NewGuid().ToString("N"))).FullName;
File.WriteAllText(Path.Combine(kakiTmp, "sky.deck"), "deck x\nslide a\nslide b\n");
var kakiBoard = Model.Build(Parser.Parse(
    "film demo\n  title \"Demo\"\n  promise \"p\"\n  seed 42\n" +
    "  format loop 16:9 8s silent\n" +
    "scene open 4s\n  claim \"x\"\n  do vscode.open \"sky.deck\"\n  show preview\n  caption \"x\"\n  expect slides > 1\n" +
    "scene close 4s\n  claim \"y\"\n  show title\n  caption \"y\"\n  expect check passes\n"));
var kakiRun = CaptureRunner.Run(CapturePlanner.Compile(kakiBoard),
    new KakiwariAdapter(kakiTmp, new FakeKakiwariProbe()));
Assert(kakiRun.Completed, "kakiwari adapter observes fit and slide count");
Directory.Delete(kakiTmp, recursive: true);


var suoTmp = Directory.CreateDirectory(
    Path.Combine(Path.GetTempPath(), "ripresa-suo-" + Guid.NewGuid().ToString("N"))).FullName;
File.WriteAllText(Path.Combine(suoTmp, "melody.lys"), "title \"x\"");
var suoBoard = Model.Build(Parser.Parse(
    "film demo\n  title \"Demo\"\n  promise \"p\"\n  seed 42\n" +
    "  format loop 16:9 8s\n" +
    "scene open 4s\n  claim \"x\"\n  show preview\n  caption \"x\"\n  play \"melody.lys\"\n  expect audio audible\n" +
    "scene close 4s\n  claim \"y\"\n  show title\n  caption \"y\"\n  play \"melody.lys\"\n  expect audio changed\n"));
var suoRun = CaptureRunner.Run(CapturePlanner.Compile(suoBoard),
    new SuonatoreAdapter(suoTmp, new FakeSuonatoreProbe()));
Assert(suoRun.Completed, "suonatore adapter observes audible and changed audio");
Directory.Delete(suoTmp, recursive: true);


// The sandbox: a path that leads out is refused, and the output folder may lie
// inside the storyboard folder, however it is spelled.
var boxTmp = Directory.CreateDirectory(
    Path.Combine(Path.GetTempPath(), "ripresa-box-" + Guid.NewGuid().ToString("N"))).FullName;
var story = Directory.CreateDirectory(Path.Combine(boxTmp, "story")).FullName;
Directory.CreateDirectory(Path.Combine(story, "demo"));
File.WriteAllText(Path.Combine(story, "demo", "a.txt"), "inside");
File.WriteAllText(Path.Combine(boxTmp, "victim.txt"), "original");
foreach (var outName in new[] { "out", "out/", "." })
{
    var box = Path.Combine(story, outName, "sandbox");
    Sandbox.CopyTree(story, box, Path.Combine(story, outName));
    Assert(File.Exists(Path.Combine(box, "demo", "a.txt"))
        && Directory.GetDirectories(box, "sandbox", SearchOption.AllDirectories).Length == 0,
        $"sandbox copy ends with --out {outName}");
    Directory.Delete(box, recursive: true);
}
var escape = CapturePlanner.Compile(Model.Build(Parser.Parse(
    "scene x 1s\n  do replace \"../victim.txt\" with \"demo/a.txt\"\n")));
Assert(!CaptureRunner.Run(escape, new FileSystemAdapter(story)).Completed
    && !CaptureRunner.Run(escape, new DryRunAdapter(story)).Completed
    && File.ReadAllText(Path.Combine(boxTmp, "victim.txt")) == "original",
    "a path out of the sandbox is refused");
Directory.Delete(boxTmp, recursive: true);

Assert(Has(Scene("  claim \"x\"\n  show grid\n  caption \"x\"\n  expect title visible\n"), "ripresa149")
    && !Has(Scene("  claim \"x\"\n  show title\n  caption \"x\"\n  expect title visible\n"), "ripresa149"),
    "title visible backs only the title scene");

// The recorder answers the editor's steps through the adapter, and markers of
// an earlier recording do not end the new one.
var askTmp = Directory.CreateDirectory(
    Path.Combine(Path.GetTempPath(), "ripresa-ask-" + Guid.NewGuid().ToString("N"))).FullName;
var askBox = Directory.CreateDirectory(Path.Combine(askTmp, "sandbox")).FullName;
File.WriteAllText(Path.Combine(askBox, "a.log"), "1\n2\n");
var askMarkers = Directory.CreateDirectory(Path.Combine(askTmp, "markers")).FullName;
File.WriteAllText(Path.Combine(askMarkers, "failed"), "from last time");
var askBoard = Model.Build(Parser.Parse(
    "scene open 1s\n  do vscode.open \"a.log\"\n  expect rows > 1\n  expect check passes\n"));
var answers = new List<string>();
var asker = Task.Run(() =>
{
    while (File.Exists(Path.Combine(askMarkers, "failed"))) Thread.Sleep(20);
    for (var i = 0; i < 3; i++)
    {
        File.WriteAllText(Path.Combine(askMarkers, $"step-{i}.request"), "");
        var answer = Path.Combine(askMarkers, $"step-{i}.result");
        // As the extension does: a file just put there can still be held for a moment.
        for (string? read = null; read is null; Thread.Sleep(20))
            try { answers.Add(read = File.ReadAllText(answer)); }
            catch (IOException) { }
    }
    File.WriteAllText(Path.Combine(askMarkers, "stop.tmp"), "stopped");
    File.Move(Path.Combine(askMarkers, "stop.tmp"), Path.Combine(askMarkers, "failed"));
});
var (askOk, askMessage) = Recorder.Run(askBoard, ".", askTmp, new FakeScreenshotter(),
    new RecordEnvironment("windows", "x", 1, 1, null), TimeSpan.FromSeconds(30),
    new FileSystemAdapter(askBox), askBox);
asker.Wait();
Assert(!askOk && askMessage.Contains("stopped") && answers[1].Contains("rows = 2")
    && answers[0].Contains("\"ok\":true") && answers[2].Contains("\"ok\":false"),
    "recorder observes expects for the editor and refuses what it cannot observe");
Directory.Delete(askTmp, recursive: true);

// The encoder: a Windows path keeps its drive, a long caption gets smaller.
Assert(SceneEncoder.FilterPath(@"C:\a b\c.txt") == @"'C\:/a b/c.txt'", "filter path escapes the drive");
Assert(SceneEncoder.FitSize("短い", 40, 1200) == 40
    && SceneEncoder.FitSize(new string('字', 28), 40, 676) == 24, "a caption fits its width");


// The editor's preview: shots per format point at scenes and lines, findings
// land in their scene, and text that is not a storyboard yet still answers.
var previewNode = StoryboardPreview.Build(
    "film demo\n  title \"Demo\"\n  promise \"p\"\n  seed 1\n" +
    "  format loop 16:9 8s silent\n  format social 9:16 4s silent\n" +
    "scene detail 4s\n  except social\n  claim \"y\"\n  show grid\n  caption \"y\"\n\n" +
    "scene close 4s\n  claim \"x\"\n  show title\n  caption \"x\"\n  expect title visible\n");
Assert(previewNode["formats"]![0]!["shots"]!.AsArray().Count == 2
    && (int)previewNode["formats"]![1]!["shots"]![0]!["scene"]! == 1
    && (int)previewNode["formats"]![1]!["height"]! == 1280
    && (int)previewNode["scenes"]![1]!["line"]! == 12
    && (int)previewNode["scenes"]![1]!["clauses"]![0]!["line"]! == 13,
    "preview leads from shots to scenes and lines");
Assert((string?)previewNode["scenes"]![0]!["findings"]![0]!["code"] == "ripresa140"
    && previewNode["scenes"]![1]!["findings"]!.AsArray().Count == 0,
    "preview puts a finding in its scene");
Assert(new[] { "", "scene", "film x\n", "???", "scene a\n  caption \"" }
    .All(text => StoryboardPreview.Build(text)["formats"]!.AsArray().Count == 1),
    "preview answers for unfinished text");


// Outputs: a shared ripresa-out counts only when it holds this film, a video is
// old once the text or a frame is newer, and frames reach the preview.
var outTmp = Directory.CreateDirectory(
    Path.Combine(Path.GetTempPath(), "ripresa-outputs-" + Guid.NewGuid().ToString("N"))).FullName;
var filmPath = Path.Combine(Directory.CreateDirectory(Path.Combine(outTmp, "samples")).FullName, "a.ripresa");
var filmText = "film one\n  format loop 16:9 4s\nscene open 4s\n  caption \"x\"\n  camera push grid\n";
var ownOut = Path.Combine(outTmp, "samples", "ripresa-out", "a");
var sharedOut = Directory.CreateDirectory(Path.Combine(outTmp, "ripresa-out", "frames")).Parent!.FullName;
File.WriteAllText(Path.Combine(sharedOut, "plan.json"), "{\"film\":\"other\"}");
Assert(Outputs.Folder(filmPath, "one") == ownOut, "another film's outputs are not used");
File.WriteAllText(Path.Combine(sharedOut, "plan.json"), "{\"film\":\"one\"}");
Assert(Outputs.Folder(filmPath, "one") == sharedOut, "outputs above the storyboard are found");
var framePng = Path.Combine(sharedOut, "frames", "open.png");
File.WriteAllBytes(framePng, [0]);
File.SetLastWriteTimeUtc(framePng, DateTime.UtcNow.AddMinutes(-5));
var loopMp4 = Path.Combine(Directory.CreateDirectory(Path.Combine(sharedOut, "loop")).FullName, "one-loop.mp4");
File.WriteAllBytes(loopMp4, [0]);
new VideoManifest("one", "loop", Freshness.StoryboardHash(filmText), "one-loop.mp4", null).Write(loopMp4);
JsonNode Loop(string text) => StoryboardPreview.Build(text, filmPath)["formats"]![0]!;
Assert((string?)Loop(filmText)["shots"]![0]!["frame"]!["path"] == framePng
    && (string?)Loop(filmText)["shots"]![0]!["camera"] == "push", "a recorded frame reaches the preview");
Assert((string?)Loop(filmText)["video"]!["file"]!["path"] == loopMp4
    && !(bool)Loop(filmText)["video"]!["stale"]!, "a rendered video reaches the preview");
Assert((bool)Loop(filmText + "# edited\n")["video"]!["stale"]!, "an edit makes the video old");
File.SetLastWriteTimeUtc(framePng, DateTime.UtcNow.AddMinutes(5));
Assert((bool)Loop(filmText)["video"]!["stale"]!, "a newer frame makes the video old");
Assert(StoryboardPreview.Build(filmText)["formats"]![0]!["video"] is null, "an unsaved text has no outputs");
Directory.Delete(outTmp, recursive: true);


// What the author wrote reaches the check: unclosed quotes, film clauses, secrets in the film.
string[] Codes(string text) => Check.Run(Parser.Parse(text)).Select(d => d.Code).ToArray();
var fine = "film f\n  format wide 16:9 4s\nscene a 4s\n  caption \"x\"\n";
Assert(Codes("film f\nscene a 4s\n  caption \"open\n").Contains("ripresa002"), "an unclosed quote is an error");
Assert(!Codes(fine).Contains("ripresa002"), "a closed quote is none");
Assert(Clause.Unquote("\"say \\\"hi\\\" in C:\\temp\"") == "say \"hi\" in C:\\temp", "escaped quotes are read, paths kept");
Assert(Codes(fine.Replace("format", "titel \"x\"\n  format")).Contains("ripresa121"), "an unknown film clause is an error");
Assert(!Codes(fine).Contains("ripresa121"), "a known film clause is none");
Assert(Codes(fine.Replace("format", "title \"C:\\Users\\someone\\x\"\n  format")).Contains("ripresa161"),
    "personal data in the film's own clauses is found");

// Narration is wrong only where every format of the scene is silent.
var twoFormats = "film f\n  format wide 16:9 4s\n  format loop 16:9 4s silent\nscene a 4s\n  caption \"x\"\n  voice \"y\"\n";
Assert(!Codes(twoFormats).Contains("ripresa174"), "a silent format beside a narrated one is fine");
Assert(Codes(twoFormats.Replace("  format wide 16:9 4s\n", "")).Contains("ripresa174"), "narration nobody can hear is an error");

// A verify looks at every scene; a shoot stops at the first failure.
var workTmp = Directory.CreateTempSubdirectory("ripresa-tests-").FullName;
var stepsBoard = Model.Build(Parser.Parse(
    "film f\nscene a 2s\n  do terminal.run \"exit 3\"\nscene b 2s\n  do terminal.run \"echo hello\"\n  expect text \"hello\" visible\n"));
var stepsPlan = CapturePlanner.Compile(stepsBoard);
var halted = CaptureRunner.Run(stepsPlan, new FileSystemAdapter(workTmp));
var looked = CaptureRunner.Run(stepsPlan, new FileSystemAdapter(workTmp), keepGoing: true);
Assert(halted.Events.Count == 1 && !halted.Completed, "a shoot stops at the first failure");
Assert(looked.Events.Count == stepsPlan.Steps.Count && !looked.Completed
    && looked.Events.Skip(1).All(e => e.Ok), "a verify goes on, and reads what the terminal printed");

// Processes: both streams filled do not block, and a timeout ends.
var noisy = Processes.RunShell(OperatingSystem.IsWindows()
    ? "for /l %i in (1,1,4000) do @(echo 0123456789012345678901234567890123456789& echo 0123456789012345678901234567890123456789>&2)"
    : "i=0; while [ $i -lt 4000 ]; do echo 0123456789012345678901234567890123456789; echo 0123456789012345678901234567890123456789 >&2; i=$((i+1)); done",
    TimeSpan.FromSeconds(60));
Assert(!noisy.TimedOut && noisy.Output.Length > 100_000 && noisy.Error.Length > 100_000, "a command that fills both streams ends");
Assert(Processes.RunShell(OperatingSystem.IsWindows() ? "ping -n 30 127.0.0.1" : "sleep 30",
    TimeSpan.FromSeconds(1)).TimedOut, "a command that takes too long is stopped");

// Inspect looks into clips too.
var clipDir = Directory.CreateDirectory(Path.Combine(workTmp, "frames")).FullName;
File.WriteAllBytes(Path.Combine(clipDir, "a.mp4"), [0]);
var clipBoard = Model.Build(Parser.Parse("film f\nscene a 2s\n  caption \"x\"\n"));
var clipFindings = FrameInspector.Inspect(clipBoard, clipDir, new FakeOcr("C:\\Users\\someone\\x"), new OnePictureSampler());
Assert(clipFindings.Error is null && clipFindings.Findings.Any(f => f.Kind == "personal-in-frame"),
    "personal data in a clip is found");
Directory.Delete(workTmp, recursive: true);


// Gestures: their forms, their timing, and a place chosen in every scene.
Gesture? Hand(string line) => Gesture.Of(Model.Build(Parser.Parse($"scene a 6s\n  do {line}\n")).Scenes[0].Clauses[0]);
Assert(Hand("select line \"c'8 d\"") == new Gesture("select", "line", "c'8 d", 1), "select line is read");
Assert(Hand("press \"ctrl+shift+up\" 4 times") is { Times: 4, KeyLabel: "Ctrl + Shift + ↑" }, "press is read");
Assert(Hand("type \"a\" 2 times") is null && Hand("go \"a\"") is null && Hand("press \"up\" 0 times") is null,
    "other forms are no gestures");
var handText = "film f\n  format wide 16:9 6s\nscene a 6s\n  do open \"m.txt\"\n  do select line \"two\"\n  do press \"ctrl+up\" 3 times\n";
var handPlan = CapturePlanner.Compile(Model.Build(Parser.Parse(handText)));
Assert(handPlan.Steps[1].Beats!.SequenceEqual([0.8]) && handPlan.Steps[2].Beats!.SequenceEqual([1.7, 2.6, 3.5]),
    "the beats follow from the scene's length");
Assert(!Codes(handText).Any(c => c.StartsWith("ripresa19")), "a scene that chooses its place is fine");
Assert(Codes(handText.Replace("  do select line \"two\"\n", "")).Contains("ripresa191"), "a key without a place is an error");
Assert(Codes(handText.Replace("3 times", "three times")).Contains("ripresa190"), "a malformed gesture is an error");
Assert(Codes(handText.Replace("3 times", "30 times")).Contains("ripresa192"), "too much for the scene is a warning");

var handTmp = Directory.CreateTempSubdirectory("ripresa-hand-").FullName;
File.WriteAllText(Path.Combine(handTmp, "m.txt"), "one\n  two three\nfour\n");
CaptureRun ByHand(string lines) => CaptureRunner.Run(CapturePlanner.Compile(Model.Build(Parser.Parse(
    $"scene a 6s\n  do open \"m.txt\"\n{lines}"))), new FileSystemAdapter(handTmp));
Assert(ByHand("  do select line \"three\"\n  do type \"2\"\n  do type \"3\"\n  expect text \"23\" visible\n").Completed
    && File.ReadAllText(Path.Combine(handTmp, "m.txt")) == "one\n  23\nfour\n", "without an editor the file itself is changed");
Assert(!ByHand("  do select \"o\"\n").Completed, "a place that is not unique stops the shoot");
Directory.CreateDirectory(Path.Combine(handTmp, "frames"));
File.WriteAllBytes(Path.Combine(handTmp, "frames", "a.mp4"), [0]);
var handKeys = Renderer.Compile(Model.Build(Parser.Parse(handText)), null, Path.Combine(handTmp, "frames")).Scenes[0].Keys!;
Assert(handKeys.Count == 3 && handKeys[1] == new ShownKey("Ctrl + ↑", 2.6, 3.32), "the keys are shown when they are pressed");
Directory.Delete(handTmp, recursive: true);


// `show title` is Ripresa's own card, and a real screenshot gets no drawn cursor.
var cardTmp = Directory.CreateTempSubdirectory("ripresa-card-").FullName;
foreach (var name in new[] { "a", "end" }) File.WriteAllBytes(Path.Combine(cardTmp, name + ".png"), [0]);
var cardFilm = Renderer.Compile(Model.Build(Parser.Parse(
    "film f\n  title \"T\"\nscene a 2s\n  show grid\nscene end 2s\n  claim \"C\"\n  show title\n")), null, cardTmp);
Assert(cardFilm.Scenes[0].FrameFile is not null && cardFilm.Scenes[1].FrameFile is null, "the title card is not a screenshot");
var cardEncoder = new SceneEncoder(1280, 720, cardTmp, null);
Assert(!cardEncoder.Filters(0, cardFilm).Contains("s=18x18"), "no cursor is drawn on a real screenshot");
Assert(cardEncoder.Filters(1, cardFilm).EndsWith("[v]")
    && Directory.GetFiles(cardTmp, "text-*.txt").Select(File.ReadAllText).Order().SequenceEqual(["C", "T"]), "the title card has title and claim");
Directory.Delete(cardTmp, recursive: true);


// The camera on recorded pictures: moves spread over the scene, from the whole window.
var moves = CameraMove.Shots("push editor then push table", 8);
Assert(moves.Select(m => m.At).SequenceEqual([0, 0.3, 4]) && moves[0].Zoom == 1 && moves[1].X < 0.5 && moves[2].X > 0.5,
    "the camera goes from one surface to the next");
Assert(CameraMove.Shots("wide then push grid", 6) is [_, { At: 3, Zoom: > 1 }] && CameraMove.Shots("hold preview", 6).Count == 1
    && CameraMove.Shots(null, 6).Count == 1, "wide and hold do not move the camera");


// The camera follows what is done, and shows the whole window when nothing is.
var followed = new TimelineScene("a", 0, 12, null, null, null, "follow", [],
    Hands: [new(1, 1, new(0.06, 0.2, 0.2, 0.03)), new(1.8, 3, new(0.06, 0.23, 0.3, 0.03))], Marks: [new(8, 10, new(0.8, 0.3, 0.1, 0.6))]);
Assert(CameraMove.Shots(followed) is [{ Zoom: 1 }, { At: 0.3, Zoom: 2, X: 0.25 }, { At: 3.5, Zoom: 1 }], "the camera goes to what is written, and back");
Assert(CameraMove.Shots(followed with { Marks = [new(8, 10, new(0.8, 0.1, 0.1, 0.05))] }).Skip(3).ToList() is [{ At: 7.3, Zoom: 2, X: 0.75, Y: 0.25 }, { At: 10.5, Zoom: 1 }], "the camera is there when something is pointed at");

// Words by themselves.
var wordsFilm = Renderer.Compile(Model.Build(Parser.Parse("scene a 4s\n  show words \"One.\" \"Two.\"\n")));
Assert(wordsFilm.Scenes[0].Words is ["One.", "Two."] && new SceneEncoder(1280, 720, Path.GetTempPath(), null).Filters(0, wordsFilm).Contains("between(t,2,4)")
    && Codes("scene a 4s\n  show words\n").Contains("ripresa154"), "words are shown one after the other");

// Scenes of the window that follow each other are one picture.
var joinTmp = Directory.CreateTempSubdirectory("ripresa-join-").FullName;
foreach (var name in new[] { "a", "b", "c" }) File.WriteAllBytes(Path.Combine(joinTmp, name + ".png"), [0]);
var joinFilm = Renderer.Compile(Model.Build(Parser.Parse(
    "scene a 4s\n  camera push editor\nscene b 4s\n  camera hold\nscene c 4s\n  camera wide\nscene end 2s\n  show title\n")), null, joinTmp);
var joinEncoder = new SceneEncoder(1280, 720, joinTmp, null);
var joined = Enumerable.Range(0, 3).Select(i => joinEncoder.Filters(i, joinFilm)).ToList();
Assert(joined[0].Contains("fade=t=in:st=0:d=0.3") && !joined[0].Contains("fade=t=out") && joined[0].Contains("trim=start_frame=119[last]")
    && !joined[1].Contains("d=0.3:alpha=1") && !joined[1].Contains("[1:v]") && joinEncoder.MeltingFilters(1, joinFilm).Contains("[1:v]")
    && joined[2].Contains("fade=t=out:st=3.7"), "the window fades only before the first and after the last of its scenes");
Assert(CameraMove.Shots("hold", 4, new(0, 1.45, 0.25, 0.36)) is [{ Zoom: 1.45 }]
    && CameraMove.Shots("wide", 4, new(3, 1.45, 0.25, 0.36)) is [{ At: 0, Zoom: 1.45 }, { At: 0.3, Zoom: 1 }], "the camera goes on from where it is");

// A film is put together from parts, and only what looks different is drawn again.
var drawn = 0;
bool FakeFfmpeg(string arguments)
{
    Interlocked.Increment(ref drawn);
    foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(arguments, "\"([^\"]*making-[^\"]*)\""))
        File.WriteAllText(m.Groups[1].Value, "picture");
    return true;
}
int Drawn(Timeline film)
{
    drawn = 0;
    var list = new SceneParts(new SceneEncoder(1280, 720, joinTmp, null), film, Path.Combine(joinTmp, "parts"), "v", FakeFfmpeg).Make(_ => { });
    Assert(File.ReadAllLines(list!).Length == 6, "four scenes and two melts are the film");
    return drawn;
}
Assert(Drawn(joinFilm) == 6 && Drawn(joinFilm) == 0, "what is there is not drawn again");
TimelineScene Said(TimelineScene s) => s with { Caption = "new" };
Assert(Drawn(joinFilm with { Scenes = [.. joinFilm.Scenes.Select((s, i) => i == 1 ? Said(s) : s)] }) == 2,
    "a new caption draws its scene and the melt into it, not its neighbours");
File.WriteAllBytes(Path.Combine(joinTmp, "c.png"), [1]);
Assert(Drawn(joinFilm) == 4, "a new recording is seen, and what an earlier film had is gone");
Assert(new SceneParts(joinEncoder, joinFilm, Path.Combine(joinTmp, "none"), "v", _ => false).Make(_ => { }) is null, "a part that fails is no film");
Directory.Delete(joinTmp, recursive: true);


// Pointing: found by the camera when it is time, kept with the clip, drawn by the renderer.
Assert(Hand("point at \"trend\" in preview") == new Gesture("point", "preview", "trend", 1)
    && Hand("point at column \"amount\" in preview") == new Gesture("point", "preview", "amount", 1, Column: true)
    && Hand("point at \"trend\"") is { Target: null, Column: false } && Hand("point \"trend\"") is null, "point is read");
Assert(Hand("click \"▸\" beside \"2025-02\" in preview") == new Gesture("click", "preview", "▸", 1, Beside: "2025-02")
    && Hand("choose \"product\" from \"region\"") == new Gesture("choose", null, "product", 1, From: "region")
    && Hand("choose \"product\"") is null && Hand("click \"\"") is null, "click and choose are read");
Assert(GestureTiming.Schedule([Hand("point at \"a\"")!, Hand("press \"up\"")!], 9).SelectMany(b => b).SequenceEqual([0.8, 2.6, 2.6]),
    "what is pointed at is looked at for two beats");
Assert(!Codes("film f\n  format wide 16:9 6s\nscene a 6s\n  do point at \"x\" in preview\n").Any(c => c.StartsWith("ripresa19")),
    "pointing needs no place in the text");
var markTmp = Directory.CreateTempSubdirectory("ripresa-mark-").FullName;
File.WriteAllBytes(Path.Combine(markTmp, "a.mp4"), [0]);
File.WriteAllText(Mark.FileOf(markTmp, "a"), System.Text.Json.JsonSerializer.Serialize(new[] { new Mark(1, 3, new(0.5, 0.1, 0.1, 0.05)) }));
var markFilm = Renderer.Compile(Model.Build(Parser.Parse("scene a 6s\n  do point at \"x\"\n")), null, markTmp);
Assert(markFilm.Scenes[0].Marks is [{ From: 1, To: 3, Place.X: 0.5 }]
    && new SceneEncoder(1280, 720, markTmp, null).Filters(0, markFilm).Contains("enable='between(t,1,3)'"),
    "a mark is drawn while it is pointed at");
File.WriteAllText(Click.FileOf(markTmp, "a"), System.Text.Json.JsonSerializer.Serialize(new[] { new Click(2, 0.5, 0.5) }));
var clickFilm = Renderer.Compile(Model.Build(Parser.Parse("scene a 6s\n  do click \"x\"\n")), null, markTmp);
Assert(clickFilm.Scenes[0].Clicks is [{ At: 2 }]
    && new SceneEncoder(1280, 720, markTmp, null).Filters(0, clickFilm).Contains("enable='between(t,2,"), "a click is shown when it was made");
Directory.Delete(markTmp, recursive: true);


// Narration starts with the gesture it is written before, and has to fit its scene.
var spoken = AudioPlanner.Plan(Model.Build(Parser.Parse(
    "scene a 5s\n  voice \"one\"\n  do point at \"x\"\n  voice \"two\"\n  do press \"up\"\n  voice \"three\"\nscene b 5s\n  voice \"four\"\n")), null).Lines;
Assert(spoken.Select(l => Math.Round(l.StartSeconds, 3)).SequenceEqual([0.3, 2.6, 2.9, 5.3]), "narration starts with its gesture");
var settledVoice = AudioPlanner.Settle(spoken, [1, 1, 1, 1]);
Assert(settledVoice.Problems.Count == 0 && Math.Round(settledVoice.Lines[2].StartSeconds, 3) == 3.75, "a line waits for the one before it");
Assert(AudioPlanner.Settle(spoken, [1, 1, 2, 1]).Problems is [var late] && late.Contains("'a'") && late.Contains("0.8s"), "a line that does not fit its scene is named");
Assert(Codes("film f\n  narrator nobody\n").Contains("ripresa152") && !Codes("film f\n  narrator af_heart\n").Any(c => c is "ripresa152" or "ripresa121"),
    "the narrator is one of the voices");
Assert(KokoroVoice.CanRead("It’s 5 € … no") is false && KokoroVoice.CanRead("It’s ready…") && !KokoroVoice.CanRead("こんにちは"), "Kokoro is given only what it reads");
var noVoice = Directory.CreateTempSubdirectory("ripresa-voice-").FullName;
Assert(!Codes("film f\n  narrator aiden\n").Contains("ripresa152")
    && new Narrator("aiden", noVoice).Say(["Hello"], noVoice) is [{ WavPath: null, Problem: { } absent }] && absent.Contains("Get-Voice.ps1 qwen"),
    "a voice asked for by name is not replaced by another");
File.WriteAllBytes(Narrator.FileOf(new QwenVoice(noVoice, "aiden"), "Hello", noVoice), [0]);
Assert(new Narrator("aiden", noVoice).Say(["Hello", "Hello"], noVoice) is [{ WavPath: not null }, { WavPath: not null }], "a line said before is not said again");
Directory.Delete(noVoice, recursive: true);
var wavTmp = Path.GetTempFileName();
File.WriteAllBytes(wavTmp, [.. "RIFF"u8, 0, 0, 0, 0, .. "WAVEfmt "u8, 16, 0, 0, 0, 1, 0, 1, 0, .. BitConverter.GetBytes(8), .. BitConverter.GetBytes(16), 2, 0, 16, 0, .. "data"u8, .. BitConverter.GetBytes(24), .. new byte[24]]);
Assert(Narrator.Seconds(wavTmp) == 1.5, "how long a line takes is read from its file");
File.Delete(wavTmp);


// The keys are shown when they were really pressed, not when they were planned.
var lateTmp = Directory.CreateTempSubdirectory("ripresa-late-").FullName;
File.WriteAllBytes(Path.Combine(lateTmp, "a.mp4"), [0]);
var lateBoard = Model.Build(Parser.Parse("scene a 6s\n  do go after \"x\"\n  do press \"up\" 2 times\n"));
File.WriteAllText(Path.Combine(lateTmp, "a.times.json"), "[[0.8],[2.5,3.25]]");
Assert(Renderer.Compile(lateBoard, null, lateTmp).Scenes[0].Keys!.Select(k => k.From).SequenceEqual([2.5, 3.25]), "keys are shown when they were pressed");
File.Delete(Path.Combine(lateTmp, "a.times.json"));
Assert(Renderer.Compile(lateBoard, null, lateTmp).Scenes[0].Keys!.Select(k => k.From).SequenceEqual([1.7, 2.6]), "a take without times goes by the plan");
Directory.Delete(lateTmp, recursive: true);

Console.WriteLine(failures == 0 ? "all tests passed." : $"{failures} failure(s).");
return failures == 0 ? 0 : 1;

// Fake Soro: the book passes until the log format drifts, then the report
// names the missing column. Keyed on the sandbox log content, like the real
// product would be.
sealed class FakeSoroProbe : ISoroProbe
{
    public int Calls;
    public (int, string) Check(string bookPath)
    {
        Calls++;
        var log = Path.Combine(Path.GetDirectoryName(bookPath)!, "access.log");
        return File.ReadAllText(log).StartsWith("v2")
            ? (1, "error SR111: column 'level' is not in the log")
            : (0, "✓ the conditions hold");
    }
}

sealed class FakeScreenshotter : IScreenshotter
{
    public List<string> Shots { get; } = [];
    public string? Capture(string pngPath)
    {
        File.WriteAllBytes(pngPath, [0x89, 0x50]);
        Shots.Add(pngPath);
        return null;
    }
}

sealed class FakeOcr(string text) : IOcrEngine
{
    public string? Recognize(string imagePath, out string? error)
    {
        error = null;
        return text;
    }
}

sealed class FakeLilyProbe : ILilyProbe
{
    public (int, string) Check(string scorePath) => (0, "check ok");
    public int NoteCount(string scorePath) => 16;
}

sealed class FakeKakiwariProbe : IKakiwariProbe
{
    public (int, string) Check(string deckPath) => (0, "all slides fit");
    public int SlideCount(string deckPath) =>
        File.ReadLines(deckPath).Count(l => l.StartsWith("slide "));
}

sealed class FakeSuonatoreProbe : ISuonatoreProbe
{
    private int _n;
    public string? Bounce(string scorePath, string outWav, out string? error)
    {
        error = null;
        // Minimal PCM WAV: 0.1s of a square-ish tone, pitch varies per bounce.
        var samples = 2205;
        using var fs = File.Create(outWav);
        using var w = new BinaryWriter(fs);
        w.Write("RIFF".ToCharArray()); w.Write(36 + samples * 2);
        w.Write("WAVEfmt ".ToCharArray()); w.Write(16);
        w.Write((short)1); w.Write((short)1); w.Write(22050);
        w.Write(44100); w.Write((short)2); w.Write((short)16);
        w.Write("data".ToCharArray()); w.Write(samples * 2);
        var freq = 440 + (++_n) * 110;
        for (var i = 0; i < samples; i++)
            w.Write((short)(Math.Sin(2 * Math.PI * freq * i / 22050) * 16000));
        return outWav;
    }
}

sealed class OnePictureSampler : IClipSampler
{
    public string? Sample(string clipPath, string folder)
    {
        File.WriteAllBytes(Path.Combine(folder, "00001.png"), [0]);
        return null;
    }
}
