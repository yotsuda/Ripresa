using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Ripresa.Core;

// Minimal LSP server over stdio: diagnostics from the resident check,
// hover for clause keywords, completion, and document symbols (film/scenes).
// No external packages; JSON-RPC framing is Content-Length headers.

var docs = new Dictionary<string, string>();
var stdin = Console.OpenStandardInput();
var stdout = Console.OpenStandardOutput();
var writeLock = new object();

void Send(JsonObject message)
{
    var body = Encoding.UTF8.GetBytes(message.ToJsonString());
    lock (writeLock)
    {
        var header = Encoding.ASCII.GetBytes($"Content-Length: {body.Length}\r\n\r\n");
        stdout.Write(header); stdout.Write(body); stdout.Flush();
    }
}

void Respond(JsonNode? id, JsonNode? result) =>
    Send(new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id?.DeepClone(), ["result"] = result });

void PublishDiagnostics(string uri)
{
    if (!docs.TryGetValue(uri, out var text)) return;
    var tree = Parser.Parse(text);
    var diags = new JsonArray();
    foreach (var d in Check.Run(tree))
    {
        var (line, col) = tree.LineColumn(d.Start);
        var (endLine, endCol) = tree.LineColumn(d.End);
        diags.Add(new JsonObject
        {
            ["range"] = new JsonObject
            {
                ["start"] = new JsonObject { ["line"] = line, ["character"] = col },
                ["end"] = new JsonObject { ["line"] = endLine, ["character"] = endCol },
            },
            ["severity"] = d.Severity switch { Severity.Error => 1, Severity.Warning => 2, _ => 3 },
            ["code"] = d.Code,
            ["source"] = "ripresa check",
            ["message"] = d.Message,
        });
    }
    Send(new JsonObject
    {
        ["jsonrpc"] = "2.0",
        ["method"] = "textDocument/publishDiagnostics",
        ["params"] = new JsonObject { ["uri"] = uri, ["diagnostics"] = diags },
    });
}

var keywordDocs = new Dictionary<string, string>
{
    ["film"] = "The whole video: title, audience, promise, formats.",
    ["scene"] = "One shot: `scene <name> <duration>`, then clauses.",
    ["claim"] = "What the viewer should believe after this scene. Requires an `expect`.",
    ["do"] = "An action performed on the product, by intent, not coordinates.",
    ["show"] = "What is on screen during this scene.",
    ["caption"] = "Caption text. Checked against reading speed.",
    ["voice"] = "A line said aloud in the formats that are not silent. It starts with the gesture it is written before.",
    ["cue"] = "A moment the music should meet: `cue \"the chart is there\"`. It is that of the gesture it is written before, or the scene's beginning. `ripresa cues` lists them with bars and tempos.",
    ["narrator"] = "Who reads the voice lines: `narrator af_heart` (the default, quick), `am_michael`, ..., or `aiden` and `ryan` (more fluent, slow to make).",
    ["expect"] = "Assertion that the screen backs the claim. Fails the take when the product changes.",
    ["camera"] = "Camera move: wide, push, follow, hold.",
    ["format"] = "A delivery format: `format <name> <aspect> <duration> silent|voice <lang>`.",
    ["promise"] = "The one sentence the viewer takes home.",
};

