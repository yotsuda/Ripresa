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
  narrator af_heart
  seed 42
  freeze "2026-12-22T09:00:00"

scene <name> <seconds>s
  [only <format> | except <format>]
  claim "<what this scene asserts>"
  do <action> "<path or text>" ...
  show <grid|preview|diagnostics|title|terminal|browser|editor|chart|table|words "..." ...>
  voice "<one sentence said aloud, in formats that are not silent>"
  cue "<a moment the music should meet>"
  caption "<short; readable in the scene's seconds>"
  expect <check passes | diagnostic contains "..." | rows > N |
          title visible | recalculated < total>
  camera <wide|push|hold|follow|pull> [surface] [then <move>]...
```

## Rules the check enforces (write to satisfy them first time)

- Every claim needs an `expect` that observes the screen showing it,
  and a `show` saying what is on screen.
- `expect title visible` only backs a scene that shows the title.
- No superlatives ("fastest", "世界最速") unless the condition is filmed.
- Captions: about 12 chars/sec maximum; 9:16 fits ~14 chars/line, 2 lines.
- Silent formats: every scene needs a caption; no voice narration.
- `narrator aiden` and `narrator ryan` are more fluent than the default
  `af_heart`, but take minutes to make; draft with the default.
- `voice "..."` starts with the gesture it is written before (at the start of
  the scene when none comes earlier), and has to be said before its scene ends:
  about 17 letters a second in English, 9 characters in Japanese. Say what the
  caption does not. A name read wrongly is written as it sounds, in `voice` only.
- Loop formats close on the title scene.
- No secrets, mail addresses, home paths, or absolute asset paths.
  Demo data is synthetic. Music declares its license.
- `music "bgm.mp3" license "..."` (before the first scene) is heard softly under the
  voice; `volume -3dB` changes it. `music "bgm.lys"` is a Lily# score: compose
  one with Lily#'s own tools when the film has none.
- Music that belongs to the film: mark its moments with `cue "the chart is there"`
  (that of the gesture it is written before, as `voice`; the scene's beginning when
  none comes earlier). Look at the film to be sure of what is seen then. After a
  recording, `ripresa cues <file> --frames <dir>` gives the time of everything and
  how many bars at which tempo lead from cue to cue: make each stretch a section
  with its own `tempo`. One cue is the high point; leave it a second or two without
  a voice. The last chord comes about three seconds before the end. Under the voice
  the music is accompaniment, not a tune of its own.
- Actions are named intentions (`open`, `copy`, `replace`,
  `terminal.run`, `vscode.command`), never coordinates.
- What a hand does in the open file: first the place, `do select "text"`,
  `do select line "text"`, `do go after "text"` or `do go before "text"`, then
  `do type "text"` or `do press "ctrl+shift+up" 3 times`. The text of a place
  is in the file exactly once. Every scene chooses its place itself.
  About one gesture a second can be followed.
- `do vscode.command "id" "argument"...` gives the command its arguments;
  `"{file}"` is the file opened last.
- `do point at "trend" in preview` lights up what is written there and darkens
  the rest for about two seconds: a tab that has just appeared, a finding. The
  text is seen once in the `preview` (or `editor`); part of a longer one will do.
  `do point at column "amount" in preview` lights up a whole column of a table,
  from its name down.
  `do point at "Chris" to "ing" in preview` lights up everything from the first
  "Chris" to the next "ing" after it, as one reads: a line of words under the notes.
  Two `point at` one after the other stay lit together: the same thing in the text
  and in the preview. What a pane cuts off is left out of the frame.
- `do click "▸" beside "2025-02" in preview` presses the mouse on what the
  product draws; `beside` tells which one when there are many.
  `do choose "product" from "region" in preview` takes `product` in the list that
  shows `region` now. The film shows the pointer going there.
  A button that shows only a picture is named by its accessible name (`"Mixer"`), or,
  when a button with that word written on it is in sight too, by words of its tooltip
  (`do click "Play from the A flag" in preview`).
  `do click "S" beside "bass" in preview after 6s` leaves what is seen and heard
  alone for six seconds first: a part of a song is listened to before the next one.
- A film of a command-line program happens in real console windows (Windows only):
  `do console.open "Shell" "pwsh" "-NoProfile" "-NoLogo"` opens one and names it. A storyboard
  with `console.open` is filmed in consoles only, without VS Code. A window that a program opens
  itself is awaited with `do wait for console "name"`, which names it. At most two stand side by
  side, 74 columns wide each: keep commands and output short.
- `do terminal.open "name" "program" "argument"...` opens a terminal inside VS Code instead,
  for a film of the editor.
- `do go to console "name"` (or `go to terminal "name"`) says where the next `type` and `press`
  arrive; `type` does not press enter, so write `do press "enter"`. A console takes enter, tab,
  escape, backspace, delete, space, home, end, the arrows, and ctrl with a letter.
- `do wait for "text" in console "name"` (also `in preview`, `in editor`) goes on when the text is
  there. Before the scene's first gesture the wait is not filmed; after it, its middle is cut out:
  tell the viewer so in a caption. Wait for something that is there in every take, on one line of
  the window, and not already in the command that was typed.
- `do point at "text" in console "name"` lights up what is written there. Scenes in consoles
  `show terminal`.
- A shell's prompt shows the folder it is in, a copy inside the `--out` of `record`. Film to a
  short path without the user's name, or change the prompt before the first gesture.
- `camera follow` goes close to what is written, pointed at or clicked, just before
  it happens, and shows the whole window again when nothing comes for a while. Take
  it for most scenes with gestures; `wide` for those that go to and fro between the
  text and the product, or the viewer gets dizzy.
- `camera push editor then push table` moves inside the recorded window, the
  moves spread evenly over the scene; `wide` shows all of it. `editor` is its
  left half, `table`, `diagnostics` (upper) and `chart` (lower) its right one.
  A scene begins where the camera was at the end of the one before.
- A command that shows what was typed comes after the line is complete: the
  product needs a moment to know of it.
- `show words "4,604 orders." "One question."` shows each text by itself, large, in
  equal parts of the scene, and nothing of the window. Two or three short ones make
  a beginning: what the viewer has, and what they want to know.
- A scene with `show title` and no `do` is a card with the film's title and the
  scene's claim.
- Scene durations sum to each format's budget, counting only/except.
- Declare `seed` (and `freeze` when time shows) so re-shoots match.

## Writing a good storyboard

- First scene is the hook: the viewer's own question in a few large words
  (`show words`), or the product doing its best thing; not a logo.
- One claim per scene. If a scene needs two claims, split it.
- Prefer the reuse scene: last time's artifact placed beside new data.
- End on the promise, restated as the title card.
- Validate with `ripresa_validate` (MCP) or `ripresa check` before
  presenting a storyboard as done.
