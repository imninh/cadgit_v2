<#
.SYNOPSIS
    test-csharp: chay test C# trong container Linux.

.DESCRIPTION
    Smart App Control tren may dev chan nap DLL C# chua ky theo dot
    (FileLoadException 0x800711C7), nen test cua CadGit.Core chay trong
    container Linux (anh mcr.microsoft.com/dotnet/sdk:10.0) thi khong bi chan.
    Nguon duoc mount CHI DOC roi copy vao container (bo bin/, obj/), nen
    bin/, obj/ tren Windows khong bi dung. Volume cadgit-nuget giu goi NuGet
    giua cac lan chay.

    Chay tren Windows PowerShell 5.1. Thoat ma khac 0 khi test fail, Docker
    khong chay, khong thay dong ket qua cua `dotnet test`, hoac khong test
    nao duoc chay (`dotnet test` tra exit 0 ca khi filter khong khop gi).

.PARAMETER Project
    Du an test (dang client/<Ten>.Tests). Mac dinh: client/CadGit.Core.Tests.
.PARAMETER Filter
    Loc test cua `dotnet test --filter` (vi du "Category=Integration"). Rong la chay het.
.PARAMETER AllowZeroTests
    Cho phep khong test nao duoc chay (vi du filter co the khong khop gi).
#>
[CmdletBinding()]
param(
    [string]$Project = 'client/CadGit.Core.Tests',
    [string]$Filter = '',
    [string]$ExtraArgs = '',
    [switch]$AllowZeroTests
)

$scriptDir = $PSScriptRoot
if ([string]::IsNullOrEmpty($scriptDir)) {
    $scriptDir = Split-Path -Parent $MyInvocation.MyCommand.Path
}
$Root = Split-Path -Parent $scriptDir

# Duong dan trong container luon dung gach cheo.
$containerProject = $Project -replace '\\', '/'

Write-Host 'chay test C# trong container Linux (Smart App Control khong anh huong)...'
Write-Host ("  project: {0}" -f $containerProject)
if ($Filter) { Write-Host ("  filter: {0}" -f $Filter) }

$inner = "mkdir -p /work && cd /src && tar cf - --exclude=bin --exclude=obj client spec | tar xf - -C /work && cd /work"
# Filter di qua bien moi truong, khong ghep vao chuoi lenh: PowerShell 5.1 lam
# mat dau nhay kep khi goi docker, nen `|` va `&` se bi `sh` hieu la toan tu.
# IFS rong va set -f giu nguyen dau cach, `*` khi sh mo rong bien.
if ($Filter) { $inner += ' && set -f && IFS=' }
$inner += " && dotnet test " + $containerProject + " -c Debug"
if ($Filter) { $inner += ' --filter $CADGIT_DOTNET_FILTER' }
if ($ExtraArgs) { $inner += ' ' + $ExtraArgs }

$dockerEnv = @()
if ($Filter) { $dockerEnv += @('-e', ("CADGIT_DOTNET_FILTER={0}" -f $Filter)) }
foreach ($name in @('CADGIT_TEST_SERVER', 'CADGIT_TEST_TOKEN', 'CADGIT_E2E_SERVER', 'CADGIT_E2E_ADMIN', 'CADGIT_E2E_ADMIN_PASSWORD')) {
    $value = [System.Environment]::GetEnvironmentVariable($name)
    if (![string]::IsNullOrEmpty($value)) { $dockerEnv += @('-e', ("{0}={1}" -f $name, $value)) }
}

$ErrorActionPreference = 'Continue'
$output = New-Object 'System.Collections.Generic.List[string]'
& docker run --rm -v "${Root}:/src:ro" -v cadgit-nuget:/root/.nuget/packages @dockerEnv mcr.microsoft.com/dotnet/sdk:10.0 sh -c "$inner" 2>&1 | ForEach-Object { $output.Add("$_"); Write-Host "$_" }
$code = 0
if ($null -ne $LASTEXITCODE) { $code = [int]$LASTEXITCODE }
# Logger mac dinh in "Passed!  - Failed: .. Passed: .. Total: .."; logger
# console;verbosity=... in cac dong "Total tests:", "Passed:", "Failed:".
$total = 0
$run = 0
$found = $false
foreach ($line in $output) {
    if ($line -match '^\s*(Passed|Failed|Skipped)!\s+-\s+Failed:\s*(\d+),\s*Passed:\s*(\d+),\s*Skipped:\s*\d+,\s*Total:\s*(\d+)') {
        $found = $true
        $run += [int]$Matches[2] + [int]$Matches[3]
        $total += [int]$Matches[4]
    }
}
if (-not $found) {
    foreach ($line in $output) {
        if ($line -match '^\s*Total tests:\s*(\d+)') { $found = $true; $total += [int]$Matches[1] }
        elseif ($line -match '^\s+(Passed|Failed):\s*(\d+)\s*$') { $run += [int]$Matches[2] }
    }
}
if ($found) { Write-Host ("SO TEST: chay={0} tong={1}" -f $run, $total) }
if ($code -ne 0) {
    Write-Host ("FAIL: test C# trong container (exit {0})" -f $code)
    exit $code
}
if (-not $AllowZeroTests) {
    if (-not $found) {
        Write-Host 'FAIL: khong thay dong ket qua cua dotnet test.'
        exit 1
    }
    if ($run -eq 0) {
        Write-Host ("FAIL: khong test nao duoc chay (tong {0})." -f $total)
        exit 1
    }
}
if (-not $found) { Write-Host 'SO TEST: chay=0 tong=0' }
Write-Host 'PASS: test C# trong container.'
exit 0
