# 引き継ぎ (2026-12-25)

次に続ける人と AI のためのメモ。機能の説明は [DETAILS.ja.md](DETAILS.ja.md)、言語は
[GUIDE_FOR_LLM.md](../GUIDE_FOR_LLM.md) に。

## いまの状態

- `main` はプッシュ済みで、テストは全部通っている。
- 普通のコンソールの窓を撮れるようになった (`do console.open`)。
- その機能で PowerShell.MCP の紹介動画 (84 秒、声は Aiden) を撮り直した。
  台本は `samples/pwsh-story/`。オーナーは動画の報告に「良い」と答えた。
- 動画と撮影した素材は `samples/ripresa-out/` にあり、git には入らない。撮った PC にしか無い。
  - 動画: `samples/ripresa-out/pwsh-story/pwsh-story-narrated.mp4`
  - 素材: `samples/ripresa-out/pwsh-story-console-take/` (`frames/` と `events.jsonl`)
  - `pwsh-story-take/` は VS Code の中で撮った前の版。今の台本には使えない。
- Lily# の紹介動画 (`samples/lily-story/`、92.7 秒、声は Aiden) をこの PC でも撮った (2026-12-25)。台本は変えていない。
  - 動画: `samples/ripresa-out/lily-story/lily-story-narrated.mp4`、素材: `samples/ripresa-out/lily-story-take/`
  - 撮り方は台本の先頭の行。`--lysc-cli` は Lily# の `LilySharp.Cli/bin/Release/net10.0/win-x64/lysc.exe`。
    拡張は入っている `yotsuda.lilysharp` 0.19.0、`lilysharp-soundfont` 1.0.1、`orecchiante` 0.18.0。撮影は約 3 分。
  - 音は耳で聞いていない。`ripresa inspect` は通していない。別の PC での撮り直しとの関係はオーナーに確かめる。
- Soro の紹介動画 (`samples/soro-story.ripresa`、104 秒、声は Aiden) を今の Soro で撮り直した (2026-12-25)。
  - 動画: `samples/ripresa-out/soro-story/soro-story-narrated.mp4`、素材: `samples/ripresa-out/soro-story-take/`
  - 撮り方は台本の先頭の行。`--soro-cli` は Soro の `Soro.Cli/bin/Release/net10.0/win-x64/soro.exe`、拡張は入っている
    `yotsuda.soro` (オーナーが Soro の `tools/Package-And-Install.ps1` で入れる)。
  - `samples/demo-soro/` の本は `from "orders.csv"` と引用符つきにした。今の Soro は引用符の無いファイル名を誤りにする。
  - 曲 `One-Question-on-Cue.lys` は書き直していない。見せ場の時刻は曲と 0.3 秒以内 (ピボット 33.4 秒に対し曲は 33.7 秒)。
  - 音は耳で聞いていない (長さと音量だけ見た)。`ripresa inspect` は通していない。
