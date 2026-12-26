#Requires -Version 7.0
<#
.SYNOPSIS
    扩展模块仓周期复核只读巡检：核对 docs/技术债与边界台账.md 的机械可判定偏差，不修改仓库内任何文件。
.DESCRIPTION
    本仓（公开 _TKWF.Extensions）台账结构与主框架私有台账不同，判据按本仓
    docs/技术债与边界台账.md 实读适配（§二总览 / §三开放技术债 / §四显式边界 /
    §五迭代登记流水 / §六已闭环归档索引），不复制主框架判据表、不写死主框架路径。
    只读解析：
      C1 §二 声明（开放技术债 / 显式边界 / 已闭环债）vs 实读守恒（§三 D 行、§四 B 行、
         §六「本台账已闭环债」条目数求和；§三/§四 ID 唯一）
      C2 摘要自洽（§三「当前开放债 N 项」、§六「当前已闭环 N 项（D-a~D-b）」、
         §二 显式边界行「B-001~B-0NN」与实读一致）
      C3 §六 闭环索引编号集覆盖与计数（解析「D-001 / D-002」与「D-004~D-007」范围，
         每行条目数 = 编号集解析数、无重复、无遗漏、总数 = §二声明）
      C4 §五 append-only 流水结构（表头「| 日期 | 迭代 / 版本 |」唯一、含「存量变更」列、
         分隔行、日期列 yyyy-MM-dd 合法、至少 1 行、无无法解析的表行）
      C5 §六 归档索引路径与裸归档文件名可解析（防死链；模板 {年份} 跳过；候选过少 fail-loud）
      C6 外部只读门禁（scripts/check-text-encoding.ps1 -Path / build/gen-catalog.ps1 -Check -RepoRoot，
         显式传目标路径，避免 cwd 错仓）
      C7 瘦身阈值预警（WARN：§五流水 >40 行或跨年）
      C8 工作区脏态提示（INFO，git --no-optional-locks，绝不写 .git/index）
    退出码：0 = 无 FAIL；1 = 存在 FAIL 或解析失败（fail-loud）。绝不修改仓库内任何文件；
    C6 子门禁 gen-catalog -Check 会在系统临时目录生成后清理，不触仓库与 .git/index。
    已知边界：C4 单快照仅校验 §五 结构，历史行被删改需结合 git 历史另核。
.EXAMPLE
    pwsh -NoProfile -File scripts/weekly-ledger-audit.ps1
    pwsh -NoProfile -File scripts/weekly-ledger-audit.ps1 -Json
    pwsh -NoProfile -File scripts/weekly-ledger-audit.ps1 -SkipExternalChecks   # 仅用于变异实弹/独立单测
#>
[CmdletBinding()]
param(
    [string]$RepoRoot = (Split-Path -Parent $PSScriptRoot),
    [datetime]$Today = (Get-Date).Date,
    [switch]$SkipExternalChecks,
    [switch]$Json
)

$ErrorActionPreference = 'Stop'
try { $OutputEncoding = [Console]::OutputEncoding = [Text.Encoding]::UTF8 } catch { }

$ledgerPath = $null

function Read-Utf8Lines([string]$Path) {
    try {
        return [IO.File]::ReadAllLines($Path, [Text.UTF8Encoding]::new($false, $true))
    } catch [Text.DecoderFallbackException] {
        throw "解析失败：$Path 非合法 UTF-8（$($_.Exception.Message)）"
    }
}

function Get-Section {
    param([string[]]$Lines, [string]$StartPattern, [string]$EndPattern, [string]$Label)
    $start = -1
    for ($i = 0; $i -lt $Lines.Count; $i++) {
        if ($Lines[$i] -match $StartPattern) { $start = $i; break }
    }
    if ($start -lt 0) { throw "解析失败：未找到章节 $Label（$StartPattern）" }
    $end = $Lines.Count
    for ($i = $start + 1; $i -lt $Lines.Count; $i++) {
        if ($Lines[$i] -match $EndPattern) { $end = $i; break }
    }
    if ($end -le ($start + 1)) { throw "解析失败：章节 $Label 内容为空（$($end - $start - 1) 行）" }
    return [pscustomobject]@{ Start = $start; End = $end; Lines = $Lines[$start..($end - 1)]; Label = $Label }
}

