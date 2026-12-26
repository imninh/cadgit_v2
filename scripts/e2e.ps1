<#
.SYNOPSIS
    e2e: chay test E2E voi server that + DB that.

.DESCRIPTION
    Dung DB rieng `cadgit_e2e`, cong rieng (tu dong tim cong trong),
    `SESSION_SECRET` ngau nhien moi lan. Server that chay tren may host
    (container test khong co Node); test C# chay trong container Linux
    (Smart App Control chan DLL tren Windows), noi toi server qua
    `host.docker.internal`. Xong thi dung sach server, khong de tien
    trinh `node` mo coi.

    Ba nhom (E2E, E2E-Dxf, Perf) chay rieng de nhom nao khong chay test nao
    cung bi phat hien. Filter 'NONE' bo qua mot nhom; truyen -FilterE2E ma
    khong truyen -FilterDxf thi chi chay filter do (va Perf).

    Chay tren Windows PowerShell 5.1. Thoat ma khac 0 khi co test fail, mot
    nhom khong co ket qua hoac chay 0 test, hoac server khong khoi dong duoc.
#>
[CmdletBinding()]
param(
    [string]$FilterE2E = 'Category=E2E',
    [string]$FilterDxf = 'Category=E2E-Dxf',
    [string]$FilterPerf = 'Category=Perf',
    [string]$Logger = 'minimal'
)

$scriptDir = $PSScriptRoot
if ([string]::IsNullOrEmpty($scriptDir)) {
    $scriptDir = Split-Path -Parent $MyInvocation.MyCommand.Path
}
$Root = Split-Path -Parent $scriptDir

$serverLog = Join-Path $env:TEMP 'cadgit-e2e-server.log'

if ($PSBoundParameters.ContainsKey('FilterE2E') -and -not $PSBoundParameters.ContainsKey('FilterDxf')) {
    $FilterDxf = 'NONE'
}

function Fail([string]$message) {
    Write-Host ("FAIL: {0}" -f $message)
    exit 1
}

# --- Doc mat khau DB tu .env ---
$envFile = Join-Path $Root '.env'
if (-not (Test-Path -LiteralPath $envFile)) { Fail 'khong thay .env' }
$vals = @{}
Get-Content -LiteralPath $envFile | ForEach-Object {
    if ($_ -match '^\s*([A-Za-z_]+)\s*=\s*(.*?)\s*$') { $vals[$Matches[1]] = $Matches[2] }
}
$dbPassword = $vals['DB_PASSWORD']
if ([string]::IsNullOrEmpty($dbPassword)) { Fail 'thieu DB_PASSWORD trong .env' }

# --- DB cadgit_e2e ---
$env:PGPASSWORD = $dbPassword
& docker compose -p cadgit --project-directory $Root up -d --wait db 2>&1 | Out-Null
if ($LASTEXITCODE -ne 0) { Fail 'khong khoi dong duoc db (docker compose up -d db)' }
# DROP co FORCE + thu lai: lan chay truoc co the de lai ket noi.
$dropOk = $false
for ($i = 1; $i -le 5; $i++) {
    & docker compose -p cadgit --project-directory $Root exec -T db psql -U cadgit -d postgres -c 'DROP DATABASE IF EXISTS cadgit_e2e WITH (FORCE)' 2>&1 | Out-Null
    if ($LASTEXITCODE -eq 0) { $dropOk = $true; break }
    Start-Sleep -Seconds 3
}
if (-not $dropOk) { Fail 'khong xoa duoc DB cadgit_e2e cu' }
& docker compose -p cadgit --project-directory $Root exec -T db psql -U cadgit -d postgres -c 'CREATE DATABASE cadgit_e2e' 2>&1 | Out-Null
if ($LASTEXITCODE -ne 0) { Fail 'khong tao duoc DB cadgit_e2e' }

$serverDir = Join-Path $Root 'server'
$env:DB_PASSWORD = $dbPassword
$env:DB_NAME = 'cadgit_e2e'
Push-Location $serverDir
try {
    Write-Host 'migrate DB cadgit_e2e...'
    & npm run migrate 2>&1 | Select-Object -Last 2 | Out-Host
    if ($LASTEXITCODE -ne 0) { Fail 'migrate cadgit_e2e that bai' }

    Write-Host 'build server...'
    & npm run build 2>&1 | Select-Object -Last 2 | Out-Host
    if ($LASTEXITCODE -ne 0) { Fail 'build server that bai' }
} finally {
    Pop-Location
}

# --- Cong trong ---
$listener = New-Object System.Net.Sockets.TcpListener([System.Net.IPAddress]::Loopback, 0)
$listener.Start()
$port = ($listener.LocalEndpoint -as [System.Net.IPEndPoint]).Port
$listener.Stop()

# --- Secret + mat khau admin ngau nhien ---
$rng = New-Object System.Security.Cryptography.RNGCryptoServiceProvider
$secretBytes = New-Object byte[] 32
$rng.GetBytes($secretBytes)
$sessionSecret = [Convert]::ToBase64String($secretBytes)
$adminPassword = 'E2e-' + [Guid]::NewGuid().ToString('N').Substring(0, 12) + '-Aa1!'

