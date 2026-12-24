# Ripresa の詳細

> Write the storyboard. Check the claim. Shoot it again.
> 絵コンテを書き、主張と画面を check し、何度でも撮り直す。

ソフトウェア製品紹介動画を、タイムライン編集ではなく読めるテキストの
絵コンテ (`.ripresa`) として宣言する DSL。始め方は [README](../README.md) に。
Ripresa（リプレーザ）はイタリア語で「撮影」「再開・撮り直し」。

## 中身

- `src/Ripresa.Core` — C# コア。
  - `Syntax.cs`: red-green tree。green は不変・位置なしで共有可能、
    red は親と絶対位置を持つ軽量ラッパー。トークンを全部つなぐと
    元のソースに完全一致する (full-fidelity)。
  - `Parser.cs`: 行指向・インデントで節を束ねる文法。未知の行でも
    落ちず、診断として残る。
  - `Model.cs`: film / scene / clause の意味モデル。
  - `Check.cs`: 常駐 check。主張に対応する `expect`／`show` がない、
    最上級の主張、未知の show 先・カメラ先・操作・観測不能な expect 形、
    座標クリック、字幕・ナレーションが読み切れない、秘密情報・個人情報
    (メールアドレス、ホームパス) の映り込み、音楽のライセンス未宣言、
    絶対パスの素材、無音形式なのに字幕なし／ナレーションあり、
    ループがタイトルで閉じない、場面の合計が format の尺と合わない、
    場面名の重複、未知の節、などを止める。
- `src/Ripresa.LanguageServer` — stdio の LSP サーバー。
  check 診断の publish、キーワードのホバー、補完、
  film/scene のドキュメントシンボル。外部パッケージなし。
- `src/Ripresa.Core/Capture.cs` — 一次撮影。絵コンテを撮影プラン
  (場面・時刻付きステップ列) にコンパイルし、アダプタが実行して
  イベントログ (`events.jsonl`) を残す。画面録画ではなくイベントログが
  レンダラの素材になる。`expect` が失敗・観測不能なら撮影は止まる。
  - dry-run アダプタ: 何も変更せず、操作語彙と参照パスの存在を検証し、
    `expect` は pending として残す (推測で通さない)。
  - filesystem アダプタ: 絵コンテフォルダのサンドボックスコピー上で
    copy / replace / terminal.run を実際に実行し、観測できる `expect`
    (rows、title) を評価する。製品固有の観測は製品アダプタの仕事で、
    ここでは止まる。
  - Soro アダプタ (`--adapter soro [--soro-cli <path>]`): filesystem
    アダプタを包み、開いた `.soro` book を Soro 自身の CLI
    (`soro check <book> --brief`、終了コード 0/1 と所見報告) で観測する。
    `expect check passes` と `expect diagnostic contains "..."` が
    観測できる。ファイルが変わると前回の観測は捨てて測り直す。
    `expect recalculated < total` は、Soro が再計算セル数を CLI/MCP の
    どちらにも出していないため、まだ観測できない。Soro 側にその数を
    出す口が要る (下の次の一手)。
- `src/Ripresa.Core/Render.cs` — レンダラ。絵コンテとイベントログから
  タイムライン (`timeline.json`) を作り、場面ごとのフレームカード
  (SVG、字幕と撮影の証拠入り)、アニメーションする HTML プレビュー、
  ffmpeg があれば MP4 を出す (`--gif` で無音ループ GIF も)。
  動画は場面ごとに作って (`Parts.cs`、出力先の `parts/`) つなぐので、
  作り直すのは前回と見た目が変わる場面だけ。音だけの変更なら絵は描き直さない。
  `render --frames <dir>` で実画面を取り込める: 外部レコーダが場面ごとに
  `<場面名>.png` (または `NN-<場面名>.png`、jpg/webp 可) を置くと、
  その場面だけ実スクリーンショットに差し替わり、1280x720 への
  フィット、カメラ指示 (push はゆっくり寄る、pull は引く) のズーム、
  字幕帯の焼き込みが効く。無い場面は絵コンテカードのままで、
  timeline.json と標準出力がどちらか明記する (実画面のふりをしない)。
  動きは後付けで決定性的: 場面ごとにカーソルが見せる面へ移動して
  クリックの輪を出し、type/edit の場面では入力テキストが現れ、
  場面の出入りは 0.4 秒のフェード。同じ絵コンテなら同じ動きになる。
  `render --format all` で宣言した全形式を生成する (16:9 は 1280x720、
  9:16 は 720x1280、1:1 は 1080x1080)。場面の `only <形式>` /
  `except <形式>` で形式ごとに場面を取捨でき、尺の予算 check も
  形式ごとの合計で見る。サンプルは readme-loop 30 秒と social 18 秒。
