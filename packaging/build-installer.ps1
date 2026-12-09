<#
.SYNOPSIS
  Builds the ShouTech ERP Windows installer (Inno Setup) on Windows.

.DESCRIPTION
  1. Publishes ShouTech.ERP.csproj (self-contained win-x64 by default;
     -FrameworkDependent produces the smaller build that requires the
     .NET 10 Desktop Runtime on the customer machine).
  2. Patches the published cfg/appset.json to Production so release
     builds never carry development defaults.
  3. Compiles packaging/ShouTech.iss with Inno Setup 6 (ISCC.exe).
  4. Optionally Authenticode-signs the app exe and the setup exe
     (-Sign; requires the vendor certificate, thumbprint in the
     SHOUTECH_SIGN_CERT_THUMBPRINT environment variable).

  Run from the repository root on Windows:
    powershell -ExecutionPolicy Bypass -File packaging\build-installer.ps1
#>
[CmdletBinding()]
param(
    [string]$Version,
    [switch]$FrameworkDependent,
    [switch]$Sign,
    # Internal test builds only. A customer/sale build must use the
    # lawyer-approved EULA with every bracketed item completed.
    [switch]$AllowTemplateEula,
    # StDevId stays out of customer packages until the receiving
    # server, enrollment, privacy notice, and key-rotation procedure
    # are deployed and verified (docs/STDEVID.md release gate).
    [switch]$IncludeDeviceIdentity,
    # Official PostgreSQL Windows x64 binaries zip (EDB portable build),
    # e.g. postgresql-17.x-windows-x64-binaries.zip. Staged minimally
    # into the publish folder as pgsql\ so the installer bundles the
    # mini PostgreSQL the setup wizard's bundled choice runs.
    [string]$PostgresZip
)

$ErrorActionPreference = 'Stop'
$repoRoot = Split-Path -Parent $PSScriptRoot
Set-Location $repoRoot

if (-not $Version) {
    [xml]$csproj = Get-Content 'ShouTech.ERP.csproj'
    $Version = $csproj.Project.PropertyGroup.Version | Select-Object -First 1
}
Write-Host "Building ShouTech ERP $Version installer..."

$publishDir = Join-Path $PSScriptRoot 'publish'
if (Test-Path $publishDir) { Remove-Item $publishDir -Recurse -Force }

$selfContained = if ($FrameworkDependent) { 'false' } else { 'true' }
dotnet publish 'ShouTech.ERP.csproj' -c Release -r win-x64 `
    --self-contained $selfContained -o $publishDir
if ($LASTEXITCODE -ne 0) { throw 'dotnet publish failed.' }

if ($IncludeDeviceIdentity) {
    Write-Warning 'Including StDevId by explicit request. Do not ship this package to customers until the receiving server release gate in docs/STDEVID.md is closed.'
    dotnet publish 'tools/StDevId/StDevId.csproj' -c Release -r win-x64 `
        --self-contained $selfContained -o $publishDir
    if ($LASTEXITCODE -ne 0) { throw 'StDevId publish failed.' }
    if (-not (Test-Path (Join-Path $publishDir 'StDevId.exe'))) { throw 'StDevId.exe missing from publish output.' }
} else {
    foreach ($agentFile in @('StDevId.exe', 'StDevId.dll', 'StDevId.deps.json', 'StDevId.runtimeconfig.json')) {
        $agentPath = Join-Path $publishDir $agentFile
        if (Test-Path $agentPath) { Remove-Item $agentPath -Force }
    }
    if (Get-ChildItem $publishDir -Recurse -File -Filter 'StDevId*' -ErrorAction SilentlyContinue) {
        throw 'StDevId files found in the customer publish output. The device identity agent is disabled until its receiving server exists.'
    }
    Write-Host 'StDevId excluded from the customer package (receiving server not deployed).'
}

# The installer must show the EULA, and a sale build must not ship
# the bracketed drafting template as if it were final legal text.
$eulaPath = Join-Path $PSScriptRoot 'EULA.txt'
if (-not (Test-Path $eulaPath)) { throw 'packaging/EULA.txt is missing; the installer license page cannot be built.' }
$eulaText = Get-Content $eulaPath -Raw
if ($eulaText -match '\[[^\]]+\]') {
    if (-not $AllowTemplateEula) {
        throw 'packaging/EULA.txt still contains bracketed template items. Complete the lawyer-approved vendor/jurisdiction/commercial text before a customer build, or pass -AllowTemplateEula for an internal test build only.'
    }
    Write-Warning 'Building with the template EULA (-AllowTemplateEula). Internal test only; not for sale or customer delivery.'
}
Copy-Item $eulaPath (Join-Path $publishDir 'EULA.txt') -Force
foreach ($required in @('dba\mig\checksums.json', 'dba\mig\sqlite\sys.sql', 'dba\mig\postgresql\sys.sql')) {
    if (-not (Test-Path (Join-Path $publishDir $required))) {
        throw "Required migration package file missing from publish output: $required"
    }
}

# The dev/ folder (license creator + developer license) is deleted
# before publishing and must never reach a customer build. Fail
# closed if any developer-only artifact slipped into the publish
# output.
foreach ($forbidden in @('dev', 'developer-license.dat', 'LicenseCreator', 'LicenseCreator.exe', 'LicenseCreator.dll')) {
    if (Test-Path (Join-Path $publishDir $forbidden)) {
        throw "Developer-only artifact '$forbidden' found in publish output. Delete dev/ before publishing."
    }
}
$devLeak = Get-ChildItem $publishDir -Recurse -File -ErrorAction SilentlyContinue |
    Where-Object { $_.Name -eq 'developer-license.dat' -or $_.Name -like 'LicenseCreator*' } |
    Select-Object -First 1
