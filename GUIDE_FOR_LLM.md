# Ripresa guide for LLMs

Ripresa storyboards (`.ripresa`) declare a software product-introduction
video as readable text: scenes, claims, operations, captions, and
expectations. You draft the storyboard; the resident check guards it;
a human edits and approves. Never claim what the screen cannot show.

## Shape

```text
film <name>
  title "..."
  audience "..."
  promise "<the one sentence the viewer takes home>"
  format <name> <16:9|9:16|1:1> <seconds>s [silent] [max<N>MB]
  seed 42
  freeze "2026-12-22T09:00:00"

scene <name> <seconds>s
  [only <format> | except <format>]
  claim "<what this scene asserts>"
  do <action> "<path or text>" ...
  show <grid|preview|diagnostics|title|terminal|browser|editor|chart|table>
  caption "<short; readable in the scene's seconds>"
  expect <check passes | diagnostic contains "..." | rows > N |
          title visible | recalculated < total>
  camera <wide|push|hold|follow|pull> [surface]
```

## Rules the check enforces (write to satisfy them first time)

- Every claim needs an `expect` that observes the screen showing it,
  and a `show` saying what is on screen.
- `expect title visible` only backs a scene that shows the title.
- No superlatives ("fastest", "世界最速") unless the condition is filmed.
- Captions: about 12 chars/sec maximum; 9:16 fits ~14 chars/line, 2 lines.
- Silent formats: every scene needs a caption; no voice narration.
- Loop formats close on the title scene.
- No secrets, mail addresses, home paths, or absolute asset paths.
  Demo data is synthetic. Music declares its license.
- Actions are named intentions (`vscode.open`, `copy`, `replace`,
  `terminal.run`, `edit`, `type`), never coordinates.
- Scene durations sum to each format's budget, counting only/except.
- Declare `seed` (and `freeze` when time shows) so re-shoots match.

## Writing a good storyboard

- First scene is the hook: the product doing its best thing, not a logo.
- One claim per scene. If a scene needs two claims, split it.
- Prefer the reuse scene: last time's artifact placed beside new data.
- End on the promise, restated as the title card.
- Validate with `ripresa_validate` (MCP) or `ripresa check` before
  presenting a storyboard as done.