while (true)
{
    var message = ReadMessage(stdin);
    if (message is null) break;
    var method = message["method"]?.GetValue<string>();
    var id = message["id"];
    var p = message["params"] as JsonObject;

    switch (method)
    {
        case "initialize":
            Respond(id, new JsonObject
            {
                ["capabilities"] = new JsonObject
                {
                    ["textDocumentSync"] = 1, // full
                    ["hoverProvider"] = true,
                    ["completionProvider"] = new JsonObject(),
                    ["documentSymbolProvider"] = true,
                },
                ["serverInfo"] = new JsonObject { ["name"] = "Ripresa", ["version"] = "0.1.0-prototype" },
            });
            break;
        case "initialized":
            break;
        case "shutdown":
            Respond(id, null);
            break;
        case "exit":
            return;
        case "textDocument/didOpen":
        case "textDocument/didChange":
        {
            var doc = p?["textDocument"] as JsonObject;
            var uri = doc?["uri"]?.GetValue<string>() ?? "";
            var text = method.EndsWith("didOpen")
                ? doc?["text"]?.GetValue<string>() ?? ""
                : (p?["contentChanges"] as JsonArray)?.LastOrDefault()?["text"]?.GetValue<string>() ?? "";
            docs[uri] = text;
            PublishDiagnostics(uri);
            break;
        }
        case "textDocument/didClose":
        {
            var uri = (p?["textDocument"] as JsonObject)?["uri"]?.GetValue<string>() ?? "";
            docs.Remove(uri);
            Send(new JsonObject
            {
                ["jsonrpc"] = "2.0", ["method"] = "textDocument/publishDiagnostics",
                ["params"] = new JsonObject { ["uri"] = uri, ["diagnostics"] = new JsonArray() },
            });
            break;
        }
        case "textDocument/hover":
        {
            var (uri, offset) = Position(p, docs);
            JsonNode? result = null;
            if (uri is not null && docs.TryGetValue(uri, out var text))
            {
                var token = Parser.Parse(text).Root.TokenAt(offset);
                if (token?.TokenText is { } word && keywordDocs.TryGetValue(word, out var doc))
                    result = new JsonObject
                    {
                        ["contents"] = new JsonObject
                        { ["kind"] = "markdown", ["value"] = $"**{word}** — {doc}" },
                    };
            }
            Respond(id, result);
            break;
        }
        case "textDocument/completion":
        {
            var items = new JsonArray();
            foreach (var kw in Parser.TopKeywords.Concat(Parser.FilmClauses).Concat(Parser.SceneClauses).Distinct())
                items.Add(new JsonObject
                {
                    ["label"] = kw, ["kind"] = 14, // Keyword
                    ["detail"] = keywordDocs.GetValueOrDefault(kw, ""),
                });
            Respond(id, items);
            break;
        }
        case "textDocument/documentSymbol":
        {
            var uri = (p?["textDocument"] as JsonObject)?["uri"]?.GetValue<string>();
            var symbols = new JsonArray();
            if (uri is not null && docs.TryGetValue(uri, out var text))
            {
                var tree = Parser.Parse(text);
                var board = Model.Build(tree);
                JsonObject Symbol(string name, int kind, SyntaxNode node)
                {
                    var (sl, sc) = tree.LineColumn(node.Position);
                    var (el, ec) = tree.LineColumn(node.End);
                    var range = new JsonObject
                    {
                        ["start"] = new JsonObject { ["line"] = sl, ["character"] = sc },
                        ["end"] = new JsonObject { ["line"] = el, ["character"] = ec },
                    };
                    return new JsonObject
                    { ["name"] = name, ["kind"] = kind, ["range"] = range, ["selectionRange"] = range.DeepClone() };
                }
                if (board.Film is { } film) symbols.Add(Symbol($"film {film.Name}", 5, film.Node));
                foreach (var scene in board.Scenes)
                    symbols.Add(Symbol($"scene {scene.Name} ({scene.DurationSeconds:0.#}s)", 6, scene.Node));
            }
            Respond(id, symbols);
            break;
        }
        case "ripresa/preview":
            // The text comes with the request, so an unsaved document works too.
            Respond(id, StoryboardPreview.Build(p?["text"]?.GetValue<string>() ?? "", p?["path"]?.GetValue<string>()));
            break;
        default:
            if (id is not null) Respond(id, null);
            break;
    }
}

static (string? Uri, int Offset) Position(JsonObject? p, Dictionary<string, string> docs)
{
    var uri = (p?["textDocument"] as JsonObject)?["uri"]?.GetValue<string>();
    var pos = p?["position"] as JsonObject;
    if (uri is null || pos is null || !docs.TryGetValue(uri, out var text)) return (uri, 0);
    var line = pos["line"]?.GetValue<int>() ?? 0;
    var character = pos["character"]?.GetValue<int>() ?? 0;
    var offset = 0;
    for (var i = 0; i < line; i++)
    {
        var nl = text.IndexOf('\n', offset);
        if (nl < 0) return (uri, text.Length);
        offset = nl + 1;
    }
    return (uri, Math.Min(text.Length, offset + character));
}

static JsonObject? ReadMessage(Stream stream)
{
    var header = new StringBuilder();
    var buf = new byte[1];
    while (!header.ToString().EndsWith("\r\n\r\n"))
    {
        if (stream.Read(buf, 0, 1) == 0) return null;
        header.Append((char)buf[0]);
    }
    var length = 0;
    foreach (var line in header.ToString().Split("\r\n"))
        if (line.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase))
            length = int.Parse(line["Content-Length:".Length..].Trim());
    var body = new byte[length];
    var read = 0;
    while (read < length)
    {
        var n = stream.Read(body, read, length - read);
        if (n == 0) return null;
        read += n;
    }
    return JsonNode.Parse(Encoding.UTF8.GetString(body)) as JsonObject;
}
