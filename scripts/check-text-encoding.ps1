<#
.SYNOPSIS
  检查文本文件的 UTF-8 BOM 与行尾一致性（只读；-Fix 仅剥离 BOM，不改换行）。

.DESCRIPTION
  - BOM（EF BB BF）= 硬错误：所有文本文件要求 UTF-8 without BOM。
  - 同一文件内 CRLF 与 LF 混用：历史既有记在 baseline 的 [MIXED_EOL] 段（提示不失败）；
    新引入或扩大的混用 = 硬错误；-Strict 连历史混用也判失败。
  - baseline 默认按「目标仓根/scripts/check-text-encoding.baseline.txt」定位，脚本可全局共用。
  - 默认扫描 git tracked 文件；非 git 目录回退为递归枚举；_Archive/ 默认排除（-IncludeArchive 纳入）。
  - -Fix 只按字节删除文件头 BOM，严格保留原换行与其余字节。
  - -WriteBaseline 在目标仓 scripts/ 下生成/刷新基线（新仓接入用）。

.EXAMPLE
  pwsh C:/Users/coffe/.config/opencode/scripts/check-text-encoding.ps1
  pwsh C:/Users/coffe/.config/opencode/scripts/check-text-encoding.ps1 -Strict -NoBaseline
  pwsh C:/Users/coffe/.config/opencode/scripts/check-text-encoding.ps1 -WriteBaseline
#>
param(
  [string]$Path = (Get-Location).Path,
  [switch]$Fix,
  [switch]$Strict,
  [switch]$IncludeArchive,
  [switch]$NoBaseline,
  [switch]$WriteBaseline,
  [string]$BaselineFile = ''
)

$ErrorActionPreference = 'Stop'
$OutputEncoding = [Console]::OutputEncoding = [Console]::InputEncoding = [Text.Encoding]::UTF8

$textExt = @(
  '.md', '.ps1', '.psm1', '.psd1', '.cs', '.csproj', '.props', '.targets',
  '.slnx', '.sln', '.json', '.jsonc', '.yaml', '.yml', '.js', '.ts', '.tsx',
  '.css', '.scss', '.xml', '.cshtml', '.razor', '.template', '.txt'
)

$root = (Resolve-Path -LiteralPath $Path).Path
# baseline 按「目标仓」定位，脚本可全局共用（全局副本不绑定某一仓的基线）
if ([string]::IsNullOrEmpty($BaselineFile)) { $BaselineFile = Join-Path $root 'scripts\check-text-encoding.baseline.txt' }
$repo = $null
try { $repo = (& git -C $root rev-parse --show-toplevel 2>$null).Trim() } catch { }

if ($repo) {
  $rel = & git -c core.quotepath=false -C $repo ls-files
  $files = @()
  foreach ($r in $rel) {
    if ($textExt -notcontains [IO.Path]::GetExtension($r)) { continue }
    if (-not $IncludeArchive -and $r -match '(^|/)_Archive/') { continue }
    $full = Join-Path $repo $r
    if (Test-Path -LiteralPath $full -PathType Leaf) { $files += $full }
  }
} else {
  $files = @(Get-ChildItem -LiteralPath $root -Recurse -File |
    Where-Object { $textExt -contains $_.Extension -and $_.FullName -notmatch '\\(bin|obj|publish|\.git)\\' -and ($IncludeArchive -or $_.FullName -notmatch '\\_Archive\\') } |
    ForEach-Object { $_.FullName })
}

