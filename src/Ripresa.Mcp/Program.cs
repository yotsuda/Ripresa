using System.Text;
using System.Text.Json;
using Ripresa.Core;

// Read-only MCP server over stdio. The AI drafts the storyboard and asks
// the check; the human edits the file. This server never writes files:
// a proposed storyboard is validated in memory before anyone saves it.

// UTF-8 whatever the console's code page is: started without a console on a
// Japanese Windows, Console.In would read cp932.
var utf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
using var input = new StreamReader(Console.OpenStandardInput(), utf8);
using var output = new StreamWriter(Console.OpenStandardOutput(), utf8) { AutoFlush = true, NewLine = "\n" };

while (input.ReadLine() is { } line)
{
    if (string.IsNullOrWhiteSpace(line)) continue;
    JsonDocument doc;
    try { doc = JsonDocument.Parse(line); }
    catch (JsonException ex) { Fail(null, -32700, $"Parse error: {ex.Message}"); continue; }
    using (doc)
    {
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object) { Fail(null, -32600, "Invalid request."); continue; }
        JsonElement? id = root.TryGetProperty("id", out var given) ? given : null;
        // Without a method it is an answer, and this server asks nothing; without an id, a notification.
        if (!root.TryGetProperty("method", out var name) || name.ValueKind != JsonValueKind.String || id is null) continue;
        var method = name.GetString();
        try
        {
            object? result = method switch
            {
                "initialize" => new
                {
                    protocolVersion = "2024-11-05",
                    capabilities = new { tools = new { } },
                    serverInfo = new { name = "Ripresa", version = "0.1.0" },
                },
                "tools/list" => new { tools = Tools() },
                "tools/call" => Call(root),
                "ping" => new { },
                _ => null,
            };
            if (result is null) Fail(id, -32601, $"Method not found: {method}");
            else output.WriteLine(JsonSerializer.Serialize(new { jsonrpc = "2.0", id, result }));
        }
        catch (ArgumentException ex) { Fail(id, -32602, ex.Message); }
        catch (Exception ex) { Fail(id, -32603, ex.Message); }
    }
}

void Fail(JsonElement? id, int code, string message) =>
    output.WriteLine(JsonSerializer.Serialize(new { jsonrpc = "2.0", id, error = new { code, message } }));

static object[] Tools() =>
[
    Tool("ripresa_check", "Check a storyboard text; returns diagnostics.",
        new { text = new { type = "string" } }, ["text"]),
    Tool("ripresa_plan", "Compile a storyboard text to its capture plan JSON.",
        new { text = new { type = "string" } }, ["text"]),
    Tool("ripresa_timeline", "Compile a storyboard text to a timeline, optionally for one format.",
        new { text = new { type = "string" }, format = new { type = "string" } }, ["text"]),
    Tool("ripresa_cues", "When everything happens in the film (scenes, voice lines, the storyboard's cues), and how many bars at which tempo lead from cue to cue. Read it before composing the film's music.",
        new { text = new { type = "string" }, format = new { type = "string" },
            frames = new { type = "string", description = "The take's frames folder, for the real times; without it the planned ones." },
            tempo = new { type = "number", description = "Beats a minute to stay near (100)." } }, ["text"]),
    Tool("ripresa_validate", "Validate a proposed storyboard before saving: check plus scene/format summary.",
        new { text = new { type = "string" } }, ["text"]),
];

static object Tool(string name, string description, object properties, string[] required) =>
    new
    {
        name, description,
        inputSchema = new { type = "object", properties, required },
    };

static object Call(JsonElement request)
{
    if (!request.TryGetProperty("params", out var parameters) || parameters.ValueKind != JsonValueKind.Object)
        throw new ArgumentException("tools/call needs params.");
    var name = Text(parameters, "name") ?? throw new ArgumentException("tools/call needs a tool name.");
    if (!parameters.TryGetProperty("arguments", out var args) || Text(args, "text") is not { } text)
        return Answer("The argument 'text' is missing: the storyboard's text.", isError: true);

    var tree = Parser.Parse(text);
    var board = Model.Build(tree);
    var format = Text(args, "format");
    if (format is not null && board.Film?.Formats.Any(f => f.Name == format) != true)
        return Answer($"The storyboard declares no format '{format}'.", isError: true);
    return name switch
    {
        "ripresa_check" => Answer(string.Join("\n", Check.Run(tree).Select(d =>
            $"{d.Severity} {d.Code}: {d.Message}")) is { Length: > 0 } s ? s : "check passed."),
        "ripresa_plan" => Answer(CapturePlanner.Compile(board).ToJson()),
        "ripresa_timeline" => Answer(Renderer.Compile(board, null, null, format).ToJson()),
        "ripresa_cues" => Answer(Cues.Report(board, format, Text(args, "frames"),
            args.TryGetProperty("tempo", out var tempo) && tempo.ValueKind == JsonValueKind.Number ? Math.Clamp(tempo.GetDouble(), 30, 300) : 100)),
        "ripresa_validate" => Answer(Validate(tree, board)),
        _ => throw new ArgumentException($"Unknown tool: {name}"),
    };
}

static string? Text(JsonElement from, string name) =>
    from.ValueKind == JsonValueKind.Object && from.TryGetProperty(name, out var value)
        && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

static object Answer(string text, bool isError = false) =>
    new { content = new[] { new { type = "text", text } }, isError };

static string Validate(SyntaxTree tree, Storyboard board)
{
    var diags = Check.Run(tree);
    var errors = diags.Count(d => d.Severity == Severity.Error);
    var formats = board.Film?.Formats.Select(f =>
        $"{f.Name} {f.Aspect} {board.Scenes.Count(s => s.InFormat(f.Name))} scenes " +
        $"{board.Scenes.Where(s => s.InFormat(f.Name)).Sum(s => s.DurationSeconds ?? 0):0.#}s") ?? [];
    return (errors == 0 ? "valid" : $"invalid: {errors} error(s)") + "\n"
        + string.Join("\n", diags.Select(d => $"{d.Severity} {d.Code}: {d.Message}"))
        + "\nformats: " + string.Join("; ", formats);
}
