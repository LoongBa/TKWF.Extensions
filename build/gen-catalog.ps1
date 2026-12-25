#Requires -Version 7.0
<#
.SYNOPSIS
  生成扩展机器可读目录 catalog/v1（index.json / extensions/{id}.json / llms.txt / index.md / schema）。

.DESCRIPTION
  事实源分层（P2）：可派生事实（版本/tag/依赖/基线/初始化器/配置节/实体等）由本脚本从
  git tag / csproj / Directory.Packages.props / 源码扫描派生；手工判断（选型/能力/成本/适配）
  来自每个扩展的 extension.manifest.json 与 docs/适配通知/*.md front matter。

  枚举源 = _Framework/*/*.csproj ∪ docs/versions.json：
    - csproj 独有（未打 tag）→ released=null, status=preview
    - versions.json 独有（退役，无 csproj）→ status=retired。
    双向差集未归类即 Error（不静默）。

.PARAMETER Check
  生成到临时目录并与已提交目录做内容比对（忽略 generatedAt/catalogVersion 等易变字段）；有差异非零退出。

.PARAMETER SkipScan
  跳过源码扫描（初始化器/配置节/权限键/实体/端点），仅用 manifest + csproj + tag（加速）。

.PARAMETER MaxReleases
  每包保留的历史 release 数（默认 5）。

.EXAMPLE
  pwsh build/gen-catalog.ps1
  pwsh build/gen-catalog.ps1 -Check
#>
param(
    [string]$RepoRoot = (Get-Location).Path,
    [switch]$Check,
    [switch]$SkipScan,
    [switch]$CheckNuget,
    [int]$MaxReleases = 5,
    [string]$OutDir
)

$ErrorActionPreference = 'Stop'

$SchemaVersion = '1.0'
$IndexByteBudget = 32 * 1024
$IndexByteHardMax = 64 * 1024

function Write-Utf8NoBom([string]$Path, [string]$Text) {
    $enc = [System.Text.UTF8Encoding]::new($false)
    [System.IO.File]::WriteAllText($Path, $Text, $enc)
}

function Rel($base, $p) {
    $rel = [System.IO.Path]::GetRelativePath($base, $p)
    return ($rel -replace '\\', '/')
}

# ---------- 定位仓库根 ----------
$repo = (Resolve-Path $RepoRoot).Path
if (-not (Test-Path (Join-Path $repo 'TKWF.Extensions.slnx'))) {
    $parent = Split-Path $repo -Parent
    if (Test-Path (Join-Path $parent 'TKWF.Extensions.slnx')) { $repo = $parent }
    else { throw "无法定位 TKWF.Extensions.slnx（给定: $RepoRoot）" }
}
if (-not $OutDir) { $OutDir = Join-Path $repo 'catalog/v1' }

$script:Warnings = [System.Collections.Generic.List[object]]::new()
$script:Errors = [System.Collections.Generic.List[object]]::new()
function Add-Warn($code, $msg, $where) { $script:Warnings.Add([pscustomobject]@{ code = $code; msg = $msg; where = $where }) }
function Add-Err($code, $msg, $where) { $script:Errors.Add([pscustomobject]@{ code = $code; msg = $msg; where = $where }) }

# nuget.org flatcontainer 可用性（离线/失败 → unknown，不静默判 false）
$script:NugetCache = @{}
function Test-NugetVersion([string]$packageId, [string]$version) {
    if (-not $packageId -or -not $version) { return 'unknown' }
    $key = "$packageId@$version"
    if ($script:NugetCache.ContainsKey($key)) { return $script:NugetCache[$key] }
    $result = 'unknown'
    try {
        $u = "https://api.nuget.org/v3-flatcontainer/$($packageId.ToLower())/index.json"
        $resp = Invoke-RestMethod -Uri $u -TimeoutSec 15 -ErrorAction Stop
        if ($resp.versions -contains $version) { $result = $true } else { $result = $false }
    } catch { $result = 'unknown' }
    $script:NugetCache[$key] = $result
    return $result
}