- `src/Ripresa.Core/Record.cs` — 外部レコーダ。VS Code API は自分の
  ウィンドウを撮れないので、拡張側が撮影プランを再演して場面境界で
  マーカー (`markers/<場面>.ready`) を書き、外部のレコーダが OS の
  スクリーンショット道具で撮って ack を返す、ファイル越しの約束。
  `ripresa record <file> --out <dir>` が隔離プロファイル (テーマ・
  フォント固定、更新・通知なし) と起動コマンドを用意し、マーカーを
  待って `frames/<場面>.png` と `environment.json` を書く。
  エディタは絵コンテフォルダのコピー (`<dir>/sandbox`) を開く。
  ファイル操作と `expect` は拡張から record へ依頼し
  (`markers/step-<n>.request` → `.result`)、`--adapter` で選んだ
  アダプタが実行・観測する。観測できなければ再演は止まる。
  拡張側は `Ripresa: Record` コマンド。
- `src/Ripresa.Core/Freshness.cs` — 鮮度検出。動画を作ったときの
  events.jsonl を基準に、今の製品で撮り直して比べる。通っていた
  expect が落ちた場面、証拠の文言が変わった場面、消えた場面を名指しし、
  撮り直すべき場面だけを出す。`ripresa verify <file> --baseline
  <events.jsonl>` は古ければ終了コード 1 (CI で動画の鮮度を守れる)。
  shoot は storyboard.sha256 も書くので、絵コンテ自体の変更も分かる。
- 操作の録画 (Windows): `do select` / `go` / `type` / `press` / `point` / `click` / `right-click` / `choose` のある場面は
  `ripresa record <file> --out <dir> --extension <製品の拡張の id か .vsix>` で
  実際の VS Code の窓だけを録画する。窓は専用のプロファイルとホームで開き、
  終わると閉じる。キーは送らず、そのキーに割り当てられたコマンドを実行する。
  時刻割り (`Gestures.cs`) は場面の秒数から決まり、`render` はそれに合わせて
  押したキーを字幕の上に出す。例: `samples/lily-transpose.ripresa`。
  操作は開いたファイルに対して行い、拡張は実際に操作した時刻も
  記録し (`frames/<場面>.times.json`)、キーと注目の枠はその時刻に出す。
  予定より 2.5 秒を超えて遅れたら撮影を止める。
- 終わりを待つ: `do wait for "文字"` (`in preview` / `in editor` も可) は、その文字が画面に
  出るまで待つ (14 分まで)。場面の最初の操作より前に書けば、待つ間は映らない。
  操作の後に書けば (2 分まで)、待ち始めと終わりだけを映し、間は切る。
  待ち時間を切ったことは、字幕などで見る人に伝えること。
- ターミナル: `do terminal.open "名前" "プログラム" "引数" …` で開き (2つ目からは横に並ぶ)、
  `do go to terminal "名前"` の後の `type` と `press` はそこへ届く。
- コンソールの窓 (Windows): `do console.open "名前" "プログラム" "引数" …` のある台本は、VS Code を使わず、
  本物のコンソールの窓で撮る (`ripresa record <file> --out <dir>`。`--extension` は要らない)。
  プログラムが自分で開く窓は `do wait for console "名前"` で待ち、その名前を付ける。
  `do go to console "名前"` の後の `type` と `press` はそこへ届く。文字を待つ・指すときは
  `in console "名前"` と書ける。窓は 1 つずつ別々に録り、動画では開いた順に並べる (2 つまで)。
  窓は前に出さず、ほかの窓が重なっていても映らない。大きさと字体は Ripresa が決める。
  例は samples/pwsh-story (Claude Code と PowerShell.MCP)。
- 見せ方: `camera follow` は、書いている行・指した所・押した所へ寄り、しばらく何も
  なければ窓全体へ戻る (`CameraMove.cs`)。寄っても字がぼけないよう、窓は画面より
  細かい 2880x1620 で録る。`show words "…" "…"` は大きな言葉を 1 つずつ見せる
  カードで、動画の始まりに使う。
- 撮り直し (`Takes.cs`): 同じ `--out` へもう一度 `record` すると、変わった場面だけを
  撮る。手前の場面は録画せずに操作だけを早送りする。撮り直すのは、その場面の操作・
  秒数・`expect` か、手前の場面の操作が変わったとき。字幕・声・カメラだけの変更では
  撮らない。素材のファイル、製品の拡張、VS Code の版が変わると全部撮る。
  `--all` でいつでも全部撮れる。失敗しても、撮れた場面は次に使う。
