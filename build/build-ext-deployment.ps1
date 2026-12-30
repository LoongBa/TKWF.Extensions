<#
.SYNOPSIS
  扩展仓库（_TKWF.Extensions）全量部署脚本——扩展专属 refs（%TKWFDeployPath%\build\extensions\refs\）一致性收口。

.DESCRIPTION
  2026-12-30 部署 refs 隔离（框架转达 v4.10.242 / BD-004 口径）：
    - 扩展产物只落 %TKWFDeployPath%\build\extensions\refs\（消费方 DLL 模式引用源）与本仓库源码树 build\refs\；
    - **绝不写入** %TKWFDeployPath%\build\refs\（框架单版本 refs 由框架 build-deployment.ps1 独占维护）；
    - 本仓库 build\refs\ 保留为源码树引用源（EduPlatform/XiaoShuTong 经 $(TKWExtRoot)build\refs 引用）及框架
      build-deployment.ps1 第 1b 步的扩展源；_PushToRefs 构建后双写这两个扩展 refs 目录。

  扩展 DLL 日常由各项目 _PushToRefs（Directory.Build.props）构建后自动推送，无需脚本介入。
  本脚本解决 _PushToRefs 覆盖不到的三类收口问题：
    1. 残留：项目已删除/重命名 → refs 中孤儿 DLL 永不被覆盖
    2. 一致性：多次零散构建后 refs 混入不同批次（时间戳聚类报告，供人眼判断）
    3. 首装/初始化：refs 为空时（新机器/新部署包）需要一次性初始化

  幂等：-Cleanup 清空扩展专属 refs 目录内全部 DLL/XML（含旧 104 混入残留）；独立构建模式只清扩展前缀 DLL/XML；
  正常收口只处理扩展前缀产物；**绝不写入/修改框架 build\refs**（脚本收尾只读回证框架 refs 无扩展产物）。
  默认不自动构建（-Cleanup 触发构建时自动带出）。

.PARAMETER Cleanup
  清空扩展 refs 中全部 DLL/XML（含旧 104 混入残留；独立模式仅扩展前缀）→ 重新构建 slnx（_PushToRefs 推送全量）→ 孤儿清理。
  推荐在扩展发布后/定期一致性收口使用。与 -SkipBuild 互斥。

.PARAMETER Ext
  单扩展快速模式：仅构建指定扩展项目（-c Release）触发 _PushToRefs 推送，不清理不校验。
  与 -Cleanup 互斥（单扩展无"清理全量"语义）。支持逗号分隔多扩展。

.PARAMETER SkipBuild
  跳过构建：仅执行孤儿清理 + 校验/报告（refs 已最新时用，默认 false）。
  不跳过构建时默认执行 dotnet build TKWF.Extensions.slnx -c Release。

.PARAMETER Config
  构建配置。默认 Release。注：DLL 模式 HintPath 不依赖配置，但 _PushToRefs 推送 Debug 产物
  会与 Release 混批，故仅 Debug 联调场景使用。

.PARAMETER NoCleanOrphans
  默认清理孤儿；本开关跳过孤儿删除（仅报告）。配合 CI/只读场景。

.PARAMETER Zip
  分发模式：完成后将扩展 refs 压缩为 TKWF.Extensions-<版本>.zip（置于部署根父目录；独立构建模式落仓库根目录）。
  仅打包扩展前缀 DLL 及轻量说明（不打包框架 refs——框架侧 -Zip 才打包全量）。

.EXAMPLE
  .\build\build-ext-deployment.ps1
  # 构建 slnx Release → _PushToRefs 推送扩展 refs → 孤儿清理 → 报告批次聚类

.EXAMPLE
  .\build\build-ext-deployment.ps1 -Cleanup
  # 清空扩展 refs → 重建 slnx → 全量推送 → 孤儿清理（一致性收口，对偶框架 -Cleanup）

.EXAMPLE
  .\build\build-ext-deployment.ps1 -Ext WeChatOperations
  # 单扩展快速重推（连带 ProjectReference 依赖链构建）