function Split-Cells([string]$Row) {
    $t = $Row.Trim()
    if ($t.StartsWith('|')) { $t = $t.Substring(1) }
    if ($t.EndsWith('|')) { $t = $t.Substring(0, $t.Length - 1) }
    return @([regex]::Split($t, '(?<!\\)\|') | ForEach-Object { $_.Trim().Replace('\|', '|') })
}

function Get-DeclaredCount([string]$Text, [string]$Label) {
    $m = [regex]::Match($Text, '^\*{0,2}(\d+)\s*项')
    if (-not $m.Success) { throw "解析失败：$Label 缺少单元格开头的「N 项」计数声明（$Text）" }
    return [int]$m.Groups[1].Value
}

$results = [System.Collections.Generic.List[object]]::new()
function Add-Check([string]$Id, [string]$Level, [Nullable[bool]]$Ok, [string]$Detail, [bool]$Skipped = $false) {
    $results.Add([pscustomobject]@{ Id = $Id; Level = $Level; Ok = $Ok; Skipped = $Skipped; Detail = $Detail })
}

try {
    $Today = $Today.Date
    $RepoRoot = [IO.Path]::GetFullPath($RepoRoot)
    $ledgerPath = Join-Path $RepoRoot 'docs/技术债与边界台账.md'
    if (-not (Test-Path -LiteralPath $ledgerPath -PathType Leaf)) { throw "缺少巡检输入文件：$ledgerPath" }
    $ledger = Read-Utf8Lines $ledgerPath

    # ── 章节定位（结构前置：章节缺失一律 fail-loud） ──
    $null = Get-Section -Lines $ledger -StartPattern '^## 一、' -EndPattern '^## 二、' -Label '台账 §一 纪律与判据'
    $sec2 = Get-Section -Lines $ledger -StartPattern '^## 二、' -EndPattern '^## 三、' -Label '台账 §二 总览与权威关系'
    $sec3 = Get-Section -Lines $ledger -StartPattern '^## 三、' -EndPattern '^## 四、' -Label '台账 §三 开放技术债'
    $sec4 = Get-Section -Lines $ledger -StartPattern '^## 四、' -EndPattern '^## 五、' -Label '台账 §四 显式边界'
    $sec5 = Get-Section -Lines $ledger -StartPattern '^## 五、' -EndPattern '^## 六、' -Label '台账 §五 迭代登记流水'
    $sec6 = Get-Section -Lines $ledger -StartPattern '^## 六、' -EndPattern '^## 七、' -Label '台账 §六 已闭环归档索引'

    # ── §二 总览维度行（开放技术债 / 显式边界 / 已闭环债） ──
    $sec2Rows = @{}
    foreach ($line in $sec2.Lines) {
        if ($line -notmatch '^\|') { continue }
        $cells = Split-Cells $line
        if ($cells.Count -lt 2) { continue }
        $key = $cells[0]
        if ($key -in @('开放技术债', '显式边界', '已闭环债')) {
            if ($sec2Rows.ContainsKey($key)) { throw "解析失败：§二 维度行「$key」重复" }
            $sec2Rows[$key] = $cells[1]
        }
    }
    foreach ($k in @('开放技术债', '显式边界', '已闭环债')) {
        if (-not $sec2Rows.ContainsKey($k)) { throw "解析失败：§二 缺少维度行「$k」" }
    }
    $declOpen = Get-DeclaredCount $sec2Rows['开放技术债'] '§二 开放技术债'
    $declBoundary = Get-DeclaredCount $sec2Rows['显式边界'] '§二 显式边界'
    $declClosed = Get-DeclaredCount $sec2Rows['已闭环债'] '§二 已闭环债'

    # ── §三 开放技术债：当前允许无表（0 项）；一旦出现表行必须有「| 编号 |」表头，且表体行必须可解析 ──
    $sec3TableLines = @($sec3.Lines | Where-Object { $_ -match '^\|\s*' })
    if ($sec3TableLines.Count -gt 0 -and @($sec3TableLines | Where-Object { $_ -match '^\|\s*编号\s*\|' }).Count -ne 1) {
        throw '解析失败：§三 出现表格行但「| 编号 |」表头缺失或不唯一'
    }
    $openRows = @()
    foreach ($line in $sec3TableLines) {
        if ($line -match '^\|\s*编号\s*\|' -or $line -match '^\|\s*[-:]+\s*\|' -or $line -match '^\|\s*—\s*\|') { continue }
        $m = [regex]::Match($line, '^\|\s*\*{0,2}(D-\d{3})\*{0,2}\s*\|')
        if (-not $m.Success) { throw "解析失败：§三 存在无法解析的表格行（首格应为 D-NNN）：$line" }
        $openRows += [pscustomobject]@{ Id = $m.Groups[1].Value; Line = $line }
    }
    $openIds = @($openRows | ForEach-Object { $_.Id })

    # ── §四 显式边界表（表头必填且唯一；表体行必须可解析） ──
    $hdr4 = @($sec4.Lines | Where-Object { $_ -match '^\|\s*ID\s*\|' })
    if ($hdr4.Count -ne 1) { throw "解析失败：§四 表头「| ID |」应恰 1 条，实读 $($hdr4.Count) 条" }
    $bRows = @()
    foreach ($line in ($sec4.Lines | Where-Object { $_ -match '^\|\s*' })) {
        if ($line -match '^\|\s*ID\s*\|' -or $line -match '^\|\s*[-:]+\s*\|' -or $line -match '^\|\s*—\s*\|') { continue }
        $m = [regex]::Match($line, '^\|\s*\*{0,2}(B-\d{3})\*{0,2}\s*\|')
        if (-not $m.Success) { throw "解析失败：§四 存在无法解析的表格行（首格应为 B-NNN）：$line" }
        $bRows += [pscustomobject]@{ Id = $m.Groups[1].Value; Line = $line }
    }
    $bIds = @($bRows | ForEach-Object { $_.Id })

    # ── §六 已闭环归档索引表（表头必填且唯一） ──
    $hdr6 = @($sec6.Lines | Where-Object { $_ -match '^\|\s*编号集\s*\|' })
    if ($hdr6.Count -ne 1) { throw "解析失败：§六 表头「| 编号集 |」应恰 1 条，实读 $($hdr6.Count) 条" }
    $closedRows = @()
    foreach ($line in $sec6.Lines) {
        if ($line -notmatch '^\|') { continue }
        $cells = Split-Cells $line
        if ($cells.Count -lt 4) { continue }
        if ($cells[0] -match '^本台账已闭环债') {
            $cm = [regex]::Match($cells[2], '^(\d+)$')
            if (-not $cm.Success) { throw "解析失败：§六「$($cells[0])」条目数非整数：$($cells[2])" }
            $closedRows += [pscustomobject]@{ SetText = $cells[0]; Count = [int]$cm.Groups[1].Value; PathText = $cells[3] }
        }
    }
    if ($closedRows.Count -eq 0 -and $declClosed -gt 0) {
        throw "解析失败：§二 声明已闭环 $declClosed 项，但 §六 未见「本台账已闭环债」索引行（索引格式变化）"
    }

    # ── §六 编号集解析（「D-001 / D-002 / D-004~D-007」与「D-008」范围写法） ──
    $closedIds = @()
    $closedRowInfo = @()
    foreach ($r in $closedRows) {
        $sm = [regex]::Match($r.SetText, '^本台账已闭环债（(.+)）$')
        if (-not $sm.Success) { throw "解析失败：§六 编号集格式不可解析：$($r.SetText)" }
        $ids = @()
        foreach ($mm in [regex]::Matches($sm.Groups[1].Value, 'D-(\d{3})(?:\s*~\s*D-(\d{3}))?')) {
            $a = [int]$mm.Groups[1].Value
            $b = if ($mm.Groups[2].Success) { [int]$mm.Groups[2].Value } else { $a }
            if ($b -lt $a) { throw "解析失败：§六 编号区间倒置：$($mm.Value)" }
            foreach ($k in $a..$b) { $ids += ('D-{0:D3}' -f $k) }
        }
        if ($ids.Count -eq 0) { throw "解析失败：§六 编号集未解析出 D-ID：$($r.SetText)" }
        $closedRowInfo += [pscustomobject]@{ SetText = $r.SetText; Declared = $r.Count; Parsed = $ids }
        $closedIds += $ids
    }
    $closedSum = 0
    foreach ($r in $closedRows) { $closedSum += $r.Count }

    # ── C1：§二 声明 vs 实读守恒（§三 D 行 / §四 B 行 / §六 本台账已闭环债条目数求和） ──
    $c1 = [System.Collections.Generic.List[string]]::new()
    if ($openRows.Count -ne $declOpen) { $c1.Add("§三 开放 D 行 $($openRows.Count) ≠ §二 声明 开放技术债 $declOpen") }
    if ($bRows.Count -ne $declBoundary) { $c1.Add("§四 B 行 $($bRows.Count) ≠ §二 声明 显式边界 $declBoundary") }
    if ($closedSum -ne $declClosed) { $c1.Add("§六「本台账已闭环债」条目数求和 $closedSum ≠ §二 声明 已闭环债 $declClosed") }
    $dupOpen = @($openIds | Group-Object | Where-Object { $_.Count -gt 1 } | ForEach-Object { $_.Name })
    if ($dupOpen.Count -gt 0) { $c1.Add("§三 开放 D 重复 ID=[$($dupOpen -join ',')]") }
    $dupB = @($bIds | Group-Object | Where-Object { $_.Count -gt 1 } | ForEach-Object { $_.Name })
    if ($dupB.Count -gt 0) { $c1.Add("§四 B 重复 ID=[$($dupB -join ',')]") }
    Add-Check 'C1' 'FAIL' ($c1.Count -eq 0) $(if ($c1.Count -eq 0) {
        "§二 声明（开放 $declOpen / 边界 $declBoundary / 闭环 $declClosed）与实读（§三 D 行 $($openRows.Count) / §四 B 行 $($bRows.Count) / §六 闭环条目求和 $closedSum）守恒，ID 唯一"
    } else { $c1 -join '；' })

    # ── C2：摘要自洽（§三 / §六 / §二 范围声明与实读一致） ──
    $c2 = [System.Collections.Generic.List[string]]::new()
    $st3 = @([regex]::Matches(($sec3.Lines -join "`n"), '当前开放债\s*\*{0,2}(\d+)\s*项\*{0,2}'))
    if ($st3.Count -ne 1) {
        $c2.Add("§三「当前开放债 N 项」摘要声明应恰 1 条，实读 $($st3.Count) 条")
    } elseif ([int]$st3[0].Groups[1].Value -ne $openRows.Count) {
        $c2.Add("§三 声明当前开放债 $($st3[0].Groups[1].Value) 项 ≠ §三 实读开放 D 行 $($openRows.Count) 项")
    }
    $st6 = @([regex]::Matches(($sec6.Lines -join "`n"), '当前已闭环\s*\*{0,2}(\d+)\s*项\*{0,2}（(D-(\d{3}))~(D-(\d{3}))）'))
    if ($st6.Count -ne 1) {
        $c2.Add("§六「当前已闭环 N 项（D-a~D-b）」摘要声明应恰 1 条，实读 $($st6.Count) 条")
    } else {
        $n6 = [int]$st6[0].Groups[1].Value
        $lo6 = [int]$st6[0].Groups[3].Value
        $hi6 = [int]$st6[0].Groups[5].Value
        if ($n6 -ne $closedSum) { $c2.Add("§六 声明当前已闭环 $n6 项 ≠ §六 索引条目求和 $closedSum") }
        if ($closedIds.Count -gt 0) {
            $cNums = @($closedIds | ForEach-Object { [int]($_ -replace '^D-', '') })
            $cMin = [int]($cNums | Measure-Object -Minimum).Minimum
            $cMax = [int]($cNums | Measure-Object -Maximum).Maximum
            if ($lo6 -ne $cMin -or $hi6 -ne $cMax) {
                $c2.Add(("§六 声明闭环范围 D-{0:D3}~D-{1:D3} 与 §六 编号集实读 D-{2:D3}~D-{3:D3} 不一致" -f $lo6, $hi6, $cMin, $cMax))
            }
        }
    }
    $bm = [regex]::Match($sec2Rows['显式边界'], 'B-(\d{3})\s*~\s*B-(\d{3})')
    if (-not $bm.Success) {
        $c2.Add('§二 显式边界行缺少「B-001~B-0NN」范围声明')
    } elseif ($bIds.Count -gt 0) {
        $bmLo = [int]$bm.Groups[1].Value
        $bmHi = [int]$bm.Groups[2].Value
        $bNums = @($bIds | ForEach-Object { [int]($_ -replace '^B-', '') })
        $bMin = [int]($bNums | Measure-Object -Minimum).Minimum
        $bMax = [int]($bNums | Measure-Object -Maximum).Maximum
        if ($bmLo -ne $bMin -or $bmHi -ne $bMax -or ($bmHi - $bmLo + 1) -ne $bRows.Count) {
            $c2.Add(("§二 声明范围 B-{0:D3}~B-{1:D3} 与 §四 实读 B 编号 $($bRows.Count) 行（B-{2:D3}~B-{3:D3}）不一致" -f $bmLo, $bmHi, $bMin, $bMax))
        }
    }
    $rangeText = ''
    if ($closedIds.Count -gt 0) { $rangeText += ("D-001~D-{0:D3}" -f [int](@($closedIds | ForEach-Object { [int]($_ -replace '^D-', '') }) | Measure-Object -Maximum).Maximum) }
    if ($bIds.Count -gt 0) {
        $bn = @($bIds | ForEach-Object { [int]($_ -replace '^B-', '') })
        $rangeText += ("；B-{0:D3}~B-{1:D3}" -f [int]($bn | Measure-Object -Minimum).Minimum, [int]($bn | Measure-Object -Maximum).Maximum)
    }
    Add-Check 'C2' 'FAIL' ($c2.Count -eq 0) $(if ($c2.Count -eq 0) {
        "§三 摘要「当前开放债 $($openRows.Count) 项」、§六 摘要「当前已闭环 $closedSum 项」与 §二 范围声明均与实读一致（实读范围 $rangeText）"
    } else { $c2 -join '；' })

    # ── C3：§六 闭环编号集覆盖与计数 ──
    $c3 = [System.Collections.Generic.List[string]]::new()
    foreach ($ri in $closedRowInfo) {
        if ($ri.Parsed.Count -ne $ri.Declared) { $c3.Add("§六「$($ri.SetText)」条目数栏 $($ri.Declared) ≠ 编号集解析 $($ri.Parsed.Count) 项") }
    }
    $dupClosed = @($closedIds | Group-Object | Where-Object { $_.Count -gt 1 } | ForEach-Object { $_.Name })
    if ($dupClosed.Count -gt 0) { $c3.Add("§六 闭环编号跨行/行内重复=[$($dupClosed -join ',')]") }
    if ($closedRows.Count -gt 0 -and $closedIds.Count -ne $declClosed) { $c3.Add("§六 闭环编号总数 $($closedIds.Count) ≠ §二 声明已闭环 $declClosed 项") }
    $overlap = @($closedIds | Where-Object { $openIds -contains $_ } | Select-Object -Unique)
    if ($overlap.Count -gt 0) { $c3.Add("编号同时存在于 §三 开放与 §六 闭环=[$($overlap -join ',')]") }
    $allIds = @()
    $allIds += $closedIds
    $allIds += $openIds
    if ($allIds.Count -gt 0) {
        $maxN = (@($allIds | ForEach-Object { [int]($_ -replace '^D-', '') }) | Measure-Object -Maximum).Maximum
        $gaps = @()
        for ($k = 1; $k -le $maxN; $k++) {
            $id = 'D-{0:D3}' -f $k
            if (($closedIds -notcontains $id) -and ($openIds -notcontains $id)) { $gaps += $id }
        }
        if ($gaps.Count -gt 0) { $c3.Add("D-ID 编号缺口（既不在 §三 开放也不在 §六 闭环）=[$($gaps -join ',')]") }
    }
    Add-Check 'C3' 'FAIL' ($c3.Count -eq 0) $(if ($c3.Count -eq 0) {
        "§六 闭环索引 $($closedRows.Count) 行 → 解析编号 $($closedIds.Count) 项（$($closedRowInfo | ForEach-Object { $_.SetText + '=' + $_.Parsed.Count } | Join-String -Separator ' ; ')），无重复、无缺口，总数 = §二 声明 $declClosed"
    } else { $c3 -join '；' })

    # ── C4：§五 append-only 流水结构 ──
    $c4 = [System.Collections.Generic.List[string]]::new()
    $flowHeader = @($sec5.Lines | Where-Object { $_ -match '^\|\s*日期\s*\|\s*迭代\s*/\s*版本\s*\|' })
    $flowSep = @($sec5.Lines | Where-Object { $_ -match '^\|\s*:?-{2,}:?\s*\|' -or $_ -match '^\|\s*:?-{2,}:?\s*\|.*\|\s*$' })
    if ($flowHeader.Count -ne 1) { $c4.Add("§五 表头「| 日期 | 迭代 / 版本 |」应恰 1 条，实读 $($flowHeader.Count) 条") }
    if ($flowSep.Count -ne 1) { $c4.Add("§五 表分隔行应恰 1 条，实读 $($flowSep.Count) 条") }
    if ($flowHeader.Count -eq 1 -and $flowHeader[0] -notmatch '存量变更') { $c4.Add('§五 表头缺少「存量变更（无则填 —）」列（append-only 结构要求）') }
    $flowRows = @()
    foreach ($line in $sec5.Lines) {
        if ($line -notmatch '^\|') { continue }
        if ($line -match '^\|\s*:?-{2,}') { continue }
        if ($line -match '^\|\s*日期\s*\|\s*迭代\s*/\s*版本\s*\|') { continue }
        $dm = [regex]::Match($line, '^\|\s*(\d{4}-\d{2}-\d{2})\s*\|')
        if ($dm.Success) {
            $dt = [datetime]::MinValue
            if ([datetime]::TryParseExact($dm.Groups[1].Value, 'yyyy-MM-dd', [Globalization.CultureInfo]::InvariantCulture, [Globalization.DateTimeStyles]::None, [ref]$dt)) {
                $flowRows += [pscustomobject]@{ Date = $dt; Line = $line }
            } else { $c4.Add("§五 日期列非法：$($dm.Groups[1].Value)") }
        } else {
            $c4.Add("§五 存在无法解析的表行（非日期起始，疑似表头被篡改或列错位）：$($line.Substring(0, [Math]::Min(60, $line.Length)))")
        }
    }
    if ($flowRows.Count -lt 1) { $c4.Add("§五 流水数据行应至少 1 行，实读 $($flowRows.Count) 行") }
    Add-Check 'C4' 'FAIL' ($c4.Count -eq 0) $(if ($c4.Count -eq 0) {
        "§五 表头唯一（含「存量变更」列）、分隔行 1 条、流水 $($flowRows.Count) 行日期列均为 yyyy-MM-dd 合法日期"
    } else { $c4 -join '；' })

    # ── C5：§六 归档索引路径与裸归档文件名可解析 ──
    $pathCandidates = @()
    $bareCandidates = @()
    foreach ($line in $sec6.Lines) {
        foreach ($m in [regex]::Matches($line, '`((?:docs|build|scripts)/[^`]+)`')) { $pathCandidates += $m.Groups[1].Value }
        foreach ($m in [regex]::Matches($line, '`([^`/\\]+\.md)`')) { $bareCandidates += $m.Groups[1].Value }
    }
    $pathUnique = @($pathCandidates | Select-Object -Unique)
    $bareUnique = @($bareCandidates | Select-Object -Unique)
    if (($pathUnique.Count + $bareUnique.Count) -lt 6) {
        throw ("解析失败：§六 索引候选过少（路径 {0} 条 / 裸归档名 {1} 条），疑似索引格式变更" -f $pathUnique.Count, $bareUnique.Count)
    }
    $missing = @(); $skipped = 0; $skippedList = @()
    foreach ($rel in $pathUnique) {
        if ($rel -match '\{|\.\.\.') { $skipped++; $skippedList += $rel; continue }
        $full = Join-Path $RepoRoot ($rel -replace '/', [IO.Path]::DirectorySeparatorChar)
        $pathType = if ($rel.EndsWith('/')) { 'Container' } else { 'Leaf' }
        if (-not (Test-Path -LiteralPath $full -PathType $pathType)) { $missing += $rel }
    }
    # 裸归档名按本仓已知归档基目录查找（当前基线为 0 条；新归档子目录须同步登记此处）
    $bareBases = @('docs/_Archive', 'docs/_Archive/Store治理')
    foreach ($bare in $bareUnique) {
        $found = $false
        foreach ($base in $bareBases) {
            if (Test-Path -LiteralPath (Join-Path $RepoRoot ($base + '/' + $bare)) -PathType Leaf) { $found = $true; break }
        }
        if (-not $found) { $missing += $bare }
    }
    Add-Check 'C5' 'FAIL' ($missing.Count -eq 0) ("§六 索引路径 原始 {0} / 去重 {1} + 裸归档名 原始 {2} / 去重 {3}；缺失 [{4}]；模板跳过 {5} 条 [{6}]" -f $pathCandidates.Count, $pathUnique.Count, $bareCandidates.Count, $bareUnique.Count, ($missing -join ', '), $skipped, ($skippedList -join ', '))

    # ── C6：外部只读门禁（显式传目标路径，避免 cwd 错仓） ──
    if ($SkipExternalChecks) {
        Add-Check 'C6' 'FAIL' $null '已按 -SkipExternalChecks 跳过外部只读门禁（仅限变异实弹/独立单测）' $true
    } else {
        $extIssues = [System.Collections.Generic.List[string]]::new()
        foreach ($spec in @(
            @{ Name = 'check-text-encoding'; File = 'scripts/check-text-encoding.ps1'; Args = @('-Path', $RepoRoot) },
            @{ Name = 'gen-catalog -Check'; File = 'build/gen-catalog.ps1'; Args = @('-Check', '-RepoRoot', $RepoRoot) }
        )) {
            $scriptPath = Join-Path $RepoRoot $spec.File
            if (-not (Test-Path -LiteralPath $scriptPath)) { $extIssues.Add("$($spec.Name) 脚本缺失：$scriptPath"); continue }
            $extArgs = $spec.Args
            $out = & pwsh -NoProfile -WorkingDirectory $RepoRoot -File $scriptPath @extArgs 2>&1
            $code = $LASTEXITCODE
            if ($code -ne 0) { $extIssues.Add("$($spec.Name) exit=$code : $(($out | Select-Object -Last 2) -join ' ')") }
        }
        Add-Check 'C6' 'FAIL' ($extIssues.Count -eq 0) $(if ($extIssues.Count -eq 0) {
            '2 个外部只读门禁均 exit 0（check-text-encoding -Path / gen-catalog -Check -RepoRoot，目标显式指向本仓）'
        } else { $extIssues -join '；' })
    }

    # ── C7：瘦身阈值（WARN：§五流水 >40 行或跨年） ──
    $warns = [System.Collections.Generic.List[string]]::new()
    if ($flowRows.Count -gt 40) { $warns.Add("§五 流水 $($flowRows.Count) 行 > 40，应整段迁 docs/_Archive/技术债与边界台账-流水归档-{年份}.md 并做守恒校验") }
    $years = @($flowRows | ForEach-Object { $_.Date.Year } | Select-Object -Unique | Sort-Object)
    if ($years.Count -gt 1) { $warns.Add("§五 流水跨年（年份=[$($years -join ',')]），建议按年归档") }
    elseif ($years.Count -eq 1 -and $years[0] -lt $Today.Year) { $warns.Add("§五 流水全部落在往年 $($years[0])（Today=$($Today.ToString('yyyy-MM-dd'))），已达跨年归档条件") }
    Add-Check 'C7' 'WARN' ($warns.Count -eq 0) $(if ($warns.Count -eq 0) {
        "§五 流水 $($flowRows.Count) 行（≤40）且未跨年（年份=[$($years -join ',')]）"
    } else { $warns -join '；' })

    # ── C8：工作区脏态提示（INFO，绝不写 .git/index） ──
    $statusOut = @(& git --no-optional-locks -C $RepoRoot status --porcelain 2>&1)
    $gitCode = $LASTEXITCODE
    $statusDetail = if ($gitCode -ne 0) {
        "git 不可用或非仓库（exit=$gitCode）：$(($statusOut | Select-Object -First 1) -join '')"
    } else {
        "工作区非干净条目 $($statusOut.Count) 条（仅提示，不判失败）"
    }
    Add-Check 'C8' 'INFO' $null $statusDetail
}
catch {
    $msg = $_.Exception.Message
    if ($Json) {
        [pscustomobject]@{
            RepoRoot = $RepoRoot
            Today    = $Today.ToString('yyyy-MM-dd')
            Fail     = 1
            Warn     = 0
            Skipped  = @()
            Checks   = @()
            Error    = $msg
        } | ConvertTo-Json -Depth 5
    } else {
        Write-Output ("[FAIL] PARSE: {0}" -f $msg)
        Write-Output 'SUMMARY: FAIL=1 WARN=0 SKIP=0 (只读巡检，未修改仓库内任何文件)'
    }
    exit 1
}