- `src/Ripresa.Core/Inspect.cs` — 実フレーム検査 (録画クリップは
  1 秒ごとに 1 枚。1 秒未満しか映らないものは見逃しうる)。記録した
  スクリーンショットを OCR (tesseract) し、絵コンテではなく画面自体に
  秘密情報・個人情報が映っていないか、主張の数値が画面に見えているかを
  止める。`ripresa inspect <file> --frames <dir>`。OCR が無い環境では
  その旨を出して止まる (検査したふりをしない)。
  媒体適合も check に入った: アスペクト比ごとの字幕の行数上限、
  9:16 の安全域、形式の容量予算 (`max10MB`) をレンダラが警告する。
- 決定性: film に `seed 42` と `freeze "..."` を宣言でき、
  アダプタが `RIPRESA_SEED` / `RIPRESA_FROZEN_AT` として製品側へ渡す。
  seed が無ければ check が知らせる。
- `src/Ripresa.Mcp` — 読み取り専用 MCP サーバー (stdio)。
  `ripresa_check` / `ripresa_plan` / `ripresa_timeline` /
  `ripresa_validate`。ファイルへは書き込まない。AI が絵コンテを
  下書きし、保存前に検証し、人間が編集する形。`GUIDE_FOR_LLM.md` 付き。
- テンプレート: `ripresa new readme-loop|feature|changelog [out.ripresa]`
  で check を通る型から始められる (上書きはしない)。
  HTML プレビューには再生／一時停止とスクラブバーが付いた。
- 音: ナレーション形式では場面の `voice "..."` を読み上げ、
  直後に書いた操作と同時に始める (操作より前なら場面の頭)。英語は
  Kokoro (Apache-2.0、`tools/Get-Voice.ps1` で入れる。この PC の中で動き、
  文を外へ送らない)、それ以外と Kokoro が無いときは OS の声
  (Windows SAPI / macOS `say` / Linux espeak)。声は film の `narrator af_heart`
  で選ぶ。もっと流暢な声は `narrator aiden` か `ryan` (Qwen3-TTS、Apache-2.0、
  `tools/Get-Voice.ps1 qwen` で入れる。約 3.6 GB、これも PC の中だけで動く)。
  GPU が無いと 74 秒の動画で 10 分ほどかかるが、作るのは変えた文だけ。
  場面に収まらない文や、`narrator` に書いた声が動かないときは、render は止まる。
  声は -16 LUFS に揃える。無音形式には音を付けない。
  声が無い環境ではナレーションが無いことを警告する。
- 音楽: `music "bgm.mp3" license "CC0"` を絵コンテの先頭近くに書く。
  声より 14 dB 小さく入り、話している間はさらに少し下がり、終わりで消える。
  元の音の大きさは測って揃えるので、曲を替えても音量は変わらない。
  好みで `volume -3dB` のように足し引きする。動画より短い曲は繰り返す
  (残り 5 秒以内なら始め直さない)。
  Lily# の譜面 `music "bgm.lys"` もそのまま書ける。Lily# の VS Code 拡張と
  サウンドフォント拡張 (yotsuda.lilysharp、yotsuda.lilysharp-soundfont) を使って
  演奏する。別の場所の物は `RIPRESA_LYSC` と `LILYSHARP_SOUNDFONT` で指す。
  曲が無い、演奏できないときは render は止まる。曲を変えても撮り直しは要らない。
- 曲と出来事を合わせる: 見せ場を `cue "グラフが出る"` と書く。直後の操作の瞬間、
  操作より前なら場面の頭を指す。`ripresa cues <file> [--frames <dir>] [--tempo 100]`
  が、場面・声・cue の時刻と、cue ごとに小節の頭が来る小節数とテンポを出す。
  作曲する人や AI はそれを見て書く (MCP の `ripresa_cues` も同じ)。`--frames` に
  撮影の frames を渡すと実際の時刻、無ければ予定の時刻。曲への反映は自動ではない。
- 製品が鳴らす音: 場面に `play "song.mp3"` と書くと、直後の操作と同時に鳴り、場面の
  終わりまで続く。その間 `music` は止まり、声の間は小さくなる。`from 8s` は曲の途中から、
  `for 12s` は長さ、`after 0.6s` は操作から鳴り出すまでの遅れ、`volume -3dB` は音量。
  録画には製品の音は入らない。ここに書いたファイルを重ねるので、製品が実際に鳴らす
  のと同じ物を書き、画面の動きに合うよう `after` を決める。