if ($devLeak) { throw "Developer-only artifact found in publish output: $($devLeak.FullName). Delete dev/ before publishing." }

# Stage the bundled mini PostgreSQL (server binaries + libraries +
# share files + license only; no pgAdmin, StackBuilder, docs, or
# headers). PostgreSQL's license permits bundling; its license file
# ships inside the pgsql folder.
$pgStage = Join-Path $PSScriptRoot 'pgsql'
if (-not $PostgresZip) {
    $defaultZip = Join-Path $PSScriptRoot 'pgsql.zip'
    if (Test-Path $defaultZip) { $PostgresZip = $defaultZip }
}
if ($PostgresZip) {
    if (-not (Test-Path $PostgresZip)) { throw "PostgreSQL zip not found: $PostgresZip" }
    $pgTemp = Join-Path $PSScriptRoot 'pgsql-temp'
    if (Test-Path $pgTemp) { Remove-Item $pgTemp -Recurse -Force }
    Expand-Archive -Path $PostgresZip -DestinationPath $pgTemp -Force
    $pgRoot = Get-ChildItem $pgTemp -Directory | Select-Object -First 1
    if (-not $pgRoot) { throw 'PostgreSQL zip did not contain a root folder.' }
    if (Test-Path $pgStage) { Remove-Item $pgStage -Recurse -Force }
    New-Item -ItemType Directory -Path $pgStage | Out-Null
    foreach ($part in @('bin', 'lib', 'share')) {
        Copy-Item (Join-Path $pgRoot.FullName $part) (Join-Path $pgStage $part) -Recurse
    }
    $license = Get-ChildItem $pgRoot.FullName -File |
        Where-Object { $_.Name -match '^(LICENSE|COPYING)' } | Select-Object -First 1
    if (-not $license) { throw 'PostgreSQL license file not found in the zip; bundling requires it.' }
    Copy-Item $license.FullName (Join-Path $pgStage $license.Name)
    Remove-Item $pgTemp -Recurse -Force
    Write-Host 'Bundled PostgreSQL staged from zip.'
}
foreach ($exe in @('postgres.exe', 'initdb.exe', 'pg_ctl.exe')) {
    if (-not (Test-Path (Join-Path $pgStage "bin\$exe"))) {
        throw "Bundled PostgreSQL is incomplete: pgsql\bin\$exe missing. Pass -PostgresZip with the official PostgreSQL Windows binaries zip."
    }
}
$pgDest = Join-Path $publishDir 'pgsql'
Copy-Item $pgStage $pgDest -Recurse
Write-Host 'Bundled PostgreSQL copied into the publish folder.'

# Release builds must not ship development defaults.
$appSetPath = Join-Path $publishDir 'cfg\appset.json'
if (Test-Path $appSetPath) {
    $appSet = Get-Content $appSetPath -Raw | ConvertFrom-Json
    $appSet.Application.Environment = 'Production'
    $appSet.Application.EnvironmentType = 'Production'
    $appSet | ConvertTo-Json -Depth 32 | Set-Content $appSetPath -Encoding UTF8
    Write-Host 'Published cfg/appset.json set to Production.'
}

if ($Sign) {
    $thumbprint = $env:SHOUTECH_SIGN_CERT_THUMBPRINT
    if (-not $thumbprint) { throw 'SHOUTECH_SIGN_CERT_THUMBPRINT is not set.' }
    $signtool = (Get-Command signtool.exe -ErrorAction SilentlyContinue).Source
    if (-not $signtool) { throw 'signtool.exe not found (install the Windows SDK).' }
    & $signtool sign /fd SHA256 /tr http://timestamp.digicert.com /td SHA256 `
        /sha1 $thumbprint (Join-Path $publishDir 'ShouTech.ERP.exe')
    if ($LASTEXITCODE -ne 0) { throw 'Signing the application exe failed.' }
    if ($IncludeDeviceIdentity) {
        & $signtool sign /fd SHA256 /tr http://timestamp.digicert.com /td SHA256 `
            /sha1 $thumbprint (Join-Path $publishDir 'StDevId.exe')
        if ($LASTEXITCODE -ne 0) { throw 'Signing StDevId.exe failed.' }
    }
}

$isccCandidates = @(
    (Get-Command ISCC.exe -ErrorAction SilentlyContinue).Source,
    "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe",
    "$env:ProgramFiles\Inno Setup 6\ISCC.exe"
)
$iscc = $isccCandidates | Where-Object { $_ -and (Test-Path $_) } | Select-Object -First 1
if (-not $iscc) { throw 'Inno Setup 6 (ISCC.exe) not found. Install it from https://jrsoftware.org/isinfo.php' }

$isccArgs = @("/DMyAppVersion=$Version")
if ($IncludeDeviceIdentity) { $isccArgs += '/DIncludeDeviceIdentity' }
if ($Sign) {
    $isccArgs += '/DSignSetup'
    $isccArgs += "/Sshoutechsign=$signtool sign /fd SHA256 /tr http://timestamp.digicert.com /td SHA256 /sha1 $env:SHOUTECH_SIGN_CERT_THUMBPRINT `$f"
}
& $iscc @isccArgs (Join-Path $PSScriptRoot 'ShouTech.iss')
if ($LASTEXITCODE -ne 0) { throw 'Inno Setup compilation failed.' }

Write-Host "Installer written to packaging\output\ShouTech-ERP-Setup-$Version.exe"
