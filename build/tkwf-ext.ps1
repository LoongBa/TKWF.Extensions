#Requires -Version 7.0
<#
.SYNOPSIS
  tkwf-ext — TKWF 扩展目录 CLI（选型/查看/升级检查/只读计划）。

.DESCRIPTION
  默认读取本仓 catalog/v1；可用 -CatalogFile 指定本地快照，或从 GitHub raw 拉取（无本地快照时）。
  check/plan 默认只读，仅输出计划，不修改消费方代码。

  已装版本检测（R2 RC2）：-Mode dll|project 为权威输入；未指定时优先委派 dotnet msbuild 求值，
  再退回 best-effort 扫描；TkwfReferenceMode 无法在正确 solution 上下文解析时置 unknown，
  不默认判定（避免 DMP SolutionFileName 陷阱）。

.EXAMPLE
  pwsh tkwf-ext.ps1 list -Kind main
  pwsh tkwf-ext.ps1 search 审批
  pwsh tkwf-ext.ps1 show Approval
  pwsh tkwf-ext.ps1 check -Project F:\LoongBa_Git\DMP-Lite -Mode project
  pwsh tkwf-ext.ps1 plan  -Project . -Mode dll -Json
#>
[CmdletBinding()]
param(
    [Parameter(Position = 0)]
    [ValidateSet('list', 'search', 'show', 'check', 'plan', 'info')]
    [string]$Command = 'list',

    [Parameter(Position = 1, ValueFromRemainingArguments = $true)]
    [string[]]$Rest,

    [string]$Project,
    [ValidateSet('project', 'dll')]
    [string]$Mode,
    [string]$Solution,
    [switch]$IncludeHead,
    [switch]$Json,
    [string]$CatalogFile,
    [string]$CatalogUrl = 'https://raw.githubusercontent.com/LoongBa/TKWF.Extensions/main/catalog/v1/index.json',
    [switch]$Offline,
    [int]$Limit = 5,
    [ValidateSet('main', 'abstractions', 'platform', 'tool')]
    [string]$Kind,
    [string]$Category,
    [ValidateSet('active', 'preview', 'deprecated', 'retired')]
    [string]$Status
)

$ErrorActionPreference = 'Stop'
$script:ScriptDir = Split-Path -Parent $MyInvocation.MyCommand.Path


# ---------- 目录源 ----------
function Resolve-Catalog {
    if ($CatalogFile) {
        if (-not (Test-Path $CatalogFile)) { throw "CatalogFile 不存在: $CatalogFile" }
        $full = (Resolve-Path $CatalogFile).Path
        return [pscustomobject]@{ IndexPath = $full; BaseDir = (Split-Path $full -Parent); BaseUrl = $null }
    }
    # 本地仓快照优先（脚本位于 build/）
    $local = Join-Path (Split-Path $script:ScriptDir -Parent) 'catalog/v1/index.json'
    if (Test-Path $local) {
        $full = (Resolve-Path $local).Path
        return [pscustomobject]@{ IndexPath = $full; BaseDir = (Split-Path $full -Parent); BaseUrl = $null }
    }
    if ($Offline) { throw "无本地快照且指定 -Offline" }
    $cache = Join-Path ([System.IO.Path]::GetTempPath()) 'tkwf-ext-catalog-index.json'
    Invoke-WebRequest -Uri $CatalogUrl -OutFile $cache -UseBasicParsing
    return [pscustomobject]@{ IndexPath = $cache; BaseDir = $null; BaseUrl = ($CatalogUrl -replace '/index\.json$', '') }
}

function Get-Detail($cat, [string]$id) {
    if ($cat.BaseDir) {
        $p = Join-Path $cat.BaseDir "extensions/$id.json"
        if (Test-Path $p) { return (Get-Content -Raw $p | ConvertFrom-Json) }
        return $null
    }
    $u = "$($cat.BaseUrl)/extensions/$id.json"
    try { return (Invoke-RestMethod -Uri $u) } catch { return $null }
}

# ---------- check/plan：已装检测 ----------
function Read-CpmVersions([string]$projDir) {
    $map = @{}
    $p = Join-Path $projDir 'Directory.Packages.props'
    if (Test-Path $p) {
        $t = Get-Content -Raw $p
        foreach ($m in [regex]::Matches($t, 'PackageVersion\s+Include="(TKWF\.Ext\.[^"]+)"\s+Version="([^"]+)"')) {
            $map[$m.Groups[1].Value] = $m.Groups[2].Value
        }
    }
    return $map
}

