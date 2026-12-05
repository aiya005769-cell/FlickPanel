# FlickPanel

Gboard のように斜めに払っても入力できる、日本語 12 キーのフリック入力パネル（Windows 11 / WPF）。
かなはひらがなのまま入力し、パネル上部の候補バーで漢字に変換する（Gboard・iPad と同じ。変換には Windows 組み込みの日本語変換を使い、オフラインで動く）。useImeComposition: true にすると、以前のように Microsoft IME に変換を任せる方式に戻せる。

## 実行

- `publish\FlickPanel.exe` を起動するとタスクトレイに「あ」アイコンが出て常駐する（起動しただけではパネルは出ない。.NET 10 デスクトップランタイムが必要）
- 終了はパネル右上の ✕。パネル上端の帯をドラッグすると移動できる（位置は保存される）
- 右下の斜線のつまみをドラッグすると大きさを変えられる（大きさも保存される）。つまみはパネルの角の少し外側からでも掴める。ドラッグ中は今の見た目をそのまま伸び縮みさせて軽く動かし（文字が少し伸びて見える）、指を離したときにキーを並べ直す
- パネルの周り（初期値 40 DIP、約 1cm）は「押しても何も起きない」帯になっている。キーを打つ手が周りに触れても、後ろのタブやボタンが押されない（見えないが、マウスのクリックも受け止める。`guardMargin` で幅を変えられる。0 でなし）
- 入力欄（検索バー・メモ帳の本文など）を指やペンでタッチすると自動で出てくる。マウスやタッチパッドで操作したときは出ない
  - 出すのは、タッチした位置がその入力欄の上だったとき、またはタッチの直後にフォーカスが新しい入力欄に移ったとき。入力欄にフォーカスが残ったままページをスクロールした・別の所を触った、では出ない（タスクバーの検索だけは例外）
  - タッチした位置は、タッチスクリーンの生データ（Raw Input の HID レポート）から読む。Chrome・Edge などは指で触ってもマウスカーソルが動かないため
  - ボタン・ラジオボタン・チェックボックス・一覧の項目（デスクトップのアイコンなど）は入力欄と見なさない
  - 判定の記録：`%APPDATA%\FlickPanel\touch.log`（欄の種類だけで、入力した文字は記録しない）
- タッチした入力欄のある画面に出る（タッチモニターを 2 台目の画面としてつないだときも、そちらに移る）
- 入力欄以外にフォーカスが移ると自動で隠れる（検索を実行した、ボタンやメニューを押した、別のアプリに移った など）
- 右列 2 段目の「隠す」でも隠せる（通知は出ない。入力していたアプリは前面のまま）
- タスクトレイの「あ」アイコンをクリックすると手動で表示／非表示（右クリックで 表示 / 隠す / 終了）
- Windows 標準のタッチキーボードも一緒に出てくる場合は、Windows の設定 →［時刻と言語］→［入力］→［タッチ キーボード］で出ないようにする

## 変換（候補バー）

- かなを入れると、パネル上端の帯に変換候補が並ぶ。タップするとその語に置き換わって確定する
- かな面の句読点（、。？！・）は読みの続きとして入り、そこでは確定しない（例：きょうは。→ 今日は。）
- 帯の右端の ∨ ボタンで候補の一覧を開く（キーの上に表で並ぶ。指でなぞるとスクロール、タップで選ぶ。∧ で閉じる）
- 読みがある間、右列の「空白」は「変換」、「改行」は「確定」になる。変換を押すたびに次の候補に切り替わり、確定でそのまま確定
- 入れた読みを置き換えるのは、パネルだけで入力しているあいだだけ。パネル以外をクリックした・物理キーボードを打った・別のアプリに移ったときは、置き換えの対象から外す（関係ない文字を消さないため）
- かなを入れるとき、入力先の IME が ON なら自動で OFF にする（IME に二重に変換させないため）

## 音声入力

