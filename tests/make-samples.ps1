# テスト用のアーカイブを作る (WinRAR の Rar.exe、Windows 標準の tar.exe、.NET Framework の ZipFile を使用)
param([Parameter(Mandatory)][string]$Work)
$ErrorActionPreference = "Stop"
Add-Type -AssemblyName System.IO.Compression, System.IO.Compression.FileSystem
$rar = "C:\Program Files\WinRAR\Rar.exe"

Remove-Item -Recurse -Force $Work -ErrorAction SilentlyContinue
$src = New-Item -ItemType Directory -Force "$Work\src"
$out = New-Item -ItemType Directory -Force "$Work\archives"

# --- 元データ: フォルダ 1 つ (写真集) と、ばらばらのファイル
$album = New-Item -ItemType Directory -Force "$src\写真集 2026"
New-Item -ItemType Directory -Force "$album\サブフォルダ" | Out-Null
$rnd = New-Object System.Random 42
foreach ($i in 1..5) {
    $b = New-Object byte[] (200000 + $i * 1000); $rnd.NextBytes($b)
    [IO.File]::WriteAllBytes("$album\画像_$i.bin", $b)
}
[IO.File]::WriteAllText("$album\サブフォルダ\メモ.txt", ("日本語のテキスト。" * 2000), [Text.Encoding]::UTF8)
$loose = New-Item -ItemType Directory -Force "$src\loose"
foreach ($n in "報告書.txt", "data.csv", "readme.md") {
    [IO.File]::WriteAllText("$loose\$n", ("内容 $n " * 5000), [Text.Encoding]::UTF8)
}

Push-Location $src
try {
    # RAR5: フォルダ 1 つ / ばらばらのファイル / パスワード (ファイル名も暗号化) / 分割 / RAR4
    # (RAR の作成には WinRAR が必要。無ければ RAR のサンプルは作らない)
    if (Test-Path $rar) {
        & $rar a -r -ma5 -idq "$out\folder.rar" "写真集 2026" | Out-Null
        Push-Location $loose; & $rar a -ma5 -idq "$out\loose.rar" * | Out-Null; Pop-Location
        & $rar a -r -ma5 -hp"himitsu" -idq "$out\encrypted.rar" "写真集 2026" | Out-Null
        & $rar a -r -ma5 -m0 -v300k -idq "$out\multi.rar" "写真集 2026" | Out-Null
        & $rar a -r -ma4 -idq "$out\old.rar" "写真集 2026" | Out-Null
    }
    else { Write-Warning "WinRAR (Rar.exe) が見つからないため、RAR のサンプルは作りません。" }

    # tar.gz (Windows の bsdtar)
    tar -czf "$out\backup.tar.gz" "写真集 2026"

    # ZIP: Shift_JIS 名 (古い Windows の zip と同じ)
    [IO.Compression.ZipFile]::CreateFromDirectory($loose.FullName, "$out\sjis.zip", "Optimal", $false, [Text.Encoding]::GetEncoding(932))
    # ZIP: UTF-8 名だが UTF-8 フラグなし (Mac や一部ツールが作る)
    [IO.Compression.ZipFile]::CreateFromDirectory($album.FullName, "$out\utf8noflag.zip", "Optimal", $true, [Text.Encoding]::UTF8)
    $bytes = [IO.File]::ReadAllBytes("$out\utf8noflag.zip")
    for ($i = 0; $i -lt $bytes.Length - 8; $i++) {
        if ($bytes[$i] -eq 0x50 -and $bytes[$i+1] -eq 0x4b) {
            if ($bytes[$i+2] -eq 3 -and $bytes[$i+3] -eq 4) { $bytes[$i+7] = $bytes[$i+7] -band 0xF7 }      # local: flags at +6
            elseif ($bytes[$i+2] -eq 1 -and $bytes[$i+3] -eq 2) { $bytes[$i+9] = $bytes[$i+9] -band 0xF7 }  # central: flags at +8
        }
    }
    [IO.File]::WriteAllBytes("$out\utf8noflag.zip", $bytes)
    # ZIP: 危険な名前 (..\ で外へ出る、Windows で使えない文字、大文字小文字違い)
    $z = [IO.Compression.ZipFile]::Open("$out\evil.zip", "Create")
    foreach ($n in "../../escape.txt", "a:b?c.txt", "CON.txt", "Dup.txt", "dup.txt", "trailing. ", "dir/ok.txt") {
        $e = $z.CreateEntry($n); $w = New-Object IO.StreamWriter($e.Open()); $w.Write("x $n"); $w.Dispose()
    }
    $z.Dispose()
    # __MACOSX 付き
    $z = [IO.Compression.ZipFile]::Open("$out\mac.zip", "Create")
    foreach ($n in "Photos/a.txt", "Photos/b.txt", "__MACOSX/Photos/._a.txt", "Photos/.DS_Store") {
        $e = $z.CreateEntry($n); $w = New-Object IO.StreamWriter($e.Open()); $w.Write("x $n"); $w.Dispose()
    }
    $z.Dispose()
    # 1 ファイルだけの ZIP
    [IO.Compression.ZipFile]::CreateFromDirectory("$album\サブフォルダ", "$out\single.zip", "Optimal", $false, [Text.Encoding]::UTF8)

    # --- 壊れたアーカイブ
    $good = [IO.File]::ReadAllBytes("$out\utf8noflag.zip")
    # (a) 末尾 (目次) が切れている: ダウンロード途中
    [IO.File]::WriteAllBytes("$out\broken-truncated.zip", $good[0..([int]($good.Length * 0.75))])
    # (b) 目次だけ壊れている
    $b = $good.Clone(); for ($i = $b.Length - 60; $i -lt $b.Length; $i++) { $b[$i] = 0xAA }
    [IO.File]::WriteAllBytes("$out\broken-eocd.zip", $b)
    # (c) 1 ファイルのデータが壊れている
    $b = $good.Clone(); $b[5000] = $b[5000] -bxor 0xFF; $b[5001] = $b[5001] -bxor 0xFF
    [IO.File]::WriteAllBytes("$out\broken-data.zip", $b)
    # (d) RAR のデータが壊れている
    if (Test-Path "$out\folder.rar") {
        $r = [IO.File]::ReadAllBytes("$out\folder.rar"); $r[30000] = $r[30000] -bxor 0xFF
        [IO.File]::WriteAllBytes("$out\broken.rar", $r)
    }
    # (e) 先頭にゴミが付いた ZIP (誤った結合・自己解凍風)
    $junk = New-Object byte[] 70000; $rnd.NextBytes($junk)
    [IO.File]::WriteAllBytes("$out\prefixed.zip", $junk + [IO.File]::ReadAllBytes("$out\sjis.zip"))
}
finally { Pop-Location }
Get-ChildItem $out | Select-Object Name, Length | Format-Table -AutoSize