$fails = @($results | Where-Object { $_.Ok -eq $false -and $_.Level -eq 'FAIL' })
$warnCount = @($results | Where-Object { $_.Ok -eq $false -and $_.Level -eq 'WARN' }).Count
$skippedIds = @($results | Where-Object { $_.Skipped } | ForEach-Object { $_.Id })

if ($Json) {
    [pscustomobject]@{
        RepoRoot = $RepoRoot
        Today    = $Today.ToString('yyyy-MM-dd')
        Fail     = $fails.Count
        Warn     = $warnCount
        Skipped  = $skippedIds
        Checks   = $results
    } | ConvertTo-Json -Depth 5
} else {
    foreach ($r in $results) {
        $tag = if ($r.Level -eq 'INFO') { 'INFO' } elseif ($r.Skipped) { 'SKIP' } elseif ($r.Ok -eq $true) { 'PASS' } else { $r.Level }
        Write-Output ("[{0}] {1}: {2}" -f $tag, $r.Id, $r.Detail)
    }
    Write-Output ("SUMMARY: FAIL={0} WARN={1} SKIP={2} (只读巡检，未修改仓库内任何文件)" -f $fails.Count, $warnCount, $skippedIds.Count)
}

if ($fails.Count -gt 0) { exit 1 }
exit 0