- 左上のマイクボタンで、Windows の音声入力（Win+H と同じ）を呼び出す。聞き取りと文字の入力は Windows が行い、画面下に Windows の音声入力ツールバーが出る
- 止めるのも Windows 任せ（ツールバーのマイクを押す／しばらく話さないと止まる）。インターネット接続と「オンライン音声認識」のオンが必要
- `windowsVoiceTyping: false` にすると、パネル内の音声入力（3 秒話さないと止まる。聞き取り中の文をパネル左上に表示）に戻る。その場合の認識は `onlineVoice` で選ぶ（true：Windows のオンライン音声認識、false：オフラインのエンジン。どちらも Win+H より精度は低い）
- パネル内の音声入力がうまく動かないときの記録：`%APPDATA%\FlickPanel\voice.log`

## スクリーンショット

- マイクの右のはさみボタンで、範囲を選ぶスクリーンショット（Win+Shift+S と同じ）を起動する

## コピー・貼り付け

- 上の帯の右上（✕ の左）のボタンで、入力先のアプリにコピー（Ctrl+C）・貼り付け（Ctrl+V）を送る。入力中の読みがあれば先に確定する
- 真ん中の移動用の線（━━━）はいつも出す。パネルが細くてボタンと重なるときは、ボタンを少し細くし、線を短くしてボタンの間に置く（帯のどこを持っても動かせる）

## 入力面（Gboard の 12 キーに準拠）

| キー | かな面 | 英字面 | 数字面 |
|---|---|---|---|
| 左上 | ☆123 → 数字面 | ☆123 → 数字面 | あいう / abc → 元の面に戻る |
| 左下 | ABC → 英字面 | あいう → かな面 | 英字面 / かな面へ |
| 文字キー | あ〜わ、、。？！ | @#/&_ ABC DEF GHI JKL MNO PQRS TUV WXYZ '"() .,?! | 1〜0、()[] .,-/（フリックで ☆♪→ ¥$€ %°# ○*・ +×÷ <=> 「」: 〒々〆 ^\|\\ 〜…） |
| 左下の右隣 | 小゛゜（つ→っ→づ のように小書きが先） | a/A（直前の英字の大文字・小文字を入れ替え） | ()[] |

- 英字・数字・記号は半角のまま直接入る（IME を通さない）。英字面・数字面の「空白」は半角スペース
- 右列は上から ⌫・隠す・空白（変換）・改行（確定）。隠すは少し短く、改行は少し長い
- 改行キーを長押しすると Shift+Enter（チャットなどで Enter が送信になる入力欄でも、送信せずに行を変える）。長押しが効くとキーの色が変わる
- 文字のない方向（例：ABC キーの右・下）に払っても、近い方向の文字が入る

## 別の PC に入れる（配布用）