.EXAMPLE
  .\build\build-ext-deployment.ps1 -SkipBuild -NoCleanOrphans
  # 只读巡检：构建跳过 + 孤儿只报不删

.EXAMPLE
  .\build\build-ext-deployment.ps1 -Cleanup -Zip
  # 一致性收口 + 分发压缩
#>

param(
  [switch]$Cleanup,
  [string]$Ext = "",
  [switch]$SkipBuild,
  [string]$Config = "Release",
  [switch]$NoCleanOrphans,
  [switch]$Zip
)

$ErrorActionPreference = 'Stop'

# ── 参数互斥校验（对齐框架脚本风格）─────────────────────────
if ($Cleanup -and $SkipBuild) {
  Write-Host "[ERR] -Cleanup 与 -SkipBuild 互斥：清空 refs 后必须重建" -ForegroundColor Red
  exit 1
}
if ($Cleanup -and $Ext) {
  Write-Host "[ERR] -Cleanup 与 -Ext 互斥：单扩展模式不做全量清理" -ForegroundColor Red
  exit 1
}

# ── 路径定位 ──────────────────────────────────────────────────
$ScriptDir         = Split-Path -Parent $MyInvocation.MyCommand.Path   # build\
$ExtRepoRoot       = Split-Path $ScriptDir -Parent                     # _TKWF.Extensions
$SlnPath           = Join-Path $ExtRepoRoot "TKWF.Extensions.slnx"

