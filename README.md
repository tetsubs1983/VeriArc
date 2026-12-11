# VeriArc

Windows 11 向けの「エラーに強いアーカイバ」(.NET 10 / C#)。GUI 版 `VeriArc.exe` とコマンドライン版 `varc.exe`。
RAR・ZIP・7z をはじめ 60 種類以上の形式を解凍でき、壊れたアーカイブもできる限り修復しながら取り出します。

![メイン画面](docs/main.png)

## 特長

- **ダブルクリックでその場に解凍**: 関連付けを有効にすると、アーカイブをダブルクリックするだけで同じフォルダに解凍します (Shift + ダブルクリックで中身を表示)
- **フォルダの自動判定 (スマート解凍)**:
  - 中身がフォルダ 1 つ → そのまま置く (`写真集.zip` → `写真集\`)
  - ファイルが散らばっている (複数のファイルを選んで圧縮しただけ) → **アーカイブ名のフォルダを作って**その中へ
  - ファイル 1 つだけ → そのまま置く (設定で変更可)
  - 同じ名前があれば `写真集 (2)` のように番号を付ける (既存のファイルには触れない)
- **自己修復**: 失敗したファイルは自動で取り出し直します (下記)
- **右クリックメニュー**: VeriCopy と同じく、設定画面でオン/オフ (現在のユーザーのみ・管理者権限不要)
- **安全な解凍**: 隠し一時フォルダに展開して全ファイルの CRC・サイズを確認してから本来の場所へ移すため、途中で失敗・中止しても中途半端なファイルが散らかりません
- **検証付きの圧縮**: 作成したアーカイブを展開し直し、元ファイルと CRC32 を全ファイルで照合してから完成させます

## ダウンロード

[**Releases**](../../releases/latest) から入手してください。Windows 10 / 11 (x64) 用です。

| ファイル | 内容 |
|---|---|
| `VeriArc-Setup-0.3.0.exe` | **インストーラー** (約 64 MB)。ダブルクリックしてインストール (おすすめ) |
| `VeriArc.exe` | GUI 版 (インストールせずに使う場合。単体で動作) |
| `varc.exe` | コマンドライン版 (単体で動作、約 38 MB) |
| `VeriArc-0.3.0-small.zip` | 軽量版 (GUI / コマンドライン、各 約 5 MB)。**.NET 10 デスクトップランタイム**が必要 |

インストーラーと exe にはコード署名をしていないため、初回の実行時に Windows SmartScreen の警告
(「Windows によって PC が保護されました」) が出ることがあります。その場合は「詳細情報」→「実行」で起動できます。
各ファイルの SHA-256 は Releases の `SHA256SUMS.txt` で確認できます。

7-Zip エンジン (7z.dll) は exe に埋め込まれており、初回起動時に
`%LOCALAPPDATA%\VeriArc\bin\` へ展開して使います (exe と同じフォルダに `7z.dll` があればそちらを優先)。

## インストール

![セットアップ](docs/setup.png)

`VeriArc-Setup-0.3.0.exe` を実行し、「インストール」を押すだけです。

- インストール先: `C:\Program Files\VeriArc` (変更可)。ファイルのコピーのときだけ管理者の許可 (UAC) を 1 回求めます。
  右クリックメニュー・関連付け・ショートカットは、管理者ではなく今ログインしているユーザーに登録します
  (管理者として登録すると、別のアカウントに登録されてしまうことがあるため)。ユーザーフォルダなど書き込める場所を選んだ場合は許可を求めません
- 以前の版を `%LOCALAPPDATA%\Programs\VeriArc` に入れていた場合は、更新時に Program Files へ移し、古いファイルを削除します
- 選べる項目: ダブルクリックでの解凍 (関連付け)、**ほかのアプリ (WinRAR など) が既定の種類も VeriArc に切り替える**、右クリックメニュー、スタートメニュー、デスクトップのショートカット
- 新しい版のインストーラーを実行すると、設定を引き継いだまま**更新**します (実行中の VeriArc は確認のうえ終了)
- **アンインストール**: Windows の「設定 → アプリ → インストールされているアプリ」から VeriArc を選んでアンインストール。
  右クリックメニュー・関連付け・ショートカットも削除し、関連付けは VeriArc を入れる前の状態に戻します (設定ファイルを残すかどうかを選べます)

インストーラーは VeriArc.exe と同じ実行ファイルで、ファイル名に `Setup` が含まれているとインストール画面になります
(`VeriArc.exe --install` でも同じ)。

## アイコン

![アイコン](docs/icons.png)

上段がアプリのアイコン (ファスナーで閉じた箱 + 検証済みのチェック)、下段が関連付けたアーカイブのアイコンです。
16〜32px では細部を省いた専用の絵を描き、小さくてもつぶれないようにしています。
`tools\IconGen` (WPF で描画) で `src\Gui\Assets\VeriArc.ico` / `VeriArcFile.ico` を生成します:
`dotnet run --project tools\IconGen -- src\Gui\Assets`

## 対応形式

| | 形式 |
|---|---|
| 解凍 | RAR (RAR5 / RAR4、分割・暗号化・ファイル名暗号化を含む)、ZIP (ZIP64・AES・分割)、7z、tar、gz / tgz、bz2、xz、zst、lzma、Z、LZH / LHA、CAB、ARJ、ISO、UDF、WIM、CPIO、RPM、DEB、XAR、DMG、CHM、NSIS ほか |
| 圧縮 | ZIP (ファイル名は UTF-8、AES-256 暗号化可)、7z (ファイル名の暗号化可)、tar |
| 分割 | `name.part1.rar`、`name.rar + .r00`、`name.zip + .z01`、`name.7z.001` (どのパートを開いても先頭から読みます) |

RAR 形式での**圧縮**はできません。RAR の圧縮方式は公開されておらず、RAR の解凍コード (unRAR) のライセンスでも RAR 圧縮ソフトの作成が禁止されているためです。

## 自己修復の仕組み

解凍に失敗したファイルがあると、次の順に取り出し直します。結果の画面には「何が・なぜ・どう直したか」を表示します。

![修復結果](docs/repair-result.png)

| 段階 | 内容 | 効く例 |
|---|---|---|
| 1. 予備エンジン | 7-Zip とは別実装の SharpCompress で同じファイルを取り出し直す。サイズと CRC が一致したものだけ採用 | ヘッダーの解釈の違い・特定の実装の不具合で失敗する場合 |
| 2. ZIP の構造の再構築 | 末尾の目次 (中央ディレクトリ) を使わず、各ファイルのヘッダーを先頭から走査して目次を作り直す。サイズが記録されていないファイルはデータ記述子を探す・実際に展開してサイズと CRC を求める | 目次が壊れた ZIP、ダウンロード途中で切れた ZIP、先頭にゴミが付いた ZIP |
| 3. 部分的な保存 (設定でオン) | 修復できなかったファイルも、取り出せた部分だけ残す | 一部が壊れても再生できる動画など |

「エラー」の多くは、実際にはデータが壊れていないケースです。VeriArc は次のものを自動で処理します。

- **ファイル名の文字コード**: ZIP の名前が Shift_JIS か UTF-8 (フラグなし) かを判定して文字化けを防ぐ (中国語 GBK・韓国語にも対応)
- **Windows で使えない名前**: `: ? * < > | "` は全角に、`CON` などの予約名・末尾のピリオドや空白は安全な名前に、大文字小文字だけが違う同名ファイルは `(2)` を付けて両方残す
- **危険なパス**: `..\` やドライブ名で解凍先の外へ書き込もうとする項目は解凍先の中に収める。シンボリックリンクは作らない
- **長いパス** (260 文字超)、**先頭に別データが付いたアーカイブ** (自己解凍 exe など)、**後ろに余分なデータがあるアーカイブ**
- **Mac のゴミ** (`__MACOSX`、`.DS_Store`) は除外 (設定で変更可)
- **パスワード違い**: すべての暗号化ファイルが CRC エラーになった場合は「パスワード違い」と判断して入力し直してもらう

データそのものが失われている場合 (リカバリレコードなどの冗長データが無い状態での欠損) は、どのアーカイバでも元に戻せません。その場合は「救えるものをすべて救う」が上限です。

### テスト結果 (`tests\`)

`tests\make-samples.ps1` でわざと壊したアーカイブを作り (RAR のサンプルは WinRAR がある場合のみ)、`tests\run-extract.ps1` で確認しています。

| アーカイブ | 結果 |
|---|---|
| RAR5 (フォルダ 1 つ / ばらばら / パスワード + ファイル名暗号化 / 4 分割) | 成功。ばらばらのものはアーカイブ名のフォルダを作成、分割はどのパートからでも 1 回だけ解凍 |
| tar.gz | 成功 (中の tar まで続けて解凍) |
| Shift_JIS 名の ZIP、UTF-8 名でフラグなしの ZIP | 成功 (文字コードを自動判定) |
| 目次を壊した ZIP | 成功 (6/6 ファイル、元データと SHA-256 一致) |
| 末尾 25% が欠けた ZIP | 3/4 ファイルを復旧 (残り 1 つはデータが途中で無い) |
| 先頭に 70 KB のゴミが付いた ZIP | 成功 |
| データを 2 バイト壊した ZIP / RAR | 壊れた 1 ファイル以外はすべて成功し、壊れたファイル名を報告 |
| `../../`、`CON`、`a:b?c`、大文字小文字違いを含む ZIP | すべて解凍先の中に安全な名前で作成 |

## GUI の使い方

- **解凍**: アーカイブをダブルクリック (関連付けが必要)、右クリック →「VeriArc で解凍」、またはウィンドウにドロップして「ここに解凍」「解凍先を指定...」
- **中身の確認**: ウィンドウにドロップ、または右クリック →「VeriArc で開く」。フォルダをダブルクリックで移動、ファイルをダブルクリックで一時フォルダに取り出して開く、エクスプローラーへドラッグで取り出し
- **テスト**: ファイルを書き込まずに全ファイルを展開して CRC を確認
- **修復**: 壊れた ZIP の構造を作り直したコピーを保存
- **圧縮**: ファイル・フォルダを右クリック →「VeriArc で圧縮」でワンクリック圧縮 (形式は設定で選択)。形式・パスワードを指定するときはウィンドウにドロップするか「圧縮...」

![圧縮](docs/compress.png)

![圧縮の設定](docs/settings-compress.png)

### 右クリックメニューと関連付け

設定 →「エクスプローラー連携」でオンにします。

![エクスプローラー連携](docs/settings-explorer.png)

- **VeriArc で解凍** (アーカイブを右クリック): ここに解凍 (フォルダは自動判定) / アーカイブ名のフォルダに解凍 / ここに解凍 (フォルダを作らない) / 解凍先を指定... / テスト / VeriArc で開く
- **VeriArc で圧縮 (ZIP)** (ファイル・フォルダを右クリック): **選ぶだけですぐに圧縮**します (サブメニューなし・ダイアログなし)。
  形式とレベルは VeriArc の「設定 → 圧縮」で選び、メニューの表示 (例: 「VeriArc で圧縮 (7z)」) も自動で変わります。
  複数選択すると 1 つのアーカイブにまとめます。パスワードや形式をその都度指定したいときは、VeriArc を開いて「圧縮...」を使います
- 複数のアーカイブを選んで解凍すると、1 つのウィンドウで順番に処理します (分割アーカイブの 2 つ目以降が一緒に選ばれていても 1 回だけ解凍)
- Windows 11 では「その他のオプションを確認」(Shift + 右クリック) の中に表示されます
- **関連付け**: 拡張子を選んで保存するだけで、VeriArc がダブルクリックで開くアプリになります (確認ダイアログあり)。
  WinRAR や Windows 標準の ZIP 機能などが既定になっている種類も、1 つずつ Windows の設定で選び直す必要はありません。
  - 仕組み: Windows 10/11 は「既定のアプリ」の選択を改ざん防止のハッシュ付きで記録しており (`UserChoice` / `UserChoiceLatest`)、
    アプリがその記録を書くことはできません。VeriArc は、利用者の確認を得たうえで他のアプリを指している記録を取り除き、
    VeriArc の登録 (`HKCU\Software\Classes\.zip` など) が使われるようにします。実際にどのアプリで開くかは Windows の API (`AssocQueryString`) で確認して表示します
  - Windows に保護されていて切り替えられない種類があった場合は、Windows の「既定のアプリ」画面へ案内します
- exe を移動したら設定画面で登録し直してください。コマンドラインからも登録・解除できます:
  `VeriArc.exe --register-menu` / `--unregister-menu` / `--register-assoc` / `--unregister-assoc`

設定は `%APPDATA%\VeriArc\settings.json` に保存されます。

## コマンドライン版の使い方

```
varc x 写真.rar                       # アーカイブと同じ場所にスマート解凍
varc x 写真.rar -o D:\out --mode folder   # D:\out\写真\ に解凍 (smart / here / folder)
varc x 壊れた.zip --keep-broken        # 修復できなかったファイルも取り出せた部分を残す
varc t 写真.7z -p パスワード            # テスト
varc l 写真.zip                         # 一覧
varc a 写真.7z D:\Photos -mx 9 -p pw    # 圧縮 (作成後に自動で検証)
varc repair 壊れた.zip -o 修復済み.zip  # ZIP の構造を作り直す
varc formats                            # 対応形式の一覧
```

## ビルド

```
# 単体で動く版 (ランタイム同梱)
dotnet publish src\Gui -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -p:DebugType=none -o dist
dotnet publish src\Cli -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -p:DebugType=none -o dist
# 軽量版 (.NET 10 デスクトップランタイムが必要)
dotnet publish src\Gui -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -p:DebugType=none -o dist\small
dotnet publish src\Cli -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -p:DebugType=none -o dist\small
```

| フォルダ | 内容 |
|---|---|
| `src\Core\SevenZip` | 7z.dll の COM インターフェース (開く・一覧・展開・圧縮、分割ファイルの連結) |
| `src\Core\Extraction` | 解凍の本体 (スマート解凍、一時フォルダでの展開と検証、修復の流れ)、テスト |
| `src\Core\Repair` | ZIP の構造の解析・文字コード判定・再構築、予備エンジン (SharpCompress) |
| `src\Core\Compression` | 圧縮と作成後の検証 |
| `src\Gui` | WPF の GUI (Windows 11 の Fluent テーマ、ライト/ダーク自動切替)、エクスプローラー連携 |
| `src\Cli` | コマンドライン版 |
| `tests` | テスト用アーカイブの作成 (WinRAR の Rar.exe を使用) と一括解凍 |
| `tools\IconGen` | アイコンの生成 (アプリ用・ファイル用) |

## 使用しているライブラリ

- **7-Zip** (7z.dll 26.06) — Copyright (C) Igor Pavlov。GNU LGPL + unRAR ライセンスの制限 (RAR の解凍コードを RAR 圧縮ソフトの作成に使ってはならない)。NuGet パッケージ 7z.Libs から取得
- **SharpCompress** — MIT ライセンス

## 未対応 / 今後

- Windows 11 の新しい右クリックメニュー (「その他のオプションを確認」を開かずに出る方) への表示 (IExplorerCommand + 署名付きパッケージが必要)
- RAR のリカバリレコードを使った修復 (現在は予備エンジンでの再試行と部分保存のみ)
- 分割アーカイブの作成、圧縮時のリカバリ情報 (PAR2 など) の付加
- tar.gz / tar.xz の作成 (現在は ZIP / 7z / tar)

## ライセンス

VeriArc のソースコードは [MIT ライセンス](LICENSE) です。
同梱している 7-Zip (GNU LGPL + unRAR ライセンスの制限)・SharpCompress (MIT) などについては [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md) を参照してください。