- 録画素材: frames フォルダに `<場面>.mp4` (mov/webm 可) を置くと
  静止画より優先され、場面の尺へ切り詰め／最終フレームで延長して
  字幕帯を焼き込む。実カーソルが入っているので合成カーソルは付けない。
- Lily# アダプタ: `ripresa shoot --adapter lily [--lysc-cli <path>]`。
  `lysc check` で `expect check passes` / `diagnostic contains`、
  `lysc notes` で `expect notes > N` を観測する。
  サンプル絵コンテ `samples/lily-readme.ripresa` 付き。
  組版は決定論的なので、場面フレームは `lysc png` でも作れる。
- Kakiwari アダプタ: `ripresa shoot --adapter kakiwari [--kakiwari-cli <path>]`。
  全スライドが収まること、収まらない箇所の診断、`expect slides > N` を
  観測する。サンプル絵コンテ `samples/kakiwari-readme.ripresa` 付き。
  check の口は MCP / language server が実物なので、CLI 形は仮置き。
- Suonatore アダプタ: 場面に `play "score.lys"` と宣言し、
  `expect audio audible` (無音でない) と `expect audio changed`
  (編集前後で音が違う) をバウンス WAV の RMS と差分で観測する。
  サンプル `samples/suonatore-readme.ripresa` 付き。
  実物には Suonatore 側のオフライン・バウンスの口が要る。
- `src/Ripresa.Cli` — `ripresa check <file>`、
  `ripresa preview <file> [out.html]` (絵コンテ／タイムライン表示)、
  `ripresa shoot <file> --out <dir> [--dry-run]` (撮影プラン実行)、
  `ripresa render <file> --out <dir> [--events events.jsonl] [--gif]`
  (タイムライン・プレビュー・MP4、`--gif` で GIF も)。
- `editors/vscode` — VS Code 拡張。シンタックスハイライト、
  言語サーバー (拡張に同梱)、絵コンテのプレビュー
  (エディタ右上のボタンか Ctrl+K V)。プレビューは形式ごとに再生でき、
  カードは `render` と同じ `Ripresa.Core` が描く。編集とカーソルに追随し、
  クリックで該当行へ移る。`ripresa-out` (絵コンテの横か、上のフォルダ) に
  撮影したフレームがあればカードの代わりに実画面が出る。Render video で
  選んだ形式の動画を作り、Video でそれを再生する。絵コンテかフレームが
  動画より新しければ、古いと表示する (`<動画>.render.json` に記録)。
- `samples/soro-readme.ripresa` — Soro README 用 30 秒無音ループの絵コンテ。
  check 診断なし。`samples/demo/` は合成の小さいデモ素材で、
  dry-run は完走するが、実撮影は rows > 1000000 の expect で正しく止まる。
- `samples/lily-story/` — Lily# の紹介動画 (約 93 秒、英語のナレーション)。録音 (.mp3) から
  楽譜を起こし、再生し、直し、何も無い所から書く。撮り方は絵コンテの先頭にある。
- `tests/Ripresa.Tests` — 依存なしの自己テスト。
- `tools/Package-And-Install.ps1` — ビルド、自己テスト、VS Code 拡張の
  パッケージとインストール。`tools/Deploy-Mcp.ps1` — MCP サーバーの配置。

## 動かし方

```sh
dotnet run --project tests/Ripresa.Tests
dotnet run --project src/Ripresa.Cli -- check samples/soro-readme.ripresa
dotnet run --project src/Ripresa.Cli -- preview samples/soro-readme.ripresa preview.html
dotnet run --project src/Ripresa.Cli -- shoot samples/soro-readme.ripresa --out ripresa-out --dry-run
dotnet publish src/Ripresa.LanguageServer -c Release
# editors/vscode で npm install && npm run compile し、
# tools/Package-And-Install.ps1 なら言語サーバー込みで入る
```

## 検証状況 (2026-12-24)

Windows 11 / .NET SDK 11 / ffmpeg 8.1 / VS Code 1.151 で、Soro と Lily# の動画を実機で撮って
確かめた (`samples/soro-story.ripresa`、`soro-tour.ripresa`、`lily-transpose.ripresa`、`lily-story/`)。
macOS と Linux では動かしていない。`ripresa inspect` は tesseract のある環境で試していない。
Kakiwari と Suonatore のアダプタは、実物の CLI ではまだ観測していない。
`do edit` を実行できるアダプタはまだ無い。

## ライセンス

Apache-2.0。[LICENSE](../LICENSE)、[NOTICE](../NOTICE)、
[THIRD-PARTY-NOTICES.md](../THIRD-PARTY-NOTICES.md) を参照。