# 部署根：环境变量 TKWFDeployPath 优先（对齐 Directory.Build.props 语义）；未设置时独立构建模式落本仓库 build\refs
$DeployRoot = if ($env:TKWFDeployPath) { $env:TKWFDeployPath.TrimEnd('\') } else { $null }
# 本仓库源码树 refs（_PushToRefs 双写副本，EduPlatform/XiaoShuTong 引用源 + 框架 build-deployment 第 1b 步源）
$RepoRefsDir = Join-Path $ExtRepoRoot "build\refs"
# 扩展专属 refs（唯一收口目标；绝不指向框架 build\refs）
$ExtRefsDir = if ($DeployRoot) { Join-Path $DeployRoot "build\extensions\refs" } else { $RepoRefsDir }
$FrameworkRefsDir = if ($DeployRoot) { Join-Path $DeployRoot "build\refs" } else { $null }
# 合法 -LinkRefs 形态（扩展 refs 是指向本仓库 build\refs 的 junction/链接）标志：此时清理也须按扩展前缀限定
$ExtRefsIsRepoLink = $false

if ($DeployRoot) {
  if (-not (Test-Path (Join-Path $DeployRoot "build"))) {
    Write-Host "[ERR] 部署根 build 目录不存在：$(Join-Path $DeployRoot 'build')`n      请先运行框架侧 ..\_TKWF\build\build-deployment.ps1 生成部署包（或设置 TKWFDeployPath）" -ForegroundColor Red
    exit 1
  }
  if (-not (Test-Path -LiteralPath $ExtRefsDir)) {
    New-Item -ItemType Directory -Path $ExtRefsDir -Force | Out-Null
    Write-Host "[INFO] 已创建扩展 refs 目录：$ExtRefsDir" -ForegroundColor Yellow
  }
  # 防旧 junction/链接击穿隔离：扩展 refs 若为 reparse point，仅允许指向本仓库源码树 build\refs（框架 -LinkRefs 合法形态）；
  # 指向框架 build\refs 或任何其它目标一律 fail-loud（否则 -Cleanup/_PushToRefs 会透写框架 refs）。
  $extRefsItem = Get-Item -LiteralPath $ExtRefsDir -Force
  if (($extRefsItem.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0) {
    $repoFull = [IO.Path]::GetFullPath($RepoRefsDir).TrimEnd('\')
    $targets = @($extRefsItem.Target | ForEach-Object { [IO.Path]::GetFullPath($_).TrimEnd('\') })
    $unsafeTargets = @($targets | Where-Object { $_ -ine $repoFull })
    if ($targets.Count -eq 0 -or $unsafeTargets.Count -gt 0) {
      Write-Host "[ERR] 隔离失守：$ExtRefsDir 是 reparse point，目标非本仓库 build\refs（$(($targets | ForEach-Object { $_ }) -join ', ')）。" -ForegroundColor Red
      Write-Host "      若其指向框架 build\refs，请先删除该 junction/链接并重跑框架部署（-LinkRefs 合法目标为本仓库 build\refs）。" -ForegroundColor Red
      exit 1
    }
    Write-Host "[INFO] $ExtRefsDir 为指向本仓库 build\refs 的链接（合法 -LinkRefs 形态），继续（不会写框架 build\refs）" -ForegroundColor Yellow
    $ExtRefsIsRepoLink = $true
  }
}

# ── 文件锁重试（对齐框架 V4.10.68 加固：DLL 可能被 VBCSCompiler/MSBuild 节点驻留锁定）──
function Remove-FilesWithRetry([string[]]$Files, [string]$Label) {
  for ($attempt = 1; $attempt -le 3; $attempt++) {
    try {
      foreach ($f in $Files) { Remove-Item -LiteralPath $f -Force -ErrorAction Stop }
      return
    } catch {
      if ($attempt -lt 3) {
        Write-Host "      → ${Label} 被占用（尝试 $attempt/3），2s 后重试..." -ForegroundColor Yellow
        Start-Sleep -Seconds 2
      }
    }
  }
  Write-Host "[ERR] ${Label} 清理失败：文件被持续占用（3 次重试后仍失败）" -ForegroundColor Red
  Write-Host "      可能持有者：VBCSCompiler / MSBuild 节点——请先 'dotnet build-server shutdown' 后重试。" -ForegroundColor Yellow
  exit 1
}

# ── 孤儿判定：扩展 refs 扩展 DLL vs 全仓库 csproj 合法产出名 ─────────
# 以 refs 现有扩展前缀 DLL 为基准，比对仓库内所有 csproj（_Framework + _Tests）的
# BaseName（= 程序集名，无 AssemblyName 覆盖）。项目已删除/重命名 → csproj 不存在 → 判孤儿。
# 排除 Federation.Template（{Namespace}/{Platform} 占位符，故意不可编译、不在 slnx）。
function Get-OrphanDlls {
  $legal = @{}
  Get-ChildItem (Join-Path $ExtRepoRoot "_Framework"), (Join-Path $ExtRepoRoot "_Tests") -Filter *.csproj -Recurse -Depth 1 -ErrorAction SilentlyContinue |
    Where-Object { $_.FullName -notmatch 'Federation\.Template' } |
    ForEach-Object { $legal[$_.BaseName] = $true }
  # ⚠️ 变量命名纪律：函数内 foreach 循环变量不得与全局作用域变量重名
  #    （PowerShell 函数不隔离变量——$d 曾与全局 $d 冲突致孤儿误报空条目，已修 2026-10-26）
  $refExt = @(Get-ChildItem $ExtRefsDir -Filter "TKWF.Ext.*.dll" -ErrorAction SilentlyContinue) +
            @(Get-ChildItem $ExtRefsDir -Filter "TKWF.Federation.*.dll" -ErrorAction SilentlyContinue) +
            @(Get-ChildItem $ExtRefsDir -Filter "TKWF.Sms.*.dll" -ErrorAction SilentlyContinue)
  $orphans = @()
  foreach ($refDll in $refExt) {
    if (-not $legal.ContainsKey($refDll.BaseName)) { $orphans += $refDll.FullName }
  }
  return ,$orphans
}

# ── -Cleanup：清空扩展 refs 的 DLL/XML → 重建（对偶框架 -Cleanup）──
if ($Cleanup) {
  Write-Host "[pre] 清空扩展 refs 的 DLL/XML（仅扩展专属目录，不触碰框架 build\refs）..." -ForegroundColor Yellow
  if ($DeployRoot -and -not $ExtRefsIsRepoLink) {
    # 部署根扩展专属真实目录由扩展侧独占：清全部 DLL/XML（含旧脚本 104 混入的框架副本残留）
    $toRemove = @(Get-ChildItem -LiteralPath $ExtRefsDir -File -ErrorAction SilentlyContinue |
                  Where-Object { $_.Extension -in '.dll', '.xml' })
  } else {
    # 独立构建模式 / 合法链接指向源码树 build\refs：仅清扩展前缀，避免误删潜在外来依赖
    $toRemove = @(Get-ChildItem -LiteralPath $ExtRefsDir -File -ErrorAction SilentlyContinue |
                  Where-Object { $_.Extension -in '.dll', '.xml' -and $_.Name -match '^TKWF\.(Ext|Federation|Sms)\.' })
  }
  if ($toRemove.Count -gt 0) {
    Remove-FilesWithRetry ($toRemove | ForEach-Object FullName) "扩展 refs（-Cleanup）"
    Write-Host "      → 已清空 $($toRemove.Count) 个文件" -ForegroundColor Green
  } else {
    Write-Host "      → 扩展 refs 无 DLL/XML，跳过" -ForegroundColor Gray
  }
}

# ── 构建（默认执行，确保 refs 版本一致）──────────────────────
if (-not $SkipBuild) {
  if ($Ext) {
    # 单扩展模式：构建指定扩展项目（ProjectReference 依赖链自动带上；测试项目不构建）
    foreach ($name in ($Ext -split ',') | ForEach-Object { $_.Trim() }) {
      $proj = Get-ChildItem (Join-Path $ExtRepoRoot "_Framework") -Filter "*.csproj" -Recurse -Depth 1 |
        Where-Object { $_.BaseName -eq $name -or $_.BaseName -eq "TKWF.Ext.$name" -or $_.BaseName -eq "TKWF.Federation.$name" -or $_.BaseName -eq "TKWF.Sms.$name" } |
        Select-Object -First 1
      if (-not $proj) {
        Write-Host "[ERR] 未找到扩展项目：$name（_Framework 下无匹配 csproj）" -ForegroundColor Red
        exit 1
      }
      Write-Host "[pre] 构建扩展（$($proj.BaseName)，$Config）..." -ForegroundColor Cyan
      dotnet build $proj.FullName -c $Config --nologo -v q
      if ($LASTEXITCODE -ne 0) {
        Write-Host "[ERR] 扩展构建失败（$($proj.BaseName)），退出码 $LASTEXITCODE" -ForegroundColor Red
        exit 1
      }
    }
  } else {
    Write-Host "[pre] 构建 TKWF.Extensions（$Config，slnx）..." -ForegroundColor Cyan
    dotnet build $SlnPath -c $Config --nologo -v q
    if ($LASTEXITCODE -ne 0) {
      Write-Host "[ERR] 扩展仓库构建失败，退出码 $LASTEXITCODE" -ForegroundColor Red
      exit 1
    }
  }

  # 构建后验证：扩展 refs 扩展 DLL 非空（单扩展模式可能只推 1 个，仅全量/清理模式做空校验）
  if (-not $Ext) {
    $refExtCount = @(Get-ChildItem $ExtRefsDir -Filter "TKWF.Ext.*.dll" -ErrorAction SilentlyContinue).Count +
                   @(Get-ChildItem $ExtRefsDir -Filter "TKWF.Federation.*.dll" -ErrorAction SilentlyContinue).Count +
                   @(Get-ChildItem $ExtRefsDir -Filter "TKWF.Sms.*.dll" -ErrorAction SilentlyContinue).Count
    if ($refExtCount -eq 0) {
      Write-Host "[ERR] 构建完成但扩展 refs 无扩展 DLL——_PushToRefs 未触发或推送目标异常（目标应为 $ExtRefsDir）" -ForegroundColor Red
      exit 1
    }
    Write-Host "      → 构建完成，扩展 refs 已更新（$refExtCount 个 DLL）" -ForegroundColor Green
  }
}

# ── 首装兜底：扩展 refs 为空 → 从本仓库源码树 refs 初始化（仅扩展前缀）──
$refExtCount0 = @(Get-ChildItem $ExtRefsDir -Filter "TKWF.Ext.*.dll" -ErrorAction SilentlyContinue).Count +
                @(Get-ChildItem $ExtRefsDir -Filter "TKWF.Federation.*.dll" -ErrorAction SilentlyContinue).Count +
                @(Get-ChildItem $ExtRefsDir -Filter "TKWF.Sms.*.dll" -ErrorAction SilentlyContinue).Count
if ($refExtCount0 -eq 0 -and (Test-Path $RepoRefsDir) -and ($RepoRefsDir -ne $ExtRefsDir)) {
  $srcExt = @((@(Get-ChildItem $RepoRefsDir -Filter "TKWF.Ext.*.*" -ErrorAction SilentlyContinue) +
             @(Get-ChildItem $RepoRefsDir -Filter "TKWF.Federation.*.*" -ErrorAction SilentlyContinue) +
             @(Get-ChildItem $RepoRefsDir -Filter "TKWF.Sms.*.*" -ErrorAction SilentlyContinue)) |
             Where-Object { $_.Extension -in '.dll', '.xml' })
  if ($srcExt.Count -gt 0) {
    Write-Host "[INFO] 扩展 refs 为空——从本仓库源码树 refs 初始化复制（$($srcExt.Count) 个文件，仅扩展前缀）..." -ForegroundColor Yellow
    Copy-Item ($srcExt | ForEach-Object FullName) $ExtRefsDir -Force
    Write-Host "      → 初始化完成" -ForegroundColor Green
  }
}

# ── 孤儿清理（-Ext 单扩展模式跳过）───────────────────────────
if (-not $Ext) {
  # ⚠️ Get-OrphanDlls 用 return ,$orphans 输出"单对象=数组"，调用处不可再包 @()（嵌套数组）
  #    （2026-10-26 实证：@() 包装致 $_ 为内层数组、GetFileName 返回空 → 空孤儿条目误报）
  $orphans = Get-OrphanDlls
  if ($orphans.Count -gt 0) {
    Write-Host "=== 孤儿清理：扩展 refs 中存在仓库已无对应项目的扩展 DLL ===" -ForegroundColor Cyan
    $orphans | ForEach-Object { Write-Host "  [孤儿] $([System.IO.Path]::GetFileName($_))" -ForegroundColor Yellow }
    if ($NoCleanOrphans) {
      Write-Host "      → -NoCleanOrphans：仅报告不删除" -ForegroundColor Yellow
    } else {
      Write-Host "      → 删除 $($orphans.Count) 个孤儿 DLL..." -ForegroundColor Yellow
      Remove-FilesWithRetry $orphans "孤儿 DLL"
      Write-Host "      → 孤儿已清理" -ForegroundColor Green
    }
  } else {
    Write-Host "[OK] 孤儿检查通过：扩展 refs 扩展 DLL 全部有源" -ForegroundColor Green
  }
}

# ── 一致性报告（时间戳批次聚类，供人眼判断混合批次）──────────
$allExt = @(Get-ChildItem $ExtRefsDir -Filter "TKWF.Ext.*.dll" -ErrorAction SilentlyContinue) +
          @(Get-ChildItem $ExtRefsDir -Filter "TKWF.Federation.*.dll" -ErrorAction SilentlyContinue) +
          @(Get-ChildItem $ExtRefsDir -Filter "TKWF.Sms.*.dll" -ErrorAction SilentlyContinue)
Write-Host "=== 扩展 refs DLL 批次报告（$($allExt.Count) 个，$ExtRefsDir）===" -ForegroundColor Cyan
$allExt | Group-Object { $_.LastWriteTime.ToString("yyyy-MM-dd HH:mm") } |
  Sort-Object Name |
  ForEach-Object { Write-Host ("  {0}  →  {1} 个" -f $_.Name, $_.Count) }

# ── 隔离校验：扩展 refs 仅含扩展前缀 DLL/XML（防旧 104 混入回归；不写框架 build\refs）──
$foreignFiles = @(Get-ChildItem -LiteralPath $ExtRefsDir -File -ErrorAction SilentlyContinue |
                  Where-Object { $_.Extension -in '.dll', '.xml' -and $_.Name -notmatch '^TKWF\.(Ext|Federation|Sms)\.' })
if ($foreignFiles.Count -gt 0) {
  $names = ($foreignFiles | Select-Object -First 10 | ForEach-Object Name) -join ', '
  Write-Host "[WARN] 扩展 refs 存在非扩展前缀 DLL/XML $($foreignFiles.Count) 个（$names）——应只保留扩展产物；框架 refs 由框架组独占维护" -ForegroundColor Yellow
  Write-Host "       如需清理旧混入残留：运行 build\build-ext-deployment.ps1 -Cleanup（仅清扩展专属 refs，不触碰框架 build\refs）" -ForegroundColor Yellow
} else {
  Write-Host "[OK] 扩展 refs 隔离检查通过：仅含扩展前缀 DLL/XML（DLL $($allExt.Count) 个）" -ForegroundColor Green
}

# ── 框架 refs 只读回证（不写/不删，仅验收隔离）：框架 build\refs 不得出现扩展前缀产物 ──
if ($DeployRoot -and (Test-Path -LiteralPath $FrameworkRefsDir)) {
  $leaked = @(Get-ChildItem -LiteralPath $FrameworkRefsDir -File -ErrorAction SilentlyContinue |
              Where-Object { $_.Extension -in '.dll', '.xml' -and $_.Name -match '^TKWF\.(Ext|Federation|Sms)\.' })
  if ($leaked.Count -gt 0) {
    $leakedNames = ($leaked | Select-Object -First 10 | ForEach-Object Name) -join ', '
    Write-Host "[ERR] 隔离失守：框架 build\refs 出现扩展前缀 DLL/XML $($leaked.Count) 个（$leakedNames）" -ForegroundColor Red
    Write-Host "      本脚本不会修改/删除框架 refs；请框架组重建框架 refs 并排查写入方。" -ForegroundColor Red
    exit 1
  } else {
    Write-Host "[OK] 框架 build\refs 只读回证：未发现扩展前缀 DLL/XML（框架单版本 refs 完好）" -ForegroundColor Green
  }
}

# ── refs-manifest.json（DLL 模式已装版本检测唯一可靠源，Catalog 方案 §7.4）──
# 只写扩展 refs（部署根 build\extensions\refs + 本仓库 build\refs）；绝不写框架 build\refs。
# 按目录各自计算 SHA256（避免两目录内容漂移时清单失真）；不用 FileVersion 反推（MinVer tag 后构建自增）。
$manifestTargets = @($ExtRefsDir)
if ($DeployRoot -and (Test-Path -LiteralPath $RepoRefsDir) -and ($RepoRefsDir -ne $ExtRefsDir)) {
  $manifestTargets += $RepoRefsDir
}
try {
  $enc8 = [System.Text.UTF8Encoding]::new($false)
  $manifestSummary = @()
  foreach ($target in $manifestTargets) {
    $targetDlls = @(Get-ChildItem -LiteralPath $target -Filter "TKWF.Ext.*.dll" -ErrorAction SilentlyContinue) +
                  @(Get-ChildItem -LiteralPath $target -Filter "TKWF.Federation.*.dll" -ErrorAction SilentlyContinue) +
                  @(Get-ChildItem -LiteralPath $target -Filter "TKWF.Sms.*.dll" -ErrorAction SilentlyContinue)
    $manifestPkgs = [ordered]@{}
    foreach ($dll in $targetDlls) {
      $base = $dll.BaseName          # 如 TKWF.Ext.Permissions
      $id = $base -replace '^TKWF\.Ext\.', '' -replace '^TKWF\.Federation\.', 'Federation.' -replace '^TKWF\.Sms\.', 'Sms.'
      $tag = $null; $ver = $null
      try {
        $tag = (git -C $ExtRepoRoot describe --tags --match "$id/v*" --abbrev=0 2>$null)
        if (-not $tag) { $tag = (git -C $ExtRepoRoot describe --tags --match "$base/v*" --abbrev=0 2>$null) }
        if ($tag) { $ver = ($tag -replace '^.*/v', '') }
      } catch { }
      $sha = (Get-FileHash -LiteralPath $dll.FullName -Algorithm SHA256).Hash
      $manifestPkgs[$base] = [ordered]@{
        id        = $id
        version   = $ver
        tag       = $tag
        buildTime = $dll.LastWriteTime.ToString('yyyy-MM-ddTHH:mm:ss')
        sha256    = $sha
      }
    }
    $manifest = [ordered]@{
      generatedAt = (Get-Date).ToUniversalTime().ToString('yyyy-MM-ddTHH:mm:ssZ')
      deployRoot  = if ($DeployRoot) { $DeployRoot } else { $ExtRepoRoot }
      count       = $targetDlls.Count
      note        = 'DLL 模式已装版本检测（Catalog）；version 取最新 git tag，不用 FileVersion 反推'
      packages    = $manifestPkgs
    }
    $json = $manifest | ConvertTo-Json -Depth 8
    [System.IO.File]::WriteAllText((Join-Path $target 'refs-manifest.json'), $json, $enc8)
    $manifestSummary += "$target（$($targetDlls.Count) 个）"
  }
  Write-Host "=== refs-manifest.json 已生成（按目录各自计算）：$($manifestSummary -join '; ') ===" -ForegroundColor Green
} catch {
  Write-Host "[WARN] refs-manifest.json 生成失败：$($_.Exception.Message)" -ForegroundColor Yellow
}

# ── -Zip 分发（仅扩展前缀 + 轻量说明，不打包框架 refs）──────
if ($Zip) {
  if ($Ext) {
    Write-Host "[WARN] -Zip 与 -Ext 同时使用：单扩展模式不打包（Zip 面向全量分发）" -ForegroundColor Yellow
  } else {
    $ver = git -C $ExtRepoRoot describe --tags --match '*/v*' --abbrev=0 2>$null
    if (-not $ver) { $ver = git -C $ExtRepoRoot describe --tags --abbrev=0 2>$null }
    if (-not $ver) { $ver = "dev" }
    $zipName = "TKWF.Extensions-$($ver.TrimStart('v'))-refs.zip"
    $zipParent = if ($DeployRoot) { Split-Path $DeployRoot -Parent } else { $ExtRepoRoot }
    $zipPath = Join-Path $zipParent $zipName
    Write-Host "[6/4] 分发压缩（仅扩展 DLL）..." -ForegroundColor Cyan
    Remove-Item $zipPath -ErrorAction Ignore
    # 压缩：扩展前缀 DLL + 简单说明（zip 内平铺，避免目录结构噪音）
    $tmpDir = Join-Path $env:TEMP ("ext-deploy-" + [guid]::NewGuid().ToString("N"))
    New-Item -ItemType Directory -Path $tmpDir -Force | Out-Null
    try {
      Copy-Item ($allExt | ForEach-Object FullName) $tmpDir -Force
      Set-Content -Path (Join-Path $tmpDir "README.txt") -Value (
        "TKWF.Extensions refs 部署包（仅扩展前缀 DLL，框架 DLL 由 ..\_TKWF\build\build-deployment.ps1 提供）`r`n" +
        "生成时间: $(Get-Date -Format 'yyyy-MM-dd HH:mm')`r`n" +
        "来源版本: $ver`r`n" +
        "DLL 数量: $($allExt.Count)") -Encoding UTF8
      Compress-Archive -Path (Join-Path $tmpDir "*") -DestinationPath $zipPath -Force
    } finally {
      Remove-Item $tmpDir -Recurse -Force -ErrorAction SilentlyContinue
    }
    Write-Host "      → $zipPath" -ForegroundColor Green
  }
}

Write-Host ""
Write-Host "=== 扩展部署收口完成 ✅ ===" -ForegroundColor Green
Write-Host "扩展 refs: $ExtRefsDir"
if ($DeployRoot) {
  Write-Host "隔离口径: 框架 build\refs 由框架组独占（本脚本不写）；扩展产物仅落 build\extensions\refs + 本仓库 build\refs"
} else {
  Write-Host "独立构建模式: 未设置 TKWFDeployPath，扩展产物仅落本仓库 build\refs"
}
