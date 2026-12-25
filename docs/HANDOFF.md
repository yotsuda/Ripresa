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
- Lily# の紹介動画の撮り直しは別の PC で進める。ここでは扱わない。

## 残っていること

動画を公開する前に:

1. **「AI は見ずに使える」の言い方 (オーナーの返事待ち)**。場面 `typed` の `voice` と `caption`。AI は同じ
   セッションの `$key` を読めるので、言い過ぎになりうる。「チャットには出ない」への変更を勧めてある。
   直すのは文だけで、撮り直しは要らない。`claim` も同じ意味なので合わせる。
2. 声と曲のバランスを、人の耳で確かめる。測った値は書き出し後で -17.4 LUFS、true peak -4.2 dBTP。
3. 映り込みの検査。抜き出して見たコマにユーザー名とホームのパスは無かった。全コマは見ておらず、
   `ripresa inspect` (tesseract が要る) も通していない。

Ripresa:

4. VS Code 拡張と MCP サーバーは、コンソール対応の後に作り直していない。入っている古い版は新しい書き方を
   知らない。`tools/Package-And-Install.ps1` と `tools/Deploy-Mcp.ps1` で更新する。
5. `samples/pwsh-story/One-Console.lys` の先頭のコメントの秒数が古い (82 秒とあるが 84 秒)。正しくは
   Hook 0、Ask 8、Share 24、Secret 34、Typed 44、Edit 56、Install 68、Home 78。曲そのものは場面と合っている。
   Lily# の MCP ツールは、別の曲の上書きと見なして書き換えを断った。

PowerShell.MCP (別のリポジトリ):

6. プロンプトへの答えが 1 文字欠ける不具合の修正 `18303b1` はプッシュ済み。変更履歴の 1.19.0 に入れてあるが、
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

- `files of an earlier recording are still in use`: `<out>/sandbox` を使っているプロセスが残っている。
  前回は、手で開いて試した Claude Code の窓だった。
- AI の答えとコマンドは撮るたびに変わる。待つ文字は、どう答えても出る物にする (`17 characters`、ログの時刻など)。
  人が打つコマンドも、AI が `$errs` をどんな形で残しても動く物にする。`Group Filename` は、AI が行の文字列だけを
  残した回に空の表になったので、`$errs -match 'Certificate'` に替えた。
- `record` が成功しても中身が正しいとは限らない。その空の表も「成功」だった。各場面の終わりのコマを見る。
- 曲の 1 小節は 2 秒。場面の長さを変えるなら 2 秒の倍数にし、曲の区切りと `format` の秒数も合わせる。
- 打つ文に `api key:` のような形があると check が秘密情報として止める。鍵は作り物を使う。

## 約束

- コミット、プッシュ、公開は、それぞれオーナーの了承を得てから。
- 公開リポジトリなので、ユーザー名、ホームのパス、メールアドレスを文書にも絵にも入れない。
- `.lys` は Lily# の MCP ツールで書く。
- PowerShell.MCP のビルドと配置はオーナーが行う。