- `dist\FlickPanel.zip`（中身は `dist\FlickPanel\`）を USB メモリなどでコピーし、展開して「インストール.cmd」をダブルクリックする
- .NET を含めた版なので、別の PC に .NET を入れる必要はない（exe は約 78MB）
- 詳しくは zip の中の「はじめにお読みください.txt」
- 配布用を作り直すとき：

```powershell
dotnet publish src\FlickPanel\FlickPanel.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -p:DebugType=none -o dist\FlickPanel
```

  そのあと `dist\FlickPanel` を zip にする（install.ps1・インストール.cmd・アンインストール.cmd・はじめにお読みください.txt は残る）

## インストール（パソコン起動時に自動で起動）

```powershell
powershell -ExecutionPolicy Bypass -File .\install.ps1
```

- `publish\FlickPanel.exe` を `%LOCALAPPDATA%\Programs\FlickPanel` にコピーし、サインインの 10 秒後に起動するようタスク スケジューラに登録する（タスク名 `FlickPanel`。管理者権限は不要）
  - スタートアップ一覧（`HKCU\...\CurrentVersion\Run`）は新しい Windows で黙って飛ばされることがあったので使わない
- 作り直したあと（`dotnet publish` のあと）にもう一度実行すると、新しい版に入れ替わる
- 自動起動だけ止めたいとき：タスク スケジューラで `FlickPanel` を無効にする
- やめるとき：`.\install.ps1 -Uninstall`（設定ファイル `%APPDATA%\FlickPanel` は残る）
- **Claude アプリ（Claude Code）の中から実行しないこと**：ファイルとレジストリが Claude 専用の場所に振り替えられ、Windows からは見えず自動起動しない。エクスプローラーから「インストール.cmd」を実行する

## ビルド

```
dotnet publish src\FlickPanel\FlickPanel.csproj -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -o publish
dotnet test FlickPanel.slnx
```

## 設定 `%APPDATA%\FlickPanel\settings.json`

保存すると再起動なしで反映される。

| 項目 | 初期値 | 内容 |
|---|---|---|
| tapMaxDistance | 10 | タップと判定する最大移動距離（DIP）。これ以上動けば必ず上下左右のどれかになる |
| verticalBias | 1.0 | 大きいほど上下を優先。「ほ」が「へ」「ひ」に流れるなら 1.3〜1.5 に上げる |
| longPressMs | 250 | 長押しポップアップまでの時間 |
| repeatDelayMs / repeatIntervalMs | 400 / 50 | ⌫ ← → 空白 のキーリピート |
| panelWidthRatio | 0.28 | panelWidth が null のときのパネル幅（画面幅に対する割合） |
| panelWidth / panelHeight | null | パネルの大きさ（DIP）。右下のつまみで変えると保存される。null なら自動 |
| panelX / panelY | null | パネル本体の左上の位置（周りの帯は含まない）。null なら画面下中央 |
| opacity | 0.95 | 透明度 |
| guardMargin | 40 | パネルの周りの「押しても何も起きない」帯の幅（DIP）。0 でなし |
| enterLongPressMs | 450 | 改行キーを長押しして Shift+Enter（行を変える）になるまでの時間 |
| autoShowOnTouch | true | 入力欄を指・ペンでタッチしたらパネルを出し、入力欄以外にフォーカスが移ったら隠す（マウスでは出ない） |
| windowsVoiceTyping | true | マイクボタンで Windows の音声入力（Win+H）を呼び出す。false でパネル内の音声入力 |
| onlineVoice | true | 音声入力に Windows のオンライン音声認識を使う。false でオフラインのエンジン（精度は低い） |
| useImeComposition | false | true で、かなをローマ字で Microsoft IME に送り変換を IME に任せる（候補バーは使わない。かな面に戻ると IME を自動で ON にする） |
| debugOverlay | false | true でパネル上端に dx・dy・角度・判定結果を表示 |
| logGestures | false | true で `%APPDATA%\FlickPanel\gestures.csv` に 1 操作 1 行で記録 |

## 落ちたとき

- 理由を `%APPDATA%\FlickPanel\crash.log` に記録する。画面の処理中の予期しないエラーは、記録だけして動き続ける
- 終了の後片付けが止まっても、3 秒で必ずプロセスを終わらせる
- 動いているときにもう一度 exe を開くと、動いている方がパネルを出す。動いている方が応答しない（固まっている）ときは、それを終わらせて起動し直す
- タッチは Windows の Pointer 方式で受け取る（古い方式は、画面ロックなどのときに WPF の内部で落ちることがあった）

## 構成

- `src/FlickPanel.Core` — フリック判定（`FlickJudge`）、かな表・ローマ字、濁点の循環、設定。UI 非依存
- `src/FlickPanel` — 盤面 UI、候補ポップアップ、候補バー（ConversionService）、SendInput、IME 切替、パネル外の操作の監視（InputWatcher）、タッチした入力欄の検出（TouchFocusWatcher）、音声入力（VoiceInput）、タスクトレイ、設定ファイルの監視
- `tests/FlickPanel.Tests` — 判定ロジックの xUnit テスト
