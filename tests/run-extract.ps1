# make-samples.ps1 で作ったアーカイブを varc で解凍し、結果と出来たファイルを表示する
param([Parameter(Mandatory)][string]$Work, [string]$Varc = "$PSScriptRoot\..\src\Cli\bin\Debug\net10.0-windows\varc.exe", [string[]]$Only)
$ErrorActionPreference = "Continue"
[Console]::OutputEncoding = [Text.Encoding]::UTF8
$arcs = Get-ChildItem "$Work\archives" -File | Where-Object { $_.Name -notmatch '\.part[2-9]\.rar$' }
if ($Only) { $arcs = $arcs | Where-Object { $Only -contains $_.Name } }
foreach ($a in $arcs) {
    $dest = "$Work\out\$($a.BaseName)"
    Remove-Item -Recurse -Force $dest -ErrorAction SilentlyContinue
    New-Item -ItemType Directory -Force $dest | Out-Null
    $extra = @()
    if ($a.Name -like "encrypted*") { $extra = @("-p", "himitsu") }
    Write-Host "===== $($a.Name)" -ForegroundColor Cyan
    & $Varc x $a.FullName -o $dest @extra
    Write-Host "  (exit $LASTEXITCODE)"
    Get-ChildItem $dest -Recurse -Force | ForEach-Object { "    " + $_.FullName.Substring($dest.Length + 1) + $(if ($_.PSIsContainer) { "\" } else { "  [$($_.Length)]" }) } | Select-Object -First 15
}
