# gen-api-surface.ps1 — 合约包 public API 面快照生成/校验（批 C · HK-B6）
# 用法：
#   pwsh build/gen-api-surface.ps1 -Check   # CI/门禁校验（漂移/缺失/孤儿/空面 → 非零退出）
#   pwsh build/gen-api-surface.ps1 -Update  # 评审后有意变更时更新基线（默认 -Update）
# 覆盖：自动扫描 _Framework/*.Abstractions/*.csproj（PackageId 取自 csproj），基线落 build/api-baseline/{PackageId}.publicapi.txt
param(
    [switch]$Update,
    [switch]$Check,
    [string]$RepoRoot = ''
)

$ErrorActionPreference = 'Stop'
if ($Update -and $Check) { throw '不能同时传 -Update 与 -Check' }
if (-not $Update -and -not $Check) { $Update = $true }

$repo = if ($RepoRoot) { (Resolve-Path -LiteralPath $RepoRoot).Path } else { Split-Path -Parent $PSScriptRoot }
$toolDir = Join-Path $PSScriptRoot 'ApiSurfaceTool'
$toolProj = Join-Path $toolDir 'TKWF.Extensions.ApiSurfaceTool.csproj'
$toolDll = Join-Path $toolDir 'bin\Release\net10.0\TKWF.Extensions.ApiSurfaceTool.dll'
if (-not (Test-Path -LiteralPath $toolProj)) { Write-Error "ApiSurfaceTool 工程缺失: $toolProj"; exit 2 }

# 缓存构建产物：已构建且源码/工程不新于 DLL 时直接 dotnet <dll>（避免每次 L1 都付 MSBuild 启动成本）
$needBuild = -not (Test-Path -LiteralPath $toolDll)
if (-not $needBuild) {
    $dllTime = (Get-Item -LiteralPath $toolDll).LastWriteTimeUtc
    $inputs = @(Get-ChildItem -LiteralPath $toolDir -File -ErrorAction SilentlyContinue | Where-Object { $_.Extension -in '.cs', '.csproj', '.props', '.targets' })
    if ($inputs | Where-Object { $_.LastWriteTimeUtc -gt $dllTime }) { $needBuild = $true }
}
if ($needBuild) {
    $out = & dotnet build $toolProj -c Release --nologo -v q 2>&1
    if ($LASTEXITCODE -ne 0) {
        $out | ForEach-Object { Write-Host $_ }
        Write-Error "ApiSurfaceTool 构建失败（exit=$LASTEXITCODE）"
        exit $LASTEXITCODE
    }
}

$flag = if ($Check) { '--check' } else { '--update' }
& dotnet $toolDll --repo $repo $flag
exit $LASTEXITCODE