- 歌入りの曲を楽譜にして、訳して歌わせる動画 (`samples/lily-sing/`、122 秒、声は Aiden) を作った (2026-12-25、同じ日に作り直した)。
  - 動画: `samples/ripresa-out/lily-sing/lily-sing-narrated.mp4`、素材: `samples/ripresa-out/lily-sing-take/sing/`
    (`subst S:` でその上のフォルダを S: にして `--out S:\sing` で撮った。ファイルを選ぶダイアログに出力先の道が映る)。
  - 曲は O Christmas Tree (旋律は伝承、英語の詞も伝承)。読ませた録音は市販の CD の物で、リポジトリに入れない
    (`samples/lily-sing/.gitignore`。タグは題名だけにした)。動画では録音を鳴らしていない。
    最初の Amazing Grace (Ani DiFranco) は崩して歌う録音で、読み取った旋律が原曲に聞こえず、やめた。
    曲を選ぶ時は、読み取った歌の音符を原曲と突き合わせる。
  - LRCLIB にこの録音の詞は無い。題名だけで探すと時刻の無い詞 (Julia Cole) が返り、前奏に言葉が乗ってしまう。
    動画は「Choose Another…」で時刻つきの詞 (Hannah's Yard、伝承の詞) を選ぶ。これだと 1 番がきれいに読める。
  - `ja/O-Christmas-Tree-ja.lys` は 1 番だけの日本語版。Lily# の MCP (`lysc mcp`) で書いた。訳は Claude。読み違えた音を
    直し、ドラムを外し、前奏は 1 小節にした (台本と譜面の先頭に書いてある)。`ja/sung.mp3` はそれを NEUTRINO の MERROW に
    歌わせた音 (拡張の `server/lysc.exe` で `lysc wav --soundfont <sf3> --singer <cantoria> --voice neutrino/MERROW <lys>`。
    開発ビルドの lysc は横に `lysc-render.js` が無く sf3 を読めない)。
  - 公開の前に確かめること: NEUTRINO と MERROW の利用規約とクレジットの書き方、編曲 (ベース、ドラム) を写した譜面を
    載せてよいか、Lily# が譜面の先頭に書く「LRCLIB の詞を公開しない」の注意書きとの兼ね合い。音は耳で聞いていない。
  - システムのダイアログを撮れるようにした (`src/Ripresa.Core/SystemDialog.cs`、`EditorWindow.cs`)。ファイルやフォルダを
    尋ねる Windows のダイアログは別の窓なので、窓ごとに別撮りして場面の絵の中央に重ねる。`do click "名前"` は、
    その名前のボタンがあれば押し、無ければファイル名の欄に書く (一覧の項目は外から選べなかった)。左のフォルダ欄は
    撮影者の名前や個人のフォルダが出るので、いつもぼかす。`files.simpleDialog.enable` は設定から外した。
    `window.dialogStyle: custom` は残した: 質問のダイアログ (TaskDialog) は窓の取り込みが失敗する (0x80070057)。
    `lily-story` はこの変更の後に撮り直していない (フォルダを選ぶ所が本物のダイアログに変わる)。
  - `do point at` は、指す物が動かなくなるまで待つようにした (`Record.cs`)。通知が別の通知に押されて枠がずれていた。
  - `do point at "A" to "B" [in preview|in editor]` を足した (`Gestures.cs`、`WindowText.cs`)。読む順で最初の A から、
    その後の B までを 1 つの枠で囲む。プレビューの歌詞は音節ごとに別の文字なので、1 行を囲むのに使う。
  - `point at` を続けて書くと、枠は一緒に光り、一緒に消える (`Record.cs`、`Encode.cs`)。前は片方がもう片方を暗くした。
  - `point` の枠は、ペインに隠れた部分を除いた見えている範囲に切り詰める (`WindowText.cs`)。切り詰めるのは `point` だけ:
    メニューは切り詰める親の外に出るので、`click` にも掛けると押せなくなる。
  - 場面は窓が止まっている時にしか始まらない。カーソルが点滅する箱 (歌詞の一覧) は、開いてから閉じるまでを 1 場面に入れる。
- 録音を楽譜にして、録音をパートに分けて聞かせる動画 (`samples/lily-stems/`、105 秒、声は Aiden) を作った (2026-12-27)。
  `lily-sing` の代わり: Lily# は次の版で NEUTRINO を外すので、歌わせる場面をやめ、ステム分離を見せ場にした (オーナーの判断)。
  `samples/lily-sing/` はコミットしていないまま残っている。要らなければ消す。
  - 動画: `samples/ripresa-out/lily-stems/lily-stems-narrated.mp4`、素材: `samples/ripresa-out/lily-stems-take/stems/`
    (`subst S:` で `lily-stems-take` を S: にして `--out S:\stems` で撮った)。仕上げは `--format narrated` を付ける。
  - 曲は Josh Woodward の "Waiting Takes Time" (CC BY 4.0、https://www.joshwoodward.com/song/WaitingTakesTime)。
    動画の字幕に題名、作者、ライセンスを出している。録音はリポジトリに入れていない (`.gitignore`)。
    LRCLIB に時刻つきの詞がある (8523556) ので「Use These Words」でそのまま入る。
  - カメラは音を撮らない。ミキサーが鳴らす音は `samples/lily-stems/Make-StemsSound.ps1 -Take <dir>` が `stems.mp3` に組む。
    どのパートが鳴るかは台本の `stems` の操作と撮った時刻 (`frames/stems.times.json`) から、録音のどこを鳴らすかは
    映像の小節番号の表示が変わる時刻と `.orecchiante.json` の小節の始まりから決める。プレビューは、鳴るパートを
    変えるたびに 0.25 秒ほど止まるので、区間ごとに合わせ直す (最初は 1 つのずれで全体を置いて、後ろほど音が先に出た)。
    小節番号の位置 (`-BarShown`) は、プレビューを全幅にした 2852x1606 の絵の座標。配置を変えたら直す。
    `stems` の場面を撮り直したら、仕上げの前に作り直す。譜面の音 (Score の Play) を先に切るのは、鳴る音を
    録音だけにして組めるようにするため。
  - `stems` の場面はプレビューを全幅にし (`toggleMaximizeEditorGroup`)、ミキサーは操作のたびに開いて閉じる。
    ミキサーは譜面に重なり、動かす手段が Ripresa に無い。閉じている間に譜面の再生を見せる。
  - 製品名は「Lily# Studio」と呼ぶ (オーナーの指示、2026-12-27)。題字と声 ("Lily Sharp Studio") を替えた。メニューの
    項目名「Lily# Score」は画面のままにしている。`lily-story` はまだ「Lily#」のまま。
  - 最後の一言は語尾が上がって終わっていた (オーナーの指摘)。Qwen は文が変わると抑揚も変わる。言い回しを
    いくつか作り、語尾の音の高さを測って、下がって終わる文を選ぶ (今の文は 171→90 Hz)。
  - `start` は 24 秒: 声が終わってから進捗だけが映る時間を 3 秒ほどにした (最初は 33 秒で、無音の進捗が長かった)。
    フォルダを選ぶダイアログは出るのが遅れる時がある。`do wait for` で待つと、すぐ出た回もダイアログが 5 秒近く
    映る (オーナーの指摘) ので、待つ行は置かない。代わりに、撮っている間も押す相手を 4 秒まで探すようにした
    (`Record.cs`)。それでも出ない回は「the editor did not answer」で撮影が止まるので、撮り直す (3 回に 1 回ほど)。
    `stems.mp3` は台本のフォルダの外 (`samples/lily-stems-sound/`) に置く: 台本のフォルダは丸ごと写されて動画の
    中で開かれるので、中にあるとファイルを選ぶダイアログの一覧に映る (オーナーの指摘)。
  - 再生ボタンの隅のマイクは、歌う声の状態: 歌唱エンジンが無いと赤、歌わせている間は灰色、済むと青。撮影用の
    VS Code は設定が空なので赤だった (オーナーの指摘)。`ripresa record … --setting <名前>=<値>` を足した
    (`Program.cs`): 撮影用の VS Code の設定に 1 つ足す。この動画は
    `--setting "cantoria.diffsinger.voicesFolder=<DiffSinger の声のフォルダ>"` を付けて撮る (英語を歌える声が要る。
    この PC では Qixuan)。道は PC ごとに違い、ホームの名前を含むので、台本にも文書にも書かない。
    歌った声は動画では鳴らない (Score の Play を切っているため)。
  - 歌唱エンジンを渡さずに撮ると、右下に通知「Lily#: a singer line is not sung: no engine is set up」が出て、
    遅い回はプレビューの歌詞に重なる。`--setting` で声を渡せば出ない (上の項)。
  - 声では LRCLIB の名前を出さず「an open lyrics database」と言う (オーナーの指示)。字幕も「a lyrics database」。
  - Lily# のサイトと README に載せた (`C:\MyProj\LilySharp\site\videos\from-a-recording.mp4` と `.png`、1280×720、crf 27)。
    動画を作り直したら、そちらも作り直してコミットする (表紙の絵は歌詞を囲んだコマ)。
  - 音は耳で聞いていない (区間ごとの音量と、組んだ音の位置が画面の小節と合うことをコマで見た)。
  - `do click … after 6s` を足した (`Gestures.cs`): 前の操作から、その秒数だけ間を空ける。point、click、choose に付く。
  - 絵だけのボタンは、同じ言葉を書いたボタンが見えている時、ツールチップの言葉で指せる (`WindowText.cs`):
    ミキサーを開くと Score の「Play」が見えるので、再生は `do click "Play from the A flag" in preview` と書く。

## 残っていること

PowerShell.MCP の動画は今のままで終わり。GitHub には載せず、作り直さない (オーナーの決定、2026-12-25)。
後で公開することになったら、次の 2 つを先に見る:

- 場面 `typed` の「AI は見ずに使える」は言い過ぎになりうる。AI は同じセッションの `$key` を読める。
  「チャットには出ない」なら正しい。直すのは文だけで、撮り直しは要らない。
- 映り込みの検査。抜き出して見たコマにユーザー名とホームのパスは無かったが、全コマは見ておらず、
  `ripresa inspect` (tesseract が要る) も通していない。

Ripresa: 残りは無い。VS Code 拡張と MCP サーバー (`%LOCALAPPDATA%\Ripresa\mcp`、Claude Code に `ripresa` の名で
登録済み) は 2026-12-25 の版。コードを変えたら `tools/Package-And-Install.ps1` と `tools/Deploy-Mcp.ps1` で更新する。

PowerShell.MCP (別のリポジトリ):

- プロンプトへの答えが 1 文字欠ける不具合の修正 `18303b1` はプッシュ済み。変更履歴の 1.19.0 に入れてあるが、
   リリースはしていない。`cmd /c pause` のような外部プログラムと `$Host.UI.RawUI.ReadKey()` は直していない。

## PowerShell.MCP の動画の作り方

要る物: Windows、.NET SDK、`gfxcapture` のある ffmpeg (8.1 で確認)、サインイン済みの Claude Code、
`18303b1` を含む PowerShell.MCP、Qwen の声 (`tools/Get-Voice.ps1 qwen`)。
`pwsh-mcp.json` は PowerShell.MCP が `C:\Program Files\PowerShell\7\Modules` にある前提。

```powershell
dotnet build src/Ripresa.Cli
$ripresa = 'src/Ripresa.Cli/bin/Debug/net8.0/Ripresa.Cli.exe'

# 出力先の道は画面に映る。ユーザー名の入らない短い道にする
subst S: <空のフォルダ>
& $ripresa record samples/pwsh-story/pwsh-story.ripresa --out S:\pwsh --all
& $ripresa render samples/pwsh-story/pwsh-story.ripresa --format narrated `
    --out samples/ripresa-out/pwsh-story --events S:\pwsh\events.jsonl --frames S:\pwsh\frames
```

- Claude Code は初めての `<out>/sandbox` を信頼してよいか 1 度尋ねる。撮影の前にそのフォルダで開いて答えておく。
- 撮影は約 5 分。語りは、変えた文 1 つに 1 分前後 (GPU なし)。
- 文だけを直すなら撮影は要らない。上の `render` に、残してある素材を渡す:
  `--events samples/ripresa-out/pwsh-story-console-take/events.jsonl --frames samples/ripresa-out/pwsh-story-console-take/frames`
- `--format narrated` を忘れると、声の無い `pwsh-story-default.mp4` ができる。
- 終わったら `subst S: /d`。

## コンソールの撮影のしくみ

| ファイル | 役割 |
|---|---|
| `ConsoleReplay.cs` | 台本を再演する。VS Code 側の `extension.ts` と同じマーカーの約束を C# で行う |
| `ConsoleStage.cs` | 窓を開き、大きさを揃え、1 つずつ録り、並べて 1 枚の絵にする。開いた物を最後に閉じる |
| `ConsoleHand.cs` | 1 つのコンソールに付く補助プロセス (`ripresa console-hand <pid>`)。打つ、押す、読む |

- 窓は昔ながらの conhost で開く。Windows Terminal の窓は対象にしていない。
- プログラムが自分で開いた窓は、台本で開いたプロセスの子孫であることで見分け、待っていた名前を付ける。
- 日本語のコードページのままだと字体が日本語用になり、`\` が `¥` に見える。それで UTF-8 (65001) に変えている。
- conhost はシェル経由で始める。直接始めると、撮影する側の出力に画面の制御文字が流れ込む。
- 窓が使うホームと APPDATA は撮影専用。本物のホームは `RIPRESA_HOME` で渡す。
  `ask.cmd` は Claude Code にだけ本物を渡し、PowerShell.MCP のコンソールには撮影用の APPDATA を渡す。
  これで撮影者の PSReadLine の履歴が映らず、履歴に書き足しもしない。
- PowerShell.MCP は `--no-profile --console-launch minimized` で起動する。前に出てこない窓を Ripresa が広げる。

## つまずいた所

- `ffmpeg timed out`: 2 つの原因があった。(1) ffmpeg 9.0 は、動かない窓の写真を 1 枚書いた後も次のコマを待って
  終わらない。写真が書き終わったら Ripresa が終わらせるようにした (`EditorWindow.Still`)。コンソールの撮影も同じ
  道を通るが、直した後のコンソールの撮影は試していない。(2) CPU がほかの仕事で埋まっていると、場面の変換が 3 分を
  超える。撮影の前に CPU が静かなことを確かめる。
- `files of an earlier recording are still in use`: `<out>/sandbox` を使っているプロセスが残っている。
  前回は、手で開いて試した Claude Code の窓だった。
- AI の答えとコマンドは撮るたびに変わる。待つ文字は、どう答えても出る物にする (`17 characters`、ログの時刻など)。
  人が打つコマンドも、AI が `$errs` をどんな形で残しても動く物にする。`Group Filename` は、AI が行の文字列だけを
  残した回に空の表になったので、`$errs -match 'Certificate'` に替えた。
- `record` が成功しても中身が正しいとは限らない。その空の表も「成功」だった。各場面の終わりのコマを見る。
- 曲の 1 小節は 2 秒。場面の長さを変えるなら 2 秒の倍数にし、曲の区切りと `format` の秒数も合わせる。
- 台本に `api key: abc` や `password=…` のような「名前と値」、`sk-…` のような鍵の形があると、check が秘密情報として
  止める (ripresa160)。作り物の鍵も、この形にしない。値の無い `API key: ` (尋ねる文) と、`*` で伏せた値は止めない。
  `ripresa inspect` も同じ決まりでコマを見る。

## 約束

- コミット、プッシュ、公開は、それぞれオーナーの了承を得てから。
- 公開リポジトリなので、ユーザー名、ホームのパス、メールアドレスを文書にも絵にも入れない。
- `.lys` は Lily# の MCP ツールで書く。
- PowerShell.MCP のビルドと配置はオーナーが行う。
