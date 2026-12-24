# api-surface-selftest.ps1 — HK-B6 公开 API 快照工具自测（fixture 正/负实弹；纳入 weekly CI）
# 验证：合法基线绿 → 增/改 public 面红 → 还原绿 → 缺基线红 → #if 条件编译 fail-closed 红 → 空 public 面 fail-closed 红
param()

$ErrorActionPreference = 'Stop'
$toolProj = Join-Path $PSScriptRoot 'ApiSurfaceTool\TKWF.Extensions.ApiSurfaceTool.csproj'
if (-not (Test-Path -LiteralPath $toolProj)) { Write-Error "ApiSurfaceTool 工程缺失: $toolProj"; exit 2 }

$fixture = Join-Path ([System.IO.Path]::GetTempPath()) ("tkwf-api-selftest-" + [guid]::NewGuid().ToString('N'))
$projDir = Join-Path $fixture '_Framework\Demo.Abstractions'
$srcPath = Join-Path $projDir 'IDemoContract.cs'
$projPath = Join-Path $projDir 'TKWF.Ext.Demo.Abstractions.csproj'
$baseDir = Join-Path $fixture 'build\api-baseline'
$failures = [System.Collections.Generic.List[string]]::new()

function Invoke-Tool([string]$mode) {
    $out = & dotnet run --project $toolProj -c Release --nologo -- --repo $fixture $mode 2>&1
    $code = $LASTEXITCODE
    return [pscustomobject]@{ Code = $code; Output = ($out -join "`n") }
}
function Assert-True([bool]$condition, [string]$message) {
    if ($condition) { Write-Host "  [OK] $message" -ForegroundColor Green }
    else { $failures.Add($message); Write-Host "  [FAIL] $message" -ForegroundColor Red }
}

