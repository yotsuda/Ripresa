# Ripresa

**Product videos from a storyboard in text.** Write what the film shows and says. Ripresa does it in your
real product, films the window, and adds the narration, the captions and the music.

![A scene of a film made with Ripresa: notes are typed in VS Code and appear in the score beside them](docs/lily.gif)

*Two scenes of [`samples/lily-story`](samples/lily-story/lily-story.ripresa). Nobody touched the mouse or the
keyboard.*

One of them, shortened:

```text
scene write 14.545s
  claim "The score is plain text, and what is typed is drawn at once"
  voice "The score is plain text: type a melody, and it's drawn as you write."
  do select "r1 |"
  do type "a'4. g8 f2|"
  show preview
  caption "The score is plain text, drawn as you type"
  camera wide then push preview
  expect text "a'4. g8 f2|" visible
```

- **It is really done.** Typing, clicking and commands happen in the product. When an `expect` is not met,
  filming stops: the film cannot show what the product does not do.
- **Change a line, not a timeline.** Only the scenes that changed are filmed and drawn again.
- **An AI can write it.** The storyboard is plain text with a checker, an MCP server and a
  [guide for language models](GUIDE_FOR_LLM.md).
- **It stays on your computer.** The voices run locally; no text and no picture is sent anywhere.

## What it can film today

**VS Code extensions and command-line programs, on Windows.** A command-line program is filmed in ordinary
console windows, up to two side by side, as in [`pwsh-story`](samples/pwsh-story/pwsh-story.ripresa); that needs
neither VS Code nor `--extension`. The prompt shows the `--out` folder: choose one without your name in it.

Checking a storyboard and drawing a film from pictures or clips you have is plain .NET and ffmpeg, but has been
tried on Windows only.

This is a young project, made for its author's own products. The language may still change.

## Try it

You need the [.NET SDK](https://dotnet.microsoft.com/download) 8 or later, and [ffmpeg](https://ffmpeg.org/) on
the PATH.

```sh
git clone https://github.com/yotsuda/Ripresa
cd Ripresa
dotnet run --project src/Ripresa.Cli -- new feature first.ripresa
dotnet run --project src/Ripresa.Cli -- check first.ripresa
dotnet run --project src/Ripresa.Cli -- render first.ripresa --out ripresa-out --format all
```

That draws the storyboard as cards, with the computer's own voice: enough to see whether the story works.

## Film your extension

You also need VS Code, Node.js, PowerShell 7 and a recent ffmpeg (tried with 8.1; it records the window with
`gfxcapture`).

```powershell
# Builds Ripresa, tests it, and installs its VS Code extension (highlighting, checks, live preview: Ctrl+K V)
tools/Package-And-Install.ps1

$ripresa = 'editors/vscode/server/Ripresa.Cli.exe'
& $ripresa record film.ripresa --out take --extension editors/vscode/ripresa.vsix --extension your-extension.vsix
& $ripresa render film.ripresa --out ripresa-out --format all --events take/events.jsonl --frames take/frames
```

A VS Code window of its own opens, with its own profile and a copy of the storyboard's folder. Leave it alone
until it closes.

An extension can be given as a `.vsix`, a folder, or the id of one you have installed.

## Voices and music

| Write | To hear |
|---|---|
| nothing | Kokoro when it is installed, else the computer's own voice |
| `narrator af_heart` | Kokoro: quick. Install it with `tools/Get-Voice.ps1` |
| `narrator aiden` | Qwen3-TTS: more fluent, but takes 30 to 70 seconds a line. `tools/Get-Voice.ps1 qwen` (3.6 GB) |
| `music "bgm.mp3" license "CC0"` | music under the voice; a [Lily#](https://github.com/yotsuda/LilySharp) score (`.lys`) will do too |
| `play "song.mp3"` | what the product itself is heard to play |

## Let an AI write the storyboard

`tools/Deploy-Mcp.ps1` installs an MCP server that checks a storyboard and says when everything happens. It
writes no files. With Claude Code:

```powershell
claude mcp add --scope user ripresa -- "$env:LOCALAPPDATA\Ripresa\mcp\Ripresa.Mcp.exe"
```

Then ask for a film of your product, and look at the result: whether it is a good one is still yours to say.

## Before you publish a film

Look at it. The checker finds secrets, mail addresses and home folders written in the storyboard, and
`ripresa inspect` looks for them in the pictures (with [tesseract](https://github.com/tesseract-ocr/tesseract)),
but neither sees everything. Use music and recordings you have the rights to.

## More

- [The language, for people and models](GUIDE_FOR_LLM.md)
- [All the details](docs/DETAILS.ja.md) (in Japanese)
- Films to read: [`soro-story`](samples/soro-story.ripresa), [`soro-tour`](samples/soro-tour.ripresa),
  [`lily-transpose`](samples/lily-transpose.ripresa), [`lily-story`](samples/lily-story/lily-story.ripresa)

*Ripresa* is Italian for a shot in a film, and for taking something up again.

## License

[Apache-2.0](LICENSE). See [NOTICE](NOTICE) and [THIRD-PARTY-NOTICES](THIRD-PARTY-NOTICES.md).