$baselineBom = [Collections.Generic.HashSet[string]]::new()
$baselineEol = [Collections.Generic.HashSet[string]]::new()
if (-not $NoBaseline -and (Test-Path -LiteralPath $BaselineFile)) {
  $section = ''
  foreach ($line in [IO.File]::ReadAllLines($BaselineFile)) {
    $t = $line.Trim()
    if ($t -match '^\[(.+)\]$') { $section = $Matches[1]; continue }
    if (-not $t -or $t.StartsWith('#')) { continue }
    $key = $t.Replace('\', '/')
    if ($section -eq 'MIXED_EOL') { [void]$baselineEol.Add($key) } else { [void]$baselineBom.Add($key) }
  }
}

$bomErrors = 0
$baselineBoms = 0
$eolErrors = 0
$baselineEols = 0
$fixed = 0
$foundBom = @()
$foundEol = @()

foreach ($full in $files) {
  $bytes = [IO.File]::ReadAllBytes($full)
  $hasBom = ($bytes.Length -ge 3 -and $bytes[0] -eq 239 -and $bytes[1] -eq 187 -and $bytes[2] -eq 191)
  $crlf = 0; $lf = 0
  for ($i = 0; $i -lt $bytes.Length; $i++) {
    if ($bytes[$i] -eq 10) {
      if ($i -gt 0 -and $bytes[$i - 1] -eq 13) { $crlf++ } else { $lf++ }
    }
  }
  $relPath = if ($repo) { $full.Substring($repo.Length + 1) } else { $full.Substring($root.Length + 1) }

  if ($hasBom) {
    $foundBom += $relPath.Replace('\', '/')
    $isBaseline = $baselineBom.Contains($relPath.Replace('\', '/'))
    if ($isBaseline) { $baselineBoms++ }
    if ($Fix) {
      [IO.File]::WriteAllBytes($full, $bytes[3..($bytes.Length - 1)])
      $fixed++
      Write-Output "FIXED BOM : $relPath"
    } elseif ($isBaseline) {
      Write-Output "BASELINE BOM : $relPath (pre-existing; -NoBaseline 全查)"
    } else {
      $bomErrors++
      Write-Output "BOM ERROR : $relPath (EF BB BF)"
    }
  }
  if ($crlf -gt 0 -and $lf -gt 0) {
    $foundEol += $relPath.Replace('\', '/')
    $key = $relPath.Replace('\', '/')
    if ($baselineEol.Contains($key) -and -not $NoBaseline -and -not $Strict) {
      $baselineEols++
      Write-Output "BASELINE MIXED EOL : $relPath (CRLF=$crlf LF=$lf)"
    } else {
      $eolErrors++
      $label = if ($Strict -and $baselineEol.Contains($key)) { 'MIXED EOL (strict)' } else { 'NEW MIXED EOL ERROR' }
      Write-Output "$label : $relPath (CRLF=$crlf LF=$lf)"
    }
  }
}

if ($WriteBaseline) {
  $dir = [IO.Path]::GetDirectoryName($BaselineFile)
  if ($dir -and -not (Test-Path -LiteralPath $dir)) { New-Item -ItemType Directory -Path $dir -Force | Out-Null }
  $bl = @(
    '# 历史既有编码基线（由 check-text-encoding.ps1 -WriteBaseline 生成）',
    '# 修复某个文件后，请从对应小节删除该行；-NoBaseline 可无视本清单全量检查。',
    '', '[BOM]'
  ) + @($foundBom | Sort-Object -Unique) + @('', '[MIXED_EOL]') + @($foundEol | Sort-Object -Unique) + @('')
  [IO.File]::WriteAllText($BaselineFile, ($bl -join "`n"), [Text.UTF8Encoding]::new($false))
  Write-Output "Baseline written: $BaselineFile (BOM=$($foundBom.Count) MIXED_EOL=$($foundEol.Count))"
}

Write-Output ("Checked {0} files; BOM errors={1}; baseline BOM={2}; new mixed-EOL errors={3}; baseline mixed EOL={4}{5}" -f `
  $files.Count, $bomErrors, $baselineBoms, $eolErrors, $baselineEols, $(if ($Fix) { "; fixed=$fixed" } else { '' }))

if ($WriteBaseline) { exit 0 }
if ($bomErrors -gt 0 -or $eolErrors -gt 0) { exit 1 }
exit 0