Push-Location $repo
try {
    $gitCommit = (git rev-parse HEAD).Trim()
    $gitRef = 'main'
    try {
        $b = git rev-parse --abbrev-ref HEAD
        if ($b) { $gitRef = $b.Trim() }
    } catch { }
    $nowIso = (Get-Date).ToUniversalTime().ToString('yyyy-MM-ddTHH:mm:ssZ')
    $today = (Get-Date).ToString('yyyy-MM-dd')

    # ---------- 框架基线（当前 CPM） ----------
    $cpmPath = Join-Path $repo 'Directory.Packages.props'
    $cpmRaw = $null
    $fwBaseline = $null
    if (Test-Path $cpmPath) {
        $cpmText = Get-Content -Raw $cpmPath
        $m = [regex]::Match($cpmText, 'PackageVersion\s+Include="TKWF\.Domain"\s+Version="([^"]+)"')
        if ($m.Success) {
            $cpmRaw = $m.Groups[1].Value
            $fwBaseline = ($cpmRaw -replace '-local$', '')
        }
    }
    if (-not $fwBaseline) { Add-Warn 'FW001' '未能从 Directory.Packages.props 读取 TKWF.Domain 版本' 'Directory.Packages.props' }

    # ---------- versions.json ----------
    $versionsPath = Join-Path $repo 'docs/versions.json'
    $versions = [ordered]@{}
    if (Test-Path $versionsPath) {
        $vj = Get-Content -Raw $versionsPath | ConvertFrom-Json
        foreach ($p in $vj.packages.PSObject.Properties) {
            $versions[$p.Name] = [pscustomobject]@{
                version = $p.Value.version
                tag     = $p.Value.tag
                created = $p.Value.created
            }
        }
    }
    else { Add-Err 'VER001' 'docs/versions.json 不存在' 'docs/versions.json' }

    # ---------- 枚举 csproj ----------
    $fwRoot = Join-Path $repo '_Framework'
    $csprojs = Get-ChildItem -Path $fwRoot -Recurse -Filter *.csproj -File |
        Where-Object { $_.FullName -notmatch '\\\{Namespace\}\\' -and $_.Name -notmatch '\{Namespace\}' }

    # 收集 tag（一次）
    $allTags = @(git tag --list)
    $tagsByPackage = @{}
    $versionline = @{}
    foreach ($t in $allTags) {
        if ($t -match '^([^/]+)/(v?(\d+\.\d+\.\d+))$') {
            $pkg = $matches[1]; $ver = $matches[3]
            if (-not $tagsByPackage.ContainsKey($pkg)) { $tagsByPackage[$pkg] = [System.Collections.Generic.List[object]]::new() }
            $tagsByPackage[$pkg].Add([pscustomobject]@{ tag = $t; version = $ver })
        }
    }
    foreach ($k in @($tagsByPackage.Keys)) {
        $tagsByPackage[$k] = @($tagsByPackage[$k] | Sort-Object { $_.version -as [version] } -Descending)
    }

    function Get-FwBaselineForTag([string]$tag) {
        if (-not $tag) { return $null }
        try {
            $txt = git show "${tag}:Directory.Packages.props" 2>$null
            if (-not $txt) { return $null }
            $t = ($txt -join "`n")
            $mm = [regex]::Match($t, 'PackageVersion\s+Include="TKWF\.Domain"\s+Version="([^"]+)"')
            if ($mm.Success) { return ($mm.Groups[1].Value -replace '-local$', '') }
        } catch { }
        return $null
    }

    # ---------- 源码扫描（best-effort） ----------
    function Invoke-SourceScan([string]$dir) {
        $r = [ordered]@{ initializer = $null; registryName = $null; webExtension = $null; configSections = @(); permissionKeys = @(); entities = @(); endpoints = @() }
        if (-not (Test-Path $dir)) { return $r }
        $cs = Get-ChildItem -Path $dir -Recurse -Filter *.cs -File -ErrorAction SilentlyContinue |
            Where-Object { $_.FullName -notmatch '\\obj\\' -and $_.FullName -notmatch '\\bin\\' -and $_.FullName -notmatch '\.g\.' }
        $cfg = [System.Collections.Generic.SortedSet[string]]::new()
        $perm = [System.Collections.Generic.SortedSet[string]]::new()
        $ents = [System.Collections.Generic.SortedSet[string]]::new()
        foreach ($f in $cs) {
            $txt = Get-Content -Raw $f.FullName
            if ($null -eq $txt) { continue }
            # 去除注释（行注释 + 块注释），避免注释里的 [TKWFExtension] 被误匹配
            $clean = [regex]::Replace($txt, '(?s)/\*.*?\*/', '')
            $clean = [regex]::Replace($clean, '(?m)^\s*//.*$', '')
            if (-not $r.initializer) {
                # [TKWFExtension] 或 [TKWFExtension("Name")]；registryName 取特性 name 实参（单一事实源，不猜 id）
                $mi = [regex]::Match($clean, '\[TKWFExtension(?:\s*\(\s*"([^"]+)"\s*\))?\][\s\S]{0,600}?class\s+([A-Za-z0-9_]+)\s*(?:<[^>]*>)?\s*:\s*[A-Za-z0-9_.]*ExtensionInitializer')
                if ($mi.Success) { $r.initializer = $mi.Groups[2].Value; if ($mi.Groups[1].Success -and $mi.Groups[1].Value) { $r.registryName = $mi.Groups[1].Value } }
            }
            if (-not $r.webExtension) {
                $mw = [regex]::Match($clean, 'class\s+([A-Za-z0-9_]+)\s*:\s*[A-Za-z0-9_\.]*IWebExtension')
                if ($mw.Success) { $r.webExtension = $mw.Groups[1].Value }
                else {
                    $mw2 = [regex]::Match($clean, 'class\s+([A-Za-z0-9_]+)\s*:\s*[A-Za-z0-9_\.]*WebExtensionBase')
                    if ($mw2.Success) { $r.webExtension = $mw2.Groups[1].Value }
                }
            }
            foreach ($mm in [regex]::Matches($txt, '"TKWF:[A-Za-z0-9:_]+"')) { $cfg.Add($mm.Value.Trim('"')) | Out-Null }
            # [RequirePermission("X")] 或 [RequirePermission(nameof(X))]（best-effort）
            foreach ($mm in [regex]::Matches($txt, '\[RequirePermission\(\s*(?:nameof\(([A-Za-z0-9_.]+)\)|"([^"]+)"|([A-Za-z0-9_.]+))')) {
                $key = if ($mm.Groups[1].Success) { $mm.Groups[1].Value } elseif ($mm.Groups[2].Success) { $mm.Groups[2].Value } else { $mm.Groups[3].Value }
                if ($key -and $key -notin @('nameof', 'typeof')) { $perm.Add($key) | Out-Null }
            }
            foreach ($mm in [regex]::Matches($txt, '\[Table\(\s*Name\s*=\s*"([^"]+)"')) { $ents.Add($mm.Groups[1].Value) | Out-Null }
        }
        $r.configSections = @($cfg)
        $r.permissionKeys = @($perm)
        $r.entities = @($ents)
        # 兜底：有初始化器但特性未带 name 实参时，按类名派生（AccountExtensionInitializer → Account）
        if ($r.initializer -and -not $r.registryName) {
            $r.registryName = ($r.initializer -replace 'ExtensionInitializer$', '')
        }
        return $r
    }

    # ---------- 适配通知 front matter ----------
    $adaptIndex = @{}  # id -> list of front-matter objects
    $adaptDir = Join-Path $repo 'docs/适配通知'
    if (Test-Path $adaptDir) {
        foreach ($f in Get-ChildItem -Path $adaptDir -Filter *.md -File) {
            $raw = Get-Content -Raw $f.FullName
            $fm = [regex]::Match($raw, '(?s)^\ufeff?---\r?\n(.*?)\r?\n---\r?\n')
            if (-not $fm.Success) { continue }
            $body = $fm.Groups[1].Value
            $obj = @{}
            foreach ($line in ($body -split "`r?`n")) {
                if ($line -match '^\s*([A-Za-z0-9_]+)\s*:\s*(.*)$') {
                    $key = $matches[1]; $val = $matches[2].Trim()
                    if ($val -match '^\[(.*)\]$') {
                        $obj[$key] = @(($matches[1] -split ',') | ForEach-Object { $_.Trim().Trim('"').Trim("'") } | Where-Object { $_ })
                    }
                    else {
                        $obj[$key] = $val.Trim('"').Trim("'")
                    }
                }
            }
            $exts = $obj['extensions']
            if (-not $exts) { continue }
            # 可选逐扩展版本映射（多包多版本适配通知防扁平 versions 交叉误配；未提供则以扁平 versions 兜底）
            $versByExt = $null
            if ($obj['versionsByExtension']) {
                try {
                    $versByExt = $obj['versionsByExtension'] | ConvertFrom-Json -AsHashtable
                }
                catch {
                    throw "适配通知 front matter versionsByExtension 非法 JSON：$($f.Name)（$($_.Exception.Message)）"
                }
            }
            $rel = Rel $repo $f.FullName
            foreach ($e in @($exts)) {
                $eid = $e
                if ($eid -match '^TKWF\.Ext\.(.+)$') { $eid = $matches[1] }
                if (-not $adaptIndex.ContainsKey($eid)) { $adaptIndex[$eid] = [System.Collections.Generic.List[object]]::new() }
                $vers = @($obj['versions'])
                if ($versByExt) {
                    $mapKey = if ($versByExt.ContainsKey($e)) { $e } elseif ($versByExt.ContainsKey($eid)) { $eid } else { $null }
                    if ($mapKey) { $vers = @($versByExt[$mapKey]) }
                }
                $axes = @($obj['axes'])
                $adaptIndex[$eid].Add([pscustomobject]@{
                        versions = $vers
                        axes     = $axes
                        breaking = ($obj['breaking'] -eq 'true')
                        status   = if ($obj['status']) { $obj['status'] } else { 'unknown' }
                        doc      = $rel
                    })
            }
        }
    }

    # ---------- 组装条目 ----------
    $entries = [System.Collections.Generic.List[object]]::new()
    $seenIds = @{}
    $csprojIds = @{}
    $untagged = [System.Collections.Generic.List[string]]::new()

    function Resolve-Kind([string]$id, [string]$pkgId, [bool]$isPackable) {
        if (-not $isPackable) { return 'tool' }
        if ($id -like '*.Abstractions' -or $pkgId -like '*.Abstractions') { return 'abstractions' }
        if ($pkgId -match '^TKWF\.Federation\.' -and $pkgId -notmatch '\.Abstractions$') { return 'platform' }
        if ($pkgId -match '^TKWF\.Sms\.' -and $pkgId -notmatch '\.Abstractions$') { return 'platform' }
        return 'main'
    }
    function Resolve-Role([string]$kind, [string]$id) {
        if ($kind -ne 'main') { return $null }
        if ($id -like '*.Web') { return 'web' }
        if ($id -like '*.SignalR' -or $id -like '*.Quartz' -or $id -like '*.MessageGateway') { return 'integration' }
        return 'core'
    }

    foreach ($csp in $csprojs) {
        $dir = $csp.Directory
        $id = $dir.Name
        if ($seenIds.ContainsKey($id)) { Add-Err 'DUP001' "重复 id: $id" (Rel $repo $csp.FullName); continue }
        $seenIds[$id] = $true
        $csprojIds[$id] = $true

        $xml = [xml](Get-Content -Raw $csp.FullName)
        $pkgId = $null; $tfm = $null; $isPackable = $true; $desc = $null; $tagPrefix = $null
        foreach ($pg in $xml.Project.PropertyGroup) {
            if (-not $pkgId -and $pg.PackageId) { $pkgId = $pg.PackageId }
            if (-not $tfm -and $pg.TargetFramework) { $tfm = $pg.TargetFramework }
            if ($pg.IsPackable) { $isPackable = ($pg.IsPackable -eq 'true') }
            if (-not $desc -and $pg.Description) { $desc = $pg.Description }
            if (-not $tagPrefix -and $pg.MinVerTagPrefix) { $tagPrefix = $pg.MinVerTagPrefix }
        }
        if (-not $pkgId) { $pkgId = "TKWF.Ext.$id" }
        $kind = Resolve-Kind $id $pkgId $isPackable
        $role = Resolve-Role $kind $id

        # 依赖
        $fwPkgs = [System.Collections.Generic.SortedSet[string]]::new()
        $thirdPkgs = [System.Collections.Generic.SortedSet[string]]::new()
        $extDeps = [System.Collections.Generic.SortedSet[string]]::new()
        $allRefs = @($xml.Project.ItemGroup | Where-Object { $_ } | ForEach-Object { $_.PackageReference } | Where-Object { $_ })
        foreach ($pr in $allRefs) {
            $inc = $pr.Include
            if (-not $inc) { continue }
            if ($inc -like 'TKWF.Ext.*') { continue }
            if ($inc -like 'TKWF.*') { $fwPkgs.Add($inc) | Out-Null }
            else { $thirdPkgs.Add($inc) | Out-Null }
        }
        $projRefs = @($xml.Project.ItemGroup | Where-Object { $_ } | ForEach-Object { $_.ProjectReference } | Where-Object { $_ })
        foreach ($pr in $projRefs) {
            $inc = $pr.Include
            if (-not $inc) { continue }
            $leaf = [System.IO.Path]::GetFileNameWithoutExtension($inc)
            if ($leaf -like 'TKWF.Ext.*') {
                $depId = $leaf -replace '^TKWF\.Ext\.', ''
                if ($depId -ne $id) { $extDeps.Add($depId) | Out-Null }
            }
        }

        # tag
        $pkgTags = if ($tagsByPackage.ContainsKey($id)) { $tagsByPackage[$id] } else { @() }
        $released = $null
        $releases = @()
        $status = 'active'
        if ($pkgTags.Count -gt 0) {
            $latest = $pkgTags[0]
            $d = (git for-each-ref "refs/tags/$($latest.tag)" --format='%(creatordate:short)').Trim()
            $nugetVal = if ($CheckNuget) { Test-NugetVersion $pkgId $latest.version } else { 'unknown' }
            $released = [ordered]@{ version = $latest.version; tag = $latest.tag; date = $d; nuget = $nugetVal }
            # head
            $ahead = 0
            try { $ahead = [int]((git rev-list --count "$($latest.tag)..HEAD" -- $dir) | Out-String).Trim() } catch { }
            $headDate = (git log -1 --format=%cs -- $dir).Trim()
            $headVer = if ($ahead -gt 0) { "$($latest.version)-preview.$ahead" } else { $latest.version }
            $head = [ordered]@{ version = $headVer; aheadOfLatestTag = $ahead; date = $headDate }
            # releases（最新 N）
            $take = [Math]::Min($MaxReleases, $pkgTags.Count)
            $list = [System.Collections.Generic.List[object]]::new()
            for ($i = 0; $i -lt $take; $i++) {
                $tg = $pkgTags[$i]
                $td = (git for-each-ref "refs/tags/$($tg.tag)" --format='%(creatordate:short)').Trim()
                $fb = if ($i -eq 0) { Get-FwBaselineForTag $tg.tag } else { $null }
                $list.Add([ordered]@{ version = $tg.version; tag = $tg.tag; date = $td; frameworkBaseline = $fb; breaking = $false; adaptation = [ordered]@{ required = 'unknown'; axes = @(); doc = $null; summary = $null } })
            }
            $releases = @($list)
        }
        else {
            $status = 'preview'
            $untagged.Add($id) | Out-Null
            $head = $null
        }

        $scan = if ($SkipScan) { [ordered]@{ initializer = $null; registryName = $null; webExtension = $null; configSections = @(); permissionKeys = @(); entities = @(); endpoints = @() } } else { Invoke-SourceScan $dir }

        $entries.Add([pscustomobject]@{
                kind          = $kind
                role          = $role
                id            = $id
                packageId     = $pkgId
                dir           = $dir
                targetFramework = $tfm
                tagPrefix     = $tagPrefix
                status        = $status
                released      = $released
                head          = $head
                releases      = $releases
                unreleased    = ($pkgTags.Count -eq 0)
                fwPkgs        = @($fwPkgs)
                thirdPkgs     = @($thirdPkgs)
                extDeps       = @($extDeps)
                scan          = $scan
            }) | Out-Null
    }

    # versions.json 独有（退役）
    $retired = [System.Collections.Generic.List[string]]::new()
    foreach ($k in ($versions.Keys | Sort-Object)) {
        if ($csprojIds.ContainsKey($k)) { continue }
        if ($seenIds.ContainsKey($k)) { continue }
        $seenIds[$k] = $true
        $retired.Add($k) | Out-Null
        $v = $versions[$k]
        $pkgId = "TKWF.Ext.$k"
        $rkind = Resolve-Kind $k $pkgId $true
        $entries.Add([pscustomobject]@{
                kind          = $rkind
                role          = (Resolve-Role $rkind $k)
                id            = $k
                packageId     = $pkgId
                dir           = $null
                targetFramework = $null
                tagPrefix     = "$k/v"
                status        = 'retired'
                released      = [ordered]@{ version = $v.version; tag = $v.tag; date = $v.created; nuget = 'unknown' }
                head          = $null
                releases      = @()
                unreleased    = $false
                fwPkgs        = @(); thirdPkgs = @(); extDeps = @()
                scan          = [ordered]@{ initializer = $null; registryName = $null; webExtension = $null; configSections = @(); permissionKeys = @(); entities = @(); endpoints = @() }
            }) | Out-Null
    }

    # ---------- 读取 manifest ----------
    $manifests = @{}
    foreach ($e in $entries) {
        if (-not $e.dir) { continue }
        $mp = Join-Path $e.dir 'extension.manifest.json'
        if (Test-Path $mp) {
            try {
                $mj = Get-Content -Raw $mp | ConvertFrom-Json
                if ($mj.id -and $mj.id -ne $e.id) { Add-Err 'MAN001' "manifest id($($mj.id)) 与目录($($e.id))不一致" (Rel $repo $mp) }
                if ($mj.kind -and $mj.kind -ne $e.kind) { Add-Err 'MAN004' "manifest kind($($mj.kind)) 与派生 kind($($e.kind))不一致" (Rel $repo $mp) }
                $manifests[$e.id] = $mj
            }
            catch { Add-Err 'MAN002' "manifest 解析失败: $($_.Exception.Message)" (Rel $repo $mp) }
        }
    }

    # ---------- 构建 index / detail ----------
    function NormTitle($t) {
        if ($null -eq $t) { return $null }
        if ($t -is [string]) { return $t }
        if ($t.zh) { return $t.zh }
        if ($t.en) { return $t.en }
        return $null
    }

    # 强制"语义为数组"的字段为数组（PowerShell if/管道表达式会把单元素数组降级为标量）
    $script:ArrayKeys = @('categories', 'keywords', 'chooseWhen', 'notFor', 'alternatives', 'capabilities', 'packages', 'surface', 'entryPoints', 'axes', 'configSections', 'permissionKeys', 'entities', 'endpoints', 'releases', 'notes', 'adr', 'externalServices')
    function Fix-Arrays($obj) {
        if ($obj -is [System.Collections.IDictionary]) {
            $out = [ordered]@{}
            foreach ($k in $obj.Keys) {
                $v = $obj[$k]
                if ($script:ArrayKeys -contains $k) { if ($null -eq $v) { $v = @() } elseif (-not ($v -is [System.Array])) { $v = @($v) } }
                $out[$k] = Fix-Arrays $v
            }
            return $out
        }
        elseif ($obj -is [System.Collections.IEnumerable] -and $obj -isnot [string]) {
            $arr = @($obj | ForEach-Object { Fix-Arrays $_ }); return ,$arr
        }
        else { return $obj }
    }

    $indexEntries = [System.Collections.Generic.List[object]]::new()
    $details = @{}
    $counts = [ordered]@{ total = 0; csproj = 0; main = 0; abstractions = 0; platform = 0; tool = 0; retired = 0; untagged = 0 }

    foreach ($e in ($entries | Sort-Object id)) {
        $mf = $manifests[$e.id]
        $isMain = ($e.kind -eq 'main')
        $status = if ($mf -and $mf.status) { $mf.status } else { $e.status }
        $maturity = if ($mf -and $mf.maturity) { $mf.maturity } else { $null }
        $title = if ($mf) { NormTitle $mf.title } else { $e.id }
        $summary = if ($mf -and $mf.summary) { $mf.summary } else { $null }
        $categories = if ($mf -and $mf.categories) { @($mf.categories) } else { @() }

        $counts.total++
        if ($e.status -eq 'retired') { $counts.retired++ }
        else {
            switch ($e.kind) {
                'main' { $counts.main++ }
                'abstractions' { $counts.abstractions++ }
                'platform' { $counts.platform++ }
                'tool' { $counts.tool++ }
            }
        }
        if ($e.unreleased) { $counts.untagged++ }
        if ($e.dir) { $counts.csproj++ }

        # 适配合并（manifest.adaptations + front matter）
        $latestAdapt = $null
        if ($e.releases.Count -gt 0) {
            $rel = $e.releases[0]
            $relVer = $rel.version
            $adapt = $null
            if ($adaptIndex.ContainsKey($e.id)) {
                foreach ($a in $adaptIndex[$e.id]) {
                    if (@($a.versions) -contains $relVer) {
                        $st = $a.status
                        $req = ($st -eq 'required') -or ($a.breaking)
                        $adapt = [ordered]@{ required = $(if ($st -eq 'unknown') { 'unknown' } else { $req }); breaking = $a.breaking; axes = @($a.axes); doc = $a.doc }
                    }
                }
            }
            if (-not $adapt -and $mf -and $mf.adaptations) {
                foreach ($a in $mf.adaptations) {
                    if ($a.version -eq $relVer) {
                        $adapt = [ordered]@{ required = $(if ($a.required -ne $null) { $a.required } else { 'unknown' }); breaking = [bool]$a.breaking; axes = @($a.axes); doc = $a.doc }
                    }
                }
            }
            if (-not $adapt) { $adapt = [ordered]@{ required = 'unknown'; breaking = $false; axes = @(); doc = $null } }
            $latestAdapt = [ordered]@{ required = $adapt.required; breaking = $adapt.breaking; axes = @($adapt.axes) }
            # 回填 release 的 adaptation 字段
            $rel.adaptation = [ordered]@{ required = $adapt.required; axes = @($adapt.axes); doc = $adapt.doc; summary = $null }
            $rel.breaking = [bool]$adapt.breaking
        }

        $detailPath = "extensions/$($e.id).json"

        # index entry
        $idxSummary = $null
        if ($isMain -and $summary) { $idxSummary = if ($summary.Length -gt 60) { $summary.Substring(0, 60) } else { $summary } }
        $idx = [ordered]@{}
        if ($e.kind -eq 'main') {
            $idx = [ordered]@{
                id      = $e.id
                packageId = $e.packageId
                kind    = $e.kind
                status  = $status
                title   = $title
                detail  = $detailPath
            }
            if ($e.role) { $idx['assemblyRole'] = $e.role }
            if ($maturity) { $idx['maturity'] = $maturity }
            if ($idxSummary) { $idx['summary'] = $idxSummary }
            if ($categories.Count -gt 0) { $idx['categories'] = $categories }
            if ($e.released) { $idx['released'] = [ordered]@{ version = $e.released.version } }
            # head / latestAdaptation 下沉 detail（R1 C2：实测超 32KB 时按方案下沉"四字段"）；llms.txt 另含关键词
        }
        else {
            # 非主包 stub（控体积）：仅 id/packageId/kind/status/released.version/detail
            $idx = [ordered]@{
                id        = $e.id
                packageId = $e.packageId
                kind      = $e.kind
                status    = $e.status
                detail    = $detailPath
            }
            if ($e.released) { $idx['released'] = [ordered]@{ version = $e.released.version } }
        }
        # 重新排序（主包完整字段 / 非主包 stub）
        $ordered = [ordered]@{}
        foreach ($kk in @('id', 'packageId', 'kind', 'assemblyRole', 'status', 'maturity', 'title', 'summary', 'categories', 'released', 'head', 'latestAdaptation', 'detail')) {
            if ($idx.Contains($kk)) { $ordered[$kk] = $idx[$kk] }
        }
        $indexEntries.Add((Fix-Arrays $ordered)) | Out-Null

        # detail
        if ($e.kind -eq 'main' -or $mf) {
            $d = [ordered]@{
                schemaVersion = $SchemaVersion
                id            = $e.id
                packageId     = $e.packageId
                kind          = $e.kind
                status        = $status
                title         = if ($mf) { $mf.title } else { $e.id }
                summary       = $summary
                integration   = [ordered]@{
                    form           = if ($mf -and $mf.integration -and $mf.integration.form) { $mf.integration.form } else { 'self-contained' }
                    packages       = if ($mf -and $mf.integration -and $mf.integration.packages) { @($mf.integration.packages) } else { @($e.packageId) }
                    initializer    = $e.scan.initializer
                    registryName   = $e.scan.registryName
                    webExtension   = $e.scan.webExtension
                    configSections = @($e.scan.configSections)
                    permissionKeys = @($e.scan.permissionKeys)
                    entities       = @($e.scan.entities)
                    endpoints      = @($e.scan.endpoints)
                    ui             = if ($mf -and $mf.integration) { $mf.integration.ui } else { $null }
                }
                dependencies  = [ordered]@{
                    framework  = [ordered]@{ baseline = $fwBaseline; packages = @($e.fwPkgs) }
                    extensions = @($e.extDeps | ForEach-Object { [ordered]@{ id = $_ } })
                    thirdParty = @($e.thirdPkgs)
                }
                docs          = [ordered]@{
                    readme = if ($e.dir -and (Test-Path (Join-Path $e.dir 'README.md'))) { (Rel $repo (Join-Path $e.dir 'README.md')) } else { $null }
                    guide  = if ($mf -and $mf.docs -and $mf.docs.guide) { $mf.docs.guide } else { $null }
                    adr    = @()
                }
                released      = $e.released
                head          = $e.head
                releases      = @($e.releases)
                latestAdaptation = $latestAdapt
                notes         = if ($mf -and $mf.notes) { @($mf.notes) } else { @() }
            }
            if ($e.role) { $d['assemblyRole'] = $e.role }
            if ($maturity) { $d['maturity'] = $maturity }
            if ($categories.Count -gt 0) { $d['categories'] = $categories }
            if ($mf) {
                if ($mf.keywords) { $d['keywords'] = @($mf.keywords) }
                if ($mf.summaryEn) { $d['summaryEn'] = $mf.summaryEn }
                if ($mf.chooseWhen) { $d['chooseWhen'] = @($mf.chooseWhen) }
                if ($mf.notFor) { $d['notFor'] = @($mf.notFor) }
                if ($mf.alternatives) { $d['alternatives'] = @($mf.alternatives) }
                if ($mf.capabilities) { $d['capabilities'] = @($mf.capabilities) }
                if ($mf.cost) { $d['cost'] = $mf.cost }
            }
            $details["extensions/$($e.id).json"] = (Fix-Arrays $d)
        }
        else {
            $stub = [ordered]@{
                schemaVersion = $SchemaVersion
                id            = $e.id
                packageId     = $e.packageId
                kind          = $e.kind
                status        = $status
                title         = $e.id
                summary       = $summary
                integration   = [ordered]@{ form = 'meta'; packages = @($e.packageId) }
                dependencies  = [ordered]@{ framework = [ordered]@{ baseline = $fwBaseline; packages = @($e.fwPkgs) }; extensions = @($e.extDeps | ForEach-Object { [ordered]@{ id = $_ } }); thirdParty = @($e.thirdPkgs) }
                released      = $e.released
            }
            $details["extensions/$($e.id).json"] = (Fix-Arrays $stub)
        }

        if ($isMain -and $status -ne 'retired' -and -not $mf) { Add-Warn 'MAN003' "主包缺 manifest（basic）: $($e.id)" "extensions/$($e.id).json" }
    }

    # ---------- 输出 index ----------
    $index = [ordered]@{
        schemaVersion  = $SchemaVersion
        catalogVersion = "$today.1"
        generatedAt    = $nowIso
        source         = [ordered]@{ repo = 'LoongBa/TKWF.Extensions'; ref = $gitRef; commit = $gitCommit }
        framework      = [ordered]@{ baseline = $fwBaseline; cpmRaw = $cpmRaw; tag = $null; tagNote = '本仓不含框架源码/框架 tag；框架 tag 由 framework 仓权威，本仓只记 CPM 基线' }
        counts         = $counts
        extensions     = @($indexEntries)
    }

    # ---------- llms.txt ----------
    $llms = [System.Text.StringBuilder]::new()
    [void]$llms.AppendLine("# TKWF.Extensions Catalog (llms.txt)")
    [void]$llms.AppendLine("")
    [void]$llms.AppendLine("generatedAt: $nowIso | commit: $gitCommit | framework: $fwBaseline")
    [void]$llms.AppendLine("总共 $($counts.total) 条（main $($counts.main) / abstractions $($counts.abstractions) / platform $($counts.platform) / tool $($counts.tool) / retired $($counts.retired)）；详情见 extensions/{id}.json")
    [void]$llms.AppendLine("")
    foreach ($ie in ($indexEntries | Where-Object { $_.kind -eq 'main' -and $_.status -ne 'retired' })) {
        $mf = $manifests[$ie.id]
        $kw = if ($mf -and $mf.keywords) { (@($mf.keywords) | Select-Object -First 5) -join ', ' } else { '' }
        $ver = if ($ie.released) { $ie.released.version } else { 'unreleased' }
        [void]$llms.AppendLine("- $($ie.id) [$($ie.status)/$ver] $($ie.title) — $($mf.summary)")
        if ($kw) { [void]$llms.AppendLine("  keywords: $kw") }
        [void]$llms.AppendLine("  detail: $($ie.detail)")
    }

    # ---------- index.md ----------
    $md = [System.Text.StringBuilder]::new()
    [void]$md.AppendLine("# 扩展目录（catalog v1）")
    [void]$md.AppendLine("")
    [void]$md.AppendLine("> 自动生成（build/gen-catalog.ps1）；commit ``$($gitCommit.Substring(0,7))`` · framework ``$fwBaseline``。手工编辑会被 -Check 门禁覆盖。")
    [void]$md.AppendLine("")
    [void]$md.AppendLine("| 扩展 | kind | 状态 | 版本 | 说明 |")
    [void]$md.AppendLine("|------|------|------|------|------|")
    foreach ($ie in ($indexEntries | Where-Object { $_.status -ne 'retired' })) {
        $mf = $manifests[$ie.id]
        $s = if ($mf -and $mf.summary) { $mf.summary.Replace('|', '\|') } else { '' }
        $v = if ($ie.released) { $ie.released.version } else { '—' }
        [void]$md.AppendLine("| $($ie.id) | $($ie.kind) | $($ie.status) | $v | $s |")
    }

    # ---------- 写出 ----------
    $targetDir = if ($Check) { Join-Path ([System.IO.Path]::GetTempPath()) ("tkwf-catalog-" + [guid]::NewGuid().ToString('N')) } else { $OutDir }
    $extDir = Join-Path $targetDir 'extensions'
    New-Item -ItemType Directory -Force -Path $extDir | Out-Null

    $indexJson = ($index | ConvertTo-Json -Depth 30)
    Write-Utf8NoBom (Join-Path $targetDir 'index.json') $indexJson
    foreach ($kv in $details.GetEnumerator()) {
        $p = Join-Path $targetDir ($kv.Key -replace '/', [System.IO.Path]::DirectorySeparatorChar)
        New-Item -ItemType Directory -Force -Path (Split-Path $p -Parent) | Out-Null
        Write-Utf8NoBom $p ($kv.Value | ConvertTo-Json -Depth 30)
    }
    Write-Utf8NoBom (Join-Path $targetDir 'llms.txt') $llms.ToString()
    Write-Utf8NoBom (Join-Path $targetDir 'index.md') $md.ToString()

    # schema 随生成复制（源在 catalog/v1；同目录时跳过自身）
    $srcSchemaDir = Join-Path $repo 'catalog/v1'
    $sameDir = ([System.IO.Path]::GetFullPath($targetDir).TrimEnd('\', '/') -eq [System.IO.Path]::GetFullPath($srcSchemaDir).TrimEnd('\', '/'))
    if (-not $sameDir) {
        foreach ($sn in @('schema.json', 'manifest.schema.json', 'extension.schema.json')) {
            $srcS = Join-Path $srcSchemaDir $sn
            if (Test-Path $srcS) { Copy-Item $srcS (Join-Path $targetDir $sn) -Force }
        }
    }

    # ---------- index 字节预算 ----------
    $indexBytes = (Get-Item (Join-Path $targetDir 'index.json')).Length
    if ($indexBytes -gt $IndexByteHardMax) { Add-Err 'SIZE001' "index.json $indexBytes 字节 > 硬上限 $IndexByteHardMax" 'catalog/v1/index.json' }
    elseif ($indexBytes -gt $IndexByteBudget) { Add-Warn 'SIZE002' "index.json $indexBytes 字节 > 预算 $IndexByteBudget" 'catalog/v1/index.json' }

    # ---------- 双向差集校验（RC1） ----------
    # versions−csproj 须归 retired；csproj−versions 须归 untagged（均已在上面处理，这里校验数量）
    $versionsOnly = @($versions.Keys | Where-Object { -not $csprojIds.ContainsKey($_) })
    foreach ($v in $versionsOnly) { if (-not $retired.Contains($v)) { Add-Err 'SET001' "versions.json 独有包未归 retired: $v" 'docs/versions.json' } }

    # ---------- -Check 比对 ----------
    if ($Check) {
        $diffs = [System.Collections.Generic.List[string]]::new()
        $volatileKeys = @('generatedAt', 'catalogVersion', 'source', 'head')  # git-派生易变字段：不参与漂移比对（提交后 HEAD 必前进）
        function Normalize-Obj($obj, $path) {
            if ($obj -is [System.Collections.IDictionary]) {
                $o = [ordered]@{}
                foreach ($k in ($obj.Keys | Sort-Object)) {
                    if ($volatileKeys -contains $k) { continue }
                    $o[$k] = Normalize-Obj $obj[$k] "$path/$k"
                }
                return $o
            }
            elseif ($obj -is [System.Management.Automation.PSCustomObject]) {
                $o = [ordered]@{}
                foreach ($k in ($obj.PSObject.Properties.Name | Sort-Object)) {
                    if ($volatileKeys -contains $k) { continue }
                    $o[$k] = Normalize-Obj $obj.PSObject.Properties[$k].Value "$path/$k"
                }
                return $o
            }
            elseif ($obj -is [System.Collections.IEnumerable] -and $obj -isnot [string]) {
                return @($obj | ForEach-Object { Normalize-Obj $_ $path })
            }
            else { return $obj }
        }
        $newIdx = Get-Content -Raw (Join-Path $targetDir 'index.json') | ConvertFrom-Json
        $oldIdxPath = Join-Path $OutDir 'index.json'
        if (-not (Test-Path $oldIdxPath)) { $diffs.Add('index.json 不存在（首次生成请先运行不带 -Check）') }
        else {
            $oldIdx = Get-Content -Raw $oldIdxPath | ConvertFrom-Json
            $a = (Normalize-Obj $newIdx '' | ConvertTo-Json -Depth 30 -Compress)
            $b = (Normalize-Obj $oldIdx '' | ConvertTo-Json -Depth 30 -Compress)
            if ($a -ne $b) { $diffs.Add('index.json 内容漂移') }
            # 逐 detail 比对
            $oldExtDir = Join-Path $OutDir 'extensions'
            foreach ($kv in $details.GetEnumerator()) {
                $relp = $kv.Key
                $oldp = Join-Path $OutDir ($relp -replace '/', [System.IO.Path]::DirectorySeparatorChar)
                if (-not (Test-Path $oldp)) { $diffs.Add("$relp 缺失"); continue }
                $oj = Get-Content -Raw $oldp | ConvertFrom-Json
                $x = (Normalize-Obj $kv.Value '' | ConvertTo-Json -Depth 30 -Compress)
                $y = (Normalize-Obj $oj '' | ConvertTo-Json -Depth 30 -Compress)
                if ($x -ne $y) { $diffs.Add("$relp 内容漂移") }
            }
            if (Test-Path $oldExtDir) {
                $oldFiles = Get-ChildItem $oldExtDir -Filter *.json | ForEach-Object { "extensions/$($_.Name)" }
                foreach ($of in $oldFiles) { if (-not $details.ContainsKey($of)) { $diffs.Add("$of 为陈旧文件（应删除）") } }
            }
            # llms/index.md 比对
            foreach ($f in @('llms.txt', 'index.md')) {
                $np = Join-Path $targetDir $f; $op = Join-Path $OutDir $f
                if (-not (Test-Path $op)) { $diffs.Add("$f 缺失"); continue }
                $nt = (Get-Content -Raw $np)
                $ot = (Get-Content -Raw $op)
                # 忽略生成时间/commit 行
                $nt2 = ($nt -split "`n" | Where-Object { $_ -notmatch 'generatedAt|commit `' -and $_ -notmatch '自动生成' })
                $ot2 = ($ot -split "`n" | Where-Object { $_ -notmatch 'generatedAt|commit `' -and $_ -notmatch '自动生成' })
                if (($nt2 -join "`n") -ne ($ot2 -join "`n")) { $diffs.Add("$f 内容漂移") }
            }
        }
        Remove-Item -Recurse -Force $targetDir -ErrorAction SilentlyContinue
        Write-Host ""
        Write-Host "=== gen-catalog -Check ===" -ForegroundColor Cyan
        Write-Host "warnings: $($script:Warnings.Count); errors: $($script:Errors.Count); diffs: $($diffs.Count)"
        foreach ($w in $script:Warnings) { Write-Host "  [WARN $($w.code)] $($w.msg) ($($w.where))" -ForegroundColor Yellow }
        foreach ($e in $script:Errors) { Write-Host "  [ERR  $($e.code)] $($e.msg) ($($e.where))" -ForegroundColor Red }
        foreach ($d in $diffs) { Write-Host "  [DIFF] $d" -ForegroundColor Magenta }
        if ($script:Errors.Count -gt 0) { exit 1 }
        if ($diffs.Count -gt 0) { exit 2 }
        Write-Host "OK：目录与生成一致" -ForegroundColor Green
        exit 0
    }

    Write-Host ""
    Write-Host "=== gen-catalog ===" -ForegroundColor Cyan
    Write-Host "输出: $targetDir"
    Write-Host "条目: total=$($counts.total) (main=$($counts.main) abstractions=$($counts.abstractions) platform=$($counts.platform) tool=$($counts.tool) retired=$($counts.retired) untagged=$($counts.untagged))"
    Write-Host "index 字节: $indexBytes (预算 $IndexByteBudget / 硬上限 $IndexByteHardMax)"
    Write-Host "warnings: $($script:Warnings.Count); errors: $($script:Errors.Count)"
    foreach ($w in $script:Warnings) { Write-Host "  [WARN $($w.code)] $($w.msg) ($($w.where))" -ForegroundColor Yellow }
    foreach ($e in $script:Errors) { Write-Host "  [ERR  $($e.code)] $($e.msg) ($($e.where))" -ForegroundColor Red }
    if ($script:Errors.Count -gt 0) { exit 1 }
}
finally {
    Pop-Location
}