# --- Tao site admin ---
$env:DB_NAME = 'cadgit_e2e'
$env:SESSION_SECRET = $sessionSecret
$env:CADGIT_ADMIN_PASSWORD = $adminPassword
Push-Location $serverDir
try {
    Write-Host 'tao site admin e2e...'
    & npm run create-site-admin -- --login e2eadmin 2>&1 | Select-Object -Last 2 | Out-Host
    if ($LASTEXITCODE -ne 0) { Fail 'tao site admin that bai' }
    # Script tao admin khong danh dau email verified; e2e can push nen bat buoc phai co.
    & docker compose -p cadgit --project-directory $Root exec -T db psql -U cadgit -d cadgit_e2e -c "UPDATE users SET email_verified_at = now() WHERE account_id = (SELECT id FROM accounts WHERE login = 'e2eadmin')" 2>&1 | Out-Null
} finally {
    Pop-Location
}

# --- Khoi dong server ---
$runScript = '$env:DB_PASSWORD=\"' + $dbPassword + '\"; $env:SESSION_SECRET=\"' + $sessionSecret + '\"; $env:DB_NAME=\"cadgit_e2e\"; $env:PORT=\"' + $port + '\"; $env:CORS_ORIGIN=\"http://localhost:5180\"; $env:PUBLIC_URL=\"http://127.0.0.1:' + $port + '\"; Set-Location \"' + $serverDir + '\"; node dist/index.js > \"' + $serverLog + '\" 2>&1'
# chi diet wrapper cua e2e va node con cua no (ParentProcessId), KHONG
# diet moi node dist/index.js: server demo cong 3400 phai song sau e2e.
function Stop-E2EServer([int]$wrapperId) {
    $mine = @(Get-WmiObject Win32_Process -Filter "ParentProcessId = $wrapperId" -ErrorAction SilentlyContinue |
        Where-Object { $_.Name -eq 'node.exe' })
    try { Stop-Process -Id $wrapperId -Force -ErrorAction SilentlyContinue } catch { }
    Start-Sleep -Seconds 3
    foreach ($m in $mine) { Stop-Process -Id $m.ProcessId -Force -ErrorAction SilentlyContinue }
    if ($mine.Count -gt 0) { Write-Host ('da diet ' + $mine.Count + ' tien trinh node cua e2e.') }
    else { Write-Host 'khong con tien trinh node cua e2e.' }
}

$serverProcess = Start-Process powershell -ArgumentList '-ExecutionPolicy', 'Bypass', '-Command', $runScript -PassThru
Write-Host ("server e2e dang khoi dong (pid {0}, cong {1})..." -f $serverProcess.Id, $port)
$ready = $false
for ($i = 0; $i -lt 60; $i++) {
    Start-Sleep -Seconds 2
    try {
        $health = Invoke-RestMethod -Uri ("http://127.0.0.1:{0}/api/v1/health" -f $port) -TimeoutSec 3
        if ($health.status -eq 'ok') { $ready = $true; break }
    } catch {
    }
}
if (-not $ready) {
    Stop-E2EServer $serverProcess.Id
    Get-Content -LiteralPath $serverLog | Select-Object -Last 10 | Out-Host
    Fail 'server e2e khong san sang sau 120 giay'
}
Write-Host 'server e2e san sang.'

$env:CADGIT_E2E_SERVER = ("http://host.docker.internal:{0}" -f $port)
$env:CADGIT_E2E_ADMIN = 'e2eadmin'
$env:CADGIT_E2E_ADMIN_PASSWORD = $adminPassword

$LoggerArgs = ''
if ($Logger -ne 'minimal') {
    $LoggerArgs = "--logger 'console;verbosity=" + $Logger + "'"
}
$groups = @(@(
    @{ Name = 'E2E'; Filter = $FilterE2E },
    @{ Name = 'E2E-Dxf'; Filter = $FilterDxf },
    @{ Name = 'Perf'; Filter = $FilterPerf }
) | Where-Object { $_.Filter -ne 'NONE' })
$e2eFailed = $false
$summary = @()
try {
    foreach ($group in $groups) {
        Write-Host ("chay nhom {0}..." -f $group.Name)
        $testArgs = @('-ExecutionPolicy', 'Bypass', '-File', (Join-Path $Root 'scripts\test-csharp.ps1'), '-Project', 'client/CadGit.E2E', '-Filter', $group.Filter)
        if ($LoggerArgs -ne '') { $testArgs += @('-ExtraArgs', $LoggerArgs) }
        $count = 'khong co ket qua'
        & powershell @testArgs 2>&1 | ForEach-Object {
            if ("$_" -match '^SO TEST: (.+)$') { $count = $Matches[1] }
            Write-Host "$_"
        }
        $status = 'PASS'
        if ($LASTEXITCODE -ne 0) { $status = 'FAIL'; $e2eFailed = $true }
        $summary += ("  {0,-8} {1}  {2}" -f $group.Name, $status, $count)
    }
} finally {
    Write-Host 'dung server e2e...'
    Stop-E2EServer $serverProcess.Id
}

Write-Host 'so test tung nhom:'
$summary | ForEach-Object { Write-Host $_ }
if ($groups.Count -eq 0) { Fail 'khong nhom test nao duoc chon' }
if ($e2eFailed) { Fail 'test E2E that bai' }
Write-Host 'PASS: e2e (server that + DB that).'
exit 0
