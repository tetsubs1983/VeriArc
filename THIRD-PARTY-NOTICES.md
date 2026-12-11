# 第三者のソフトウェア / Third-party notices

VeriArc は次のソフトウェアを使用しています。VeriArc 自体のソースコードは MIT ライセンス (`LICENSE`) ですが、
以下のコンポーネントはそれぞれのライセンスに従います。

## 7-Zip (7z.dll)

- 版: 26.06 (NuGet パッケージ [7z.Libs](https://www.nuget.org/packages/7z.Libs) から取得。改変なし)
- Copyright (C) 1999-2026 Igor Pavlov
- ライセンス: **GNU LGPL** (大部分) + **BSD 3-clause / 2-clause** (一部) + **unRAR ライセンスの制限**
- 公式サイト・ソースコード: <https://www.7-zip.org/>
- ライセンス全文: ビルド時に `src\Core` へ埋め込まれ、インストール先に `License-7-Zip.txt` として保存されます。
  元のファイルは 7z.Libs パッケージの `bin\License.txt` です。

7z.dll は VeriArc.exe に埋め込まれており、実行時に `%LOCALAPPDATA%\VeriArc\bin\` へ展開して読み込みます
(実行ファイルと同じフォルダに `7z.dll` を置くと、そちらを優先して使います。LGPL に基づき、利用者が 7z.dll を差し替えられます)。

**unRAR ライセンスの制限**: RAR の解凍コードは、RAR 圧縮アルゴリズムを再現するために使ってはなりません。
VeriArc は RAR の解凍のみを行い、RAR 形式の作成機能は持ちません。

## SharpCompress

- <https://github.com/adamhathcock/sharpcompress>
- Copyright (c) 2014 Adam Hathcock
- ライセンス: MIT

## System.IO.Hashing / .NET

- <https://github.com/dotnet/runtime>
- Copyright (c) .NET Foundation and Contributors
- ライセンス: MIT

配布ファイル (`VeriArc.exe` など、ランタイム同梱版) には .NET ランタイムが含まれます (MIT ライセンス)。