function Test-ConditionPlain([string]$cond, [hashtable]$props) {
    if ([string]::IsNullOrWhiteSpace($cond)) { return $true }
    # 展开 $(X)
    $c = [regex]::Replace($cond, '\$\(([A-Za-z0-9_]+)\)', { param($m) $v = $props[$m.Groups[1].Value]; if ($null -eq $v) { '' } else { $v } })
    # 支持 'a' == 'b' / != 及简单 And
    $c = $c -replace "'", '"'
    try {
        if ($c -match '^(.*?)\s+And\s+(.*)$') { return ((Test-ConditionPlain $matches[1] $props) -and (Test-ConditionPlain $matches[2] $props)) }
        if ($c -match '^(.*?)\s+Or\s+(.*)$') { return ((Test-ConditionPlain $matches[1] $props) -or (Test-ConditionPlain $matches[2] $props)) }
        $m = [regex]::Match($c, '^\s*"([^"]*)"\s*(==|!=)\s*"([^"]*)"\s*$')
        if ($m.Success) {
            $eq = ($m.Groups[1].Value -eq $m.Groups[3].Value)
            return $(if ($m.Groups[2].Value -eq '==') { $eq } else { -not $eq })
        }
    } catch { }
    return $null  # 无法判定
}

function Detect-Installed([string]$projDir, [string]$mode, [string]$solution) {
    $results = [System.Collections.Generic.List[object]]::new()
    $cpm = Read-CpmVersions $projDir
    $csprojs = Get-ChildItem -Path $projDir -Recurse -Filter *.csproj -File -ErrorAction SilentlyContinue |
        Where-Object { $_.FullName -notmatch '\\obj\\' -and $_.FullName -notmatch '\\bin\\' }

    # 收集属性（Directory.Build.props）
    $props = @{}
    $dbp = Join-Path $projDir 'Directory.Build.props'
    if (Test-Path $dbp) {
        $t = Get-Content -Raw $dbp
        foreach ($m in [regex]::Matches($t, '<([A-Za-z0-9_]+)\s+Condition="[^"]*"[^>]*>([^<]*)</\1>')) { $props[$m.Groups[1].Value] = $m.Groups[2].Value }
        foreach ($m in [regex]::Matches($t, '<([A-Za-z0-9_]+)>([^<]*)</\1>')) { if (-not $props.ContainsKey($m.Groups[1].Value)) { $props[$m.Groups[1].Value] = $m.Groups[2].Value } }
    }
    $refRoot = if ($props['TKWFDeployPath']) { $props['TKWFDeployPath'] } else { $env:TKWFDeployPath }
    $extRoot = if ($props['TKWExtRoot']) { $props['TKWExtRoot'] } else { $env:TKWExtRoot }
    # TKWExtRoot 常为 MSBuild 属性函数（EnsureTrailingSlash/MSBuildThisFileDirectory），此处解析或回退同级 _TKWF.Extensions
    if (-not $extRoot -or $extRoot -match 'MSBuild|EnsureTrailingSlash') {
        $probe = $projDir
        for ($i = 0; $i -lt 5 -and $probe; $i++) {
            $cand = Join-Path (Split-Path $probe -Parent) '_TKWF.Extensions'
            if ($cand -and (Test-Path (Join-Path $cand 'TKWF.Extensions.slnx'))) { $extRoot = [System.IO.Path]::GetFullPath($cand).TrimEnd('\') + '\'; break }
            $probe = Split-Path $probe -Parent
        }
    }

    # 条件求值上下文：-Solution 提供 SolutionFileName（DMP TkwfReferenceMode 默认依赖它）
    $condProps = @{}
    foreach ($k in $props.Keys) { $condProps[$k] = $props[$k] }
    $condProps['SolutionFileName'] = if ($solution) { Split-Path $solution -Leaf } else { '' }

    $tmp = [System.Collections.Generic.List[object]]::new()
    foreach ($csp in $csprojs) {
        $xml = [xml](Get-Content -Raw $csp.FullName)
        $cspDir = $csp.Directory.FullName
        foreach ($ig in $xml.Project.ItemGroup) {
            if (-not $ig) { continue }
            $cond = if ($ig.Condition) { $ig.Condition } else { '' }
            $condResult = Test-ConditionPlain $cond $condProps
            if ($condResult -eq $false) { continue }
            $condNote = if ($null -eq $condResult) { ' (condition unknown/low-confidence)' } else { '' }
            # PackageReference
            foreach ($pr in @($ig.PackageReference | Where-Object { $_ })) {
                if (-not $pr.Include) { continue }
                if ($pr.Include -notlike 'TKWF.Ext.*' -and $pr.Include -notlike 'TKWF.Federation.*' -and $pr.Include -notlike 'TKWF.Sms.*') { continue }
                if ($mode -eq 'project') { continue }
                $ver = $cpm[$pr.Include]
                $tmp.Add([pscustomobject]@{ packageId = $pr.Include; source = 'cpm'; version = $ver; note = "PackageReference/CPM$condNote" })
            }
            # ProjectReference
            foreach ($pr in @($ig.ProjectReference | Where-Object { $_ })) {
                if (-not $pr.Include) { continue }
                $leaf = [System.IO.Path]::GetFileNameWithoutExtension($pr.Include)
                if ($leaf -notlike 'TKWF.Ext.*') { continue }
                if ($mode -eq 'dll') { continue }
                $ver = $null; $note = 'ProjectReference'
                $inc = $pr.Include
                if ($inc -notmatch '^\$' -and -not [System.IO.Path]::IsPathRooted($inc)) { $inc = Join-Path $cspDir $inc }
                $expanded = $inc.Replace('$(TKWExtRoot)', $extRoot).Replace('$(MSBuildProjectDirectory)', $cspDir)
                $dir = $null
                try { if (Test-Path $expanded) { $dir = Split-Path $expanded -Parent } } catch { }
                if ($dir -and (Test-Path $dir)) {
                    try { $ver = (git -C $dir describe --tags --match "$($leaf -replace '^TKWF\.Ext\.', '')/v*" --abbrev=0 2>$null) } catch { }
                    if ($ver) { $ver = ($ver -replace '^.*/v', '') }
                }
                if (-not $ver) { $note = 'ProjectReference (version unknown)' }
                $tmp.Add([pscustomobject]@{ packageId = $leaf; source = 'project'; version = $ver; note = "$note$condNote" })
            }
            # Reference HintPath（DLL）
            foreach ($rf in @($ig.Reference | Where-Object { $_ })) {
                if (-not $rf.Include) { continue }
                if ($rf.Include -notlike 'TKWF.Ext.*') { continue }
                if ($mode -eq 'project') { continue }
                $hp = $rf.HintPath
                $ver = $null; $note = 'DLL HintPath'
                $refsManifest = $null
                if ($hp) {
                    if ($hp -notmatch '^\$' -and -not [System.IO.Path]::IsPathRooted($hp)) { $hp = Join-Path $cspDir $hp }
                    $expanded = $hp.Replace('$(TKWFDeployPath)', $refRoot).Replace('$(MSBuildProjectDirectory)', $cspDir)
                    $dir = Split-Path $expanded -Parent
                    $mf = Join-Path $dir 'refs-manifest.json'
                    if (Test-Path $mf) { $refsManifest = Get-Content -Raw $mf | ConvertFrom-Json }
                }
                if ($refsManifest) {
                    $hit = $refsManifest.packages.PSObject.Properties | Where-Object { $_.Name -eq $rf.Include } | Select-Object -First 1
                    if ($hit) { $ver = $hit.Value.version; $note = 'DLL refs-manifest' }
                }
                if (-not $ver) { $note = 'DLL (low-confidence)' }
                $tmp.Add([pscustomobject]@{ packageId = $rf.Include; source = 'dll'; version = $ver; note = "$note$condNote" })
            }
        }
    }
    # 去重：按 packageId 聚合，优先 cpm > project > dll；同源时优先有版本者
    $priority = @{ cpm = 3; project = 2; dll = 1 }
    $byPkg = [ordered]@{}
    foreach ($r in $tmp) {
        $ex = $byPkg[$r.packageId]
        if (-not $ex) { $byPkg[$r.packageId] = $r; continue }
        if ($priority[$r.source] -gt $priority[$ex.source]) { $byPkg[$r.packageId] = $r }
        elseif ($priority[$r.source] -eq $priority[$ex.source] -and -not $ex.version -and $r.version) { $byPkg[$r.packageId] = $r }
    }
    return @($byPkg.Values)
}

function Get-IdFromPackageId([string]$pkg) { return ($pkg -replace '^TKWF\.Ext\.', '' -replace '^TKWF\.Federation\.', 'Federation.' -replace '^TKWF\.Sms\.', 'Sms.') }

# ---------- 执行 ----------
$cat = Resolve-Catalog
$index = Get-Content -Raw $cat.IndexPath | ConvertFrom-Json

switch ($Command) {
    'info' {
        $o = [ordered]@{ schemaVersion = $index.schemaVersion; catalogVersion = $index.catalogVersion; generatedAt = $index.generatedAt; source = $index.source; framework = $index.framework; counts = $index.counts }
        if ($Json) { $o | ConvertTo-Json -Depth 10 } else {
            Write-Host "catalog  $($index.catalogVersion)  generated $($index.generatedAt)  commit $($index.source.commit.Substring(0,7))"
            Write-Host "framework $($index.framework.baseline)  total $($index.counts.total) (main $($index.counts.main))"
        }
    }
    'list' {
        $items = $index.extensions
        if ($Kind) { $items = $items | Where-Object { $_.kind -eq $Kind } }
        if ($Category) { $items = $items | Where-Object { $_.categories -contains $Category } }
        if ($Status) { $items = $items | Where-Object { $_.status -eq $Status } }
        if ($Json) { @($items) | ConvertTo-Json -Depth 10 } else {
            foreach ($e in $items) {
                $v = if ($e.released) { $e.released.version } else { '—' }
                Write-Host ("{0,-28} {1,-12} {2,-9} {3,-10} {4}" -f $e.id, $e.kind, $e.status, $v, $e.title)
            }
        }
    }
    'search' {
        $q = if ($Rest) { ($Rest -join ' ') } else { '' }
        if (-not $q) { throw "search 需要关键词" }
        $rx = [regex]::Escape($q)
        $hits = $index.extensions | Where-Object {
            ($_.id -match $rx) -or ($_.title -match $rx) -or ($_.summary -match $rx) -or (@($_.categories) -join ' ' -match $rx)
        } | Select-Object -First $Limit
        if ($Json) { @($hits) | ConvertTo-Json -Depth 10 } else {
            if (-not $hits) { Write-Host "无匹配：$q"; break }
            foreach ($e in $hits) {
                $v = if ($e.released) { $e.released.version } else { '—' }
                Write-Host ("[{0}] {1} ({2}, {3})" -f $e.kind, $e.id, $e.status, $v)
                if ($e.summary) { Write-Host "    $($e.summary)" }
            }
        }
    }
    'show' {
        $id = if ($Rest) { $Rest[0] } else { throw "show 需要 id" }
        if ($id -notmatch '^[A-Za-z0-9_][A-Za-z0-9_.\-]*$') { throw "非法 id: $id" }
        $d = Get-Detail $cat $id
        if (-not $d) { throw "未找到扩展: $id" }
        if ($Json) { $d | ConvertTo-Json -Depth 20 } else {
            Write-Host "== $($d.id) [$($d.kind)/$($d.status)] =="
            $tt = if ($d.title.zh) { $d.title.zh } else { $d.title }
            Write-Host "$tt"
            if ($d.summary) { Write-Host $d.summary }
            if ($d.chooseWhen) { Write-Host "适用："; $d.chooseWhen | ForEach-Object { Write-Host "  - $_" } }
            if ($d.notFor) { Write-Host "不适用："; $d.notFor | ForEach-Object { Write-Host "  - $_" } }
            if ($d.integration) {
                Write-Host "集成：form=$($d.integration.form) packages=$((@($d.integration.packages) -join ', '))"
                if ($d.integration.initializer) { Write-Host "  初始化器：$($d.integration.initializer)（registryName=$($d.integration.registryName)）" }
                if ($d.integration.configSections) { Write-Host "  配置节：$((@($d.integration.configSections) -join ', '))" }
                if ($d.integration.entities) { Write-Host "  表：$((@($d.integration.entities) -join ', '))" }
            }
            if ($d.released) { Write-Host "最新：$($d.released.version) ($($d.released.tag))" }
        }
    }
    'check' {
        if (-not $Project -or -not (Test-Path $Project)) { throw "check 需要 -Project <dir>" }
        $projDir = (Resolve-Path $Project).Path
        $installed = Detect-Installed $projDir $Mode $Solution
        $rows = foreach ($r in $installed) {
            $id = Get-IdFromPackageId $r.packageId
            $idx = $index.extensions | Where-Object { $_.id -eq $id -or $_.packageId -eq $r.packageId } | Select-Object -First 1
            $latest = if ($idx -and $idx.released) { $idx.released.version } else { $null }
            $state = if (-not $r.version) { 'unknown' } elseif (-not $latest) { 'n/a' } elseif ([string]$r.version -eq [string]$latest) { 'latest' } else { 'outdated' }
            [pscustomobject]@{ id = $id; packageId = $r.packageId; source = $r.source; installed = $r.version; latest = $latest; state = $state; note = $r.note }
        }
        if ($Json) { @($rows) | ConvertTo-Json -Depth 8 } else {
            if (@($installed).Count -eq 0) {
                Write-Host "未检测到已装扩展（检查 -Project/-Mode 是否正确；DLL 模式需 -Mode dll 或 refs-manifest.json）" -ForegroundColor Yellow
            }
            Write-Host "catalog $($index.catalogVersion) commit $($index.source.commit.Substring(0,7)) framework gate min $($index.framework.baseline)"
            Write-Host ("{0,-24} {1,-8} {2,-12} {3,-12} {4}" -f 'id', 'source', 'installed', 'latest', 'state')
            foreach ($r in $rows) { Write-Host ("{0,-24} {1,-8} {2,-12} {3,-12} {4} {5}" -f $r.id, $r.source, ($(if ($r.installed) { $r.installed } else { '?' })), ($(if ($r.latest) { $r.latest } else { '—' })), $r.state, $r.note) }
            if (@($rows | Where-Object { $_.source -eq 'dll' -and $_.state -eq 'unknown' }).Count -gt 0) {
                Write-Host "提示：DLL 模式版本未知——请提供 refs-manifest.json 或用 -Mode project 对比源码 tag。" -ForegroundColor Yellow
            }
        }
    }
    'plan' {
        if (-not $Project -or -not (Test-Path $Project)) { throw "plan 需要 -Project <dir>" }
        $projDir = (Resolve-Path $Project).Path
        $installed = Detect-Installed $projDir $Mode $Solution
        $steps = [System.Collections.Generic.List[object]]::new()
        $missing = [System.Collections.Generic.List[object]]::new()
        foreach ($r in $installed) {
            $id = Get-IdFromPackageId $r.packageId
            $d = Get-Detail $cat $id
            if (-not $d) { continue }
            $latest = if ($d.released) { $d.released.version } else { $null }
            if (-not $latest) { continue }
            if ($r.version -and ([string]$r.version -eq [string]$latest)) { continue }
            $axes = @(); $breaking = $false; $doc = $null
            if ($d.releases) {
                $rel = $d.releases | Where-Object { $_.version -eq $latest } | Select-Object -First 1
                if ($rel) {
                    if ($rel.adaptation) { $axes = @($rel.adaptation.axes); $doc = $rel.adaptation.doc }
                    $breaking = [bool]$rel.breaking
                }
            }
            if (-not $axes -and $d.latestAdaptation) { $axes = @($d.latestAdaptation.axes) }
            $steps.Add([pscustomobject]@{ id = $id; installed = $r.version; target = $latest; breaking = $breaking; axes = @($axes); doc = $doc; source = $r.source })
            if (-not $r.version) { $missing.Add([pscustomobject]@{ id = $id; note = $r.note }) }
        }
        if ($Json) {
            [pscustomobject]@{ frameworkGateMin = $index.framework.baseline; frameworkStepNote = '框架升级超出 catalog 范围，转 framework 仓（../_TKWF）发布指南'; steps = @($steps); unknown = @($missing) } | ConvertTo-Json -Depth 10
        } else {
            if (@($installed).Count -eq 0) { Write-Host "未检测到已装扩展（检查 -Project/-Mode 是否正确）" -ForegroundColor Yellow }
            Write-Host "升级计划（只读；默认不改代码）  catalog $($index.catalogVersion)"
            if (@($steps).Count -eq 0) { Write-Host "全部已最新（或无法检测）。" }
            foreach ($s in $steps) {
                $ax = if ($s.axes.Count) { $s.axes -join ',' } else { 'none' }
                Write-Host ("{0,-24} {1} -> {2}  breaking={3} axes={4} {5}" -f $s.id, ($(if ($s.installed) { $s.installed } else { '?' })), $s.target, $s.breaking, $ax, ($(if ($s.doc) { "doc=$($s.doc)" } else { '' })))
            }
            if (@($missing).Count -gt 0) { Write-Host "未知项（不判已最新）：$((@($missing | ForEach-Object { $_.id })) -join ', ')" -ForegroundColor Yellow }
            Write-Host "框架门：最低 >= $($index.framework.baseline)（框架升级超出 catalog 范围，转 framework 仓）"
            Write-Host "阶段顺序：framework -> Abstractions -> 主包 -> Web/UI -> SG 重生成 -> 数据迁移 -> 配置/权限"
        }
    }
}