try {
    New-Item -ItemType Directory -Force $projDir | Out-Null
    @'
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net10.0</TargetFramework>
    <PackageId>TKWF.Ext.Demo.Abstractions</PackageId>
  </PropertyGroup>
</Project>
'@ | Set-Content -LiteralPath $projPath -Encoding UTF8

    $v1 = @'
using System;

namespace Demo;

public interface IDemoContract
{
    string Echo(string value);
}

public class DemoBase
{
    protected int ProtectedState;
    protected internal string ProtectedInternalProp { get; set; } = "";
}

public enum DemoKind
{
    [Obsolete("old")]
    Old
}
'@
    Set-Content -LiteralPath $srcPath -Value $v1 -Encoding UTF8

    Write-Host 'HK-B6 selftest: baseline update + check' -ForegroundColor Cyan
    $r = Invoke-Tool '--update'
    Assert-True ($r.Code -eq 0) "update exit=0 (actual=$($r.Code))"
    $baselinePath = Join-Path $baseDir 'TKWF.Ext.Demo.Abstractions.publicapi.txt'
    Assert-True (Test-Path -LiteralPath $baselinePath) 'baseline file created'
    $baselineText = [IO.File]::ReadAllText($baselinePath)
    Assert-True ($baselineText -match 'ProtectedState') 'protected field captured in public API surface'
    Assert-True ($baselineText -match 'ProtectedInternalProp') 'protected internal property captured in public API surface'
    Assert-True ($baselineText -match 'Obsolete') 'enum member attribute captured in public API surface'
    $r = Invoke-Tool '--check'
    Assert-True ($r.Code -eq 0) "check green after update (actual=$($r.Code))"

    Write-Host 'HK-B6 selftest: add public member must be red' -ForegroundColor Cyan
    $v2 = @'
namespace Demo;

public interface IDemoContract
{
    string Echo(string value);
    int Count();
}
'@
    Set-Content -LiteralPath $srcPath -Value $v2 -Encoding UTF8
    $r = Invoke-Tool '--check'
    Assert-True ($r.Code -ne 0) "added public member check red (actual=$($r.Code))"
    Assert-True ($r.Output -match 'Count') 'diff output mentions added member'
    Set-Content -LiteralPath $srcPath -Value $v1 -Encoding UTF8
    $r = Invoke-Tool '--check'
    Assert-True ($r.Code -eq 0) "restore green (actual=$($r.Code))"

    Write-Host 'HK-B6 selftest: attribute argument change must be red' -ForegroundColor Cyan
    $v3 = @'
using System;

namespace Demo;

public interface IDemoContract
{
    [Obsolete("v1")]
    string Echo(string value);
}
'@
    Set-Content -LiteralPath $srcPath -Value $v3 -Encoding UTF8
    $null = Invoke-Tool '--update'
    Set-Content -LiteralPath $srcPath -Value ($v3.Replace('"v1"', '"v2"')) -Encoding UTF8
    $r = Invoke-Tool '--check'
    Assert-True ($r.Code -ne 0) "attribute argument change check red (actual=$($r.Code))"
    Set-Content -LiteralPath $srcPath -Value $v1 -Encoding UTF8
    $null = Invoke-Tool '--update'
    $r = Invoke-Tool '--check'
    Assert-True ($r.Code -eq 0) "restore green again (actual=$($r.Code))"

    Write-Host 'HK-B6 selftest: missing baseline must be red' -ForegroundColor Cyan
    Remove-Item -LiteralPath $baselinePath -Force
    $r = Invoke-Tool '--check'
    Assert-True ($r.Code -ne 0) "missing baseline check red (actual=$($r.Code))"
    $null = Invoke-Tool '--update'

    Write-Host 'HK-B6 selftest: orphan baseline must be red' -ForegroundColor Cyan
    $orphan = Join-Path $baseDir 'TKWF.Ext.Orphan.Abstractions.publicapi.txt'
    Set-Content -LiteralPath $orphan -Value '# orphan' -Encoding UTF8
    $r = Invoke-Tool '--check'
    Assert-True ($r.Code -ne 0) "orphan baseline check red (actual=$($r.Code))"
    Assert-True ($r.Output -match 'orphan baseline') 'orphan baseline error explicit'
    Remove-Item -LiteralPath $orphan -Force
    $r = Invoke-Tool '--check'
    Assert-True ($r.Code -eq 0) "after orphan removal green (actual=$($r.Code))"

    Write-Host 'HK-B6 selftest: #if conditional must fail-closed' -ForegroundColor Cyan
    $vIf = @'
namespace Demo;
#if DEBUG
public interface IDemoContract { string Echo(string value); }
#else
public interface IDemoContract { string Echo(string value); }
#endif
'@
    Set-Content -LiteralPath $srcPath -Value $vIf -Encoding UTF8
    $r = Invoke-Tool '--check'
    Assert-True ($r.Code -ne 0) "#if source fails closed (actual=$($r.Code))"
    Assert-True ($r.Output -match 'conditional compilation') '#if error message explicit'
    Set-Content -LiteralPath $srcPath -Value $v1 -Encoding UTF8
    $null = Invoke-Tool '--update'

    Write-Host 'HK-B6 selftest: empty public surface must fail-closed' -ForegroundColor Cyan
    Set-Content -LiteralPath $srcPath -Value 'namespace Demo; internal interface IHidden { }' -Encoding UTF8
    $r = Invoke-Tool '--update'
    Assert-True ($r.Code -ne 0) "empty surface update red (actual=$($r.Code))"
    Assert-True ($r.Output -match 'empty public surface') 'empty surface error explicit'
}
finally {
    if (Test-Path -LiteralPath $fixture) { Remove-Item -LiteralPath $fixture -Recurse -Force -ErrorAction SilentlyContinue }
}

if ($failures.Count -gt 0) {
    Write-Host "FAIL api-surface selftest: $($failures.Count) failure(s)" -ForegroundColor Red
    $failures | ForEach-Object { Write-Host "  - $_" -ForegroundColor Red }
    exit 1
}
Write-Host 'OK api-surface selftest passed' -ForegroundColor Green
exit 0
