#Requires -Version 7.0
<#
.SYNOPSIS
  校验 catalog/v1 与扩展 manifest 的 schema 与一致性（fail-closed）。

.DESCRIPTION
  - index.json 通过 catalog/v1/schema.json
  - extensions/{id}.json 通过 catalog/v1/extension.schema.json
  - _Framework/{Ext}/extension.manifest.json 通过 catalog/v1/manifest.schema.json
  - manifest.id 与目录名一致；index counts 与条目一致；必需文件存在
  任一项失败非零退出（CI catalog-check）。
#>
param(
    [string]$RepoRoot = (Get-Location).Path
)
$ErrorActionPreference = 'Stop'
$repo = (Resolve-Path $RepoRoot).Path
if (-not (Test-Path (Join-Path $repo 'TKWF.Extensions.slnx'))) {
    $parent = Split-Path $repo -Parent
    if (Test-Path (Join-Path $parent 'TKWF.Extensions.slnx')) { $repo = $parent } else { throw "无法定位仓库根: $RepoRoot" }
}
$catDir = Join-Path $repo 'catalog/v1'
$errors = [System.Collections.Generic.List[string]]::new()

function Test-Schema([string]$file, [string]$schema, [string]$label) {
    $json = Get-Content -Raw -LiteralPath $file
    try {
        $null = $json | Test-Json -SchemaFile $schema -ErrorAction Stop
    }
    catch {
        $errors.Add("[$label] schema 校验失败: $([System.IO.Path]::GetFileName($file)) — $($_.Exception.Message)")
    }
}

# 必备文件
foreach ($need in @('index.json', 'schema.json', 'manifest.schema.json', 'extension.schema.json', 'llms.txt', 'index.md')) {
    if (-not (Test-Path -LiteralPath (Join-Path $catDir $need))) { $errors.Add("[catalog] 缺文件 $need") }
}
if ($errors.Count -gt 0) { $errors | ForEach-Object { Write-Host $_ -ForegroundColor Red }; exit 1 }

$idxSchema = Join-Path $catDir 'schema.json'
$extSchema = Join-Path $catDir 'extension.schema.json'
$mfSchema = Join-Path $catDir 'manifest.schema.json'
$idxFile = Join-Path $catDir 'index.json'

Test-Schema $idxFile $idxSchema 'index'
$idx = Get-Content -Raw $idxFile | ConvertFrom-Json
if ($idx.counts.total -ne @($idx.extensions).Count) {
    $errors.Add("[index] counts.total=$($idx.counts.total) 与条目数=$(@($idx.extensions).Count) 不一致")
}

# detail
$extDir = Join-Path $catDir 'extensions'
foreach ($f in Get-ChildItem -LiteralPath $extDir -Filter *.json -File) {
    Test-Schema $f.FullName $extSchema "detail:$($f.BaseName)"
}

# manifest
$fwRoot = Join-Path $repo '_Framework'
foreach ($mf in Get-ChildItem -LiteralPath $fwRoot -Recurse -Filter 'extension.manifest.json' -File) {
    Test-Schema $mf.FullName $mfSchema "manifest:$($mf.Directory.Name)"
    try {
        $mj = Get-Content -Raw $mf.FullName | ConvertFrom-Json
        if ($mj.id -and $mj.id -ne $mf.Directory.Name) { $errors.Add("[manifest] $($mf.Directory.Name): id=$($mj.id) 与目录名不一致") }
    } catch { $errors.Add("[manifest] $($mf.Directory.Name): $($_.Exception.Message)") }
}

if ($errors.Count -gt 0) {
    Write-Host "check-catalog: $($errors.Count) 个问题" -ForegroundColor Red
    $errors | ForEach-Object { Write-Host "  $_" -ForegroundColor Red }
    exit 1
}
Write-Host "check-catalog OK：index + $(@(Get-ChildItem -LiteralPath $extDir -Filter *.json).Count) detail + $(@(Get-ChildItem -LiteralPath $fwRoot -Recurse -Filter 'extension.manifest.json').Count) manifest 通过 schema" -ForegroundColor Green
