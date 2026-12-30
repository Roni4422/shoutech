<#
.SYNOPSIS
  Builds the ShouTech ERP Windows installer (Inno Setup) on Windows.

.DESCRIPTION
  1. Publishes ShouTech.ERP.csproj (self-contained win-x64 by default;
     -FrameworkDependent produces the smaller build that requires the
     .NET 10 Desktop Runtime on the customer machine).
  2. Patches the published cfg/appset.json to Production so release
     builds never carry development defaults.
  3. Protects the publish folder (docs/PROTECTION.md): encrypts all
     app-owned data files into ShouTech.stpk (AES-256-GCM, decrypted
     in memory by the program), deletes the plaintext, strips
     symbols/source/dev artifacts, and audits fail-closed. Runs the
     licensed obfuscator when SHOUTECH_OBFUSCATOR_CMD is set.
  4. Compiles pkg/ShouTech.iss with Inno Setup 6 (ISCC.exe).
  5. Optionally Authenticode-signs every first-party exe/dll and the
     setup exe (-Sign; requires the vendor certificate, thumbprint
     in the SHOUTECH_SIGN_CERT_THUMBPRINT environment variable).
     -Sale additionally requires -Sign and the obfuscator, so a sale
     build cannot silently ship unprotected code.

  Run from the repository root on Windows:
    powershell -ExecutionPolicy Bypass -File pkg\build-installer.ps1
#>
[CmdletBinding()]
param(
    [string]$Version,
    [switch]$FrameworkDependent,
    [switch]$Sign,
    # Sale/customer build: requires signing and a licensed
    # obfuscator (SHOUTECH_OBFUSCATOR_CMD, a command line that takes
    # the publish folder as its last argument and obfuscates the
    # first-party assemblies in place). See docs/PROTECTION.md.
    [switch]$Sale,
    # Internal test builds only. A customer/sale build must use the
    # lawyer-approved EULA with every bracketed item completed.
    [switch]$AllowTemplateEula,
    # StDevId stays out of customer packages until the receiving
    # server, enrollment, privacy notice, and key-rotation procedure
    # are deployed and verified (docs/STDEVID.md release gate).
    [switch]$IncludeDeviceIdentity,
    # Official PostgreSQL Windows x64 binaries zip (EDB portable
    # build), pinned below to exactly one version + SHA-256. Staged
    # minimally into the publish folder as pgsql\ so the installer
    # bundles the mini PostgreSQL the setup wizard's bundled choice
    # runs. Any other version or a hash mismatch refuses the build.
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

# Standalone root tools (stages 14-16) install beside the main
# program: contact, database repair, server info, update/repair,
# re-activation. Shared StCore/StUi libraries publish once into the
# same folder; a missing tool fails the build.
foreach ($tool in @('StSupp', 'StFix', 'StSrv', 'StUpd', 'StAct')) {
    dotnet publish "tools/$tool/$tool.csproj" -c Release -r win-x64 `
        --self-contained $selfContained -o $publishDir
    if ($LASTEXITCODE -ne 0) { throw "$tool publish failed." }
    if (-not (Test-Path (Join-Path $publishDir "$tool.exe"))) { throw "$tool.exe missing from publish output." }
}
Write-Host 'Root tools published beside the main program.'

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

# Standalone tools (stage 16/17): publish each tool project that
# exists into the same publish folder; the installer binds them
# conditionally (tools component, shortcuts, right-click verbs),
# so a build with zero, some, or all five tools is correct. A tool
# project that exists but fails to publish, or publishes no exe,
# fails the build - a half-staged tool must not ship silently.
$toolNames = @('StSupp', 'StFix', 'StSrv', 'StUpd', 'StAct')
foreach ($tool in $toolNames) {
    $toolProj = "tools/$tool/$tool.csproj"
    if (Test-Path $toolProj) {
        dotnet publish $toolProj -c Release -r win-x64 `
            --self-contained $selfContained -o $publishDir
        if ($LASTEXITCODE -ne 0) { throw "$tool publish failed." }
        if (-not (Test-Path (Join-Path $publishDir "$tool.exe"))) {
            throw "$tool.exe missing from publish output."
        }
        Write-Host "Standalone tool staged: $tool"
    } else {
        Write-Host "Standalone tool not present yet, installer skips it: $tool"
    }
}

# The installer must show the EULA, and a sale build must not ship
# the bracketed drafting template as if it were final legal text.
$eulaPath = Join-Path $PSScriptRoot 'EULA.txt'
if (-not (Test-Path $eulaPath)) { throw 'pkg/EULA.txt is missing; the installer license page cannot be built.' }
$eulaText = Get-Content $eulaPath -Raw
if ($eulaText -match '\[[^\]]+\]') {
    if (-not $AllowTemplateEula) {
        throw 'pkg/EULA.txt still contains bracketed template items. Complete the lawyer-approved vendor/jurisdiction/commercial text before a customer build, or pass -AllowTemplateEula for an internal test build only.'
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
foreach ($forbidden in @('dev', 'developer-license.dat', 'LicenseCreator', 'LicenseCreator.exe', 'LicenseCreator.dll', 'BkpDec', 'BkpDec.exe', 'BkpDec.dll')) {
    if (Test-Path (Join-Path $publishDir $forbidden)) {
        throw "Developer-only artifact '$forbidden' found in publish output. Delete dev/ before publishing."
    }
}
$devLeak = Get-ChildItem $publishDir -Recurse -File -ErrorAction SilentlyContinue |
    Where-Object { $_.Name -eq 'developer-license.dat' -or $_.Name -like 'LicenseCreator*' -or $_.Name -like 'BkpDec*' } |
    Select-Object -First 1
if ($devLeak) { throw "Developer-only artifact found in publish output: $($devLeak.FullName). Delete dev/ before publishing." }

# Stage the bundled mini PostgreSQL (server binaries + libraries +
# share files + license only; no pgAdmin, StackBuilder, docs, or
# headers). PostgreSQL's license permits bundling; its license file
# ships inside the pgsql folder.
#
# PINNED VERSION (2026-12-25): PostgreSQL 17.12, EDB build 17.12-1,
# file postgresql-17.12-1-windows-x64-binaries.zip from the official
# EDB binaries host. The SHA-256 below was read from the official
# sidecar file published beside the zip:
#   https://get.enterprisedb.com/postgresql/postgresql-17.12-1-windows-x64-binaries.zip.sha256
# To move to a newer minor: download the new zip AND its .sha256
# sidecar from that same official host, update all four values here
# and the version in pkg/THIRD-PARTY-NOTICES.txt together, then
# re-prove bundled activation/company creation on Windows. Never
# accept a zip whose hash was not read from the official sidecar.
$PgVersion = '17.12'
$PgZipName = 'postgresql-17.12-1-windows-x64-binaries.zip'
$PgZipSha256 = 'a2cd8a774389347b70be7748ac4a37ef43cb6ee539c5fc3e85ae264b15e4a04c'
$PgZipUrl = "https://get.enterprisedb.com/postgresql/$PgZipName"
$pgStage = Join-Path $PSScriptRoot 'pgsql'
if (-not $PostgresZip) {
    $defaultZip = Join-Path $PSScriptRoot 'pgsql.zip'
    if (Test-Path $defaultZip) { $PostgresZip = $defaultZip }
}
if (-not $PostgresZip) {
    throw "Bundled PostgreSQL $PgVersion zip is required: download $PgZipName from $PgZipUrl (verify its .sha256 sidecar) and pass -PostgresZip <path> or place it at pkg\pgsql.zip. A previously staged pkg\pgsql folder is never reused unverified."
}
if (-not (Test-Path $PostgresZip)) { throw "PostgreSQL zip not found: $PostgresZip" }
$actualSha256 = (Get-FileHash -LiteralPath $PostgresZip -Algorithm SHA256).Hash.ToLowerInvariant()
if ($actualSha256 -ne $PgZipSha256) {
    throw "PostgreSQL zip SHA-256 mismatch: expected $PgZipSha256 for pinned $PgZipName (PostgreSQL $PgVersion), got $actualSha256. Refusing to bundle an unverified or unpinned PostgreSQL. Download the pinned file from $PgZipUrl."
}
Write-Host "Bundled PostgreSQL $PgVersion zip SHA-256 verified ($PgZipName)."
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
foreach ($exe in @('postgres.exe', 'initdb.exe', 'pg_ctl.exe')) {
    if (-not (Test-Path (Join-Path $pgStage "bin\$exe"))) {
        throw "Bundled PostgreSQL is incomplete: pgsql\bin\$exe missing after staging the pinned zip."
    }
}
# Prove the staged binaries really are the pinned version (the build
# machine is Windows, so postgres.exe runs there).
$pgVersionOut = & (Join-Path $pgStage 'bin\postgres.exe') --version
if ($LASTEXITCODE -ne 0 -or $pgVersionOut -notmatch [regex]::Escape($PgVersion)) {
    throw "Staged postgres.exe does not report pinned version $PgVersion (got: $pgVersionOut). Refusing to bundle."
}
Write-Host "Bundled PostgreSQL staged and version-verified: $pgVersionOut"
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

# --- Protection (docs/PROTECTION.md) ---------------------------------
# Obfuscate first-party code when a licensed obfuscator is configured.
# Without one the IL is readable by decompilers; that is stated, never
# hidden, and a -Sale build refuses to proceed without it.
if ($env:SHOUTECH_OBFUSCATOR_CMD) {
    Write-Host 'Running obfuscator on first-party assemblies...'
    & cmd.exe /c "$env:SHOUTECH_OBFUSCATOR_CMD `"$publishDir`""
    if ($LASTEXITCODE -ne 0) { throw 'Obfuscator failed; refusing to package unprotected or half-obfuscated code.' }
} elseif ($Sale) {
    throw 'Sale build requires SHOUTECH_OBFUSCATOR_CMD (licensed obfuscator). See docs/PROTECTION.md.'
} else {
    Write-Warning 'No obfuscator configured (SHOUTECH_OBFUSCATOR_CMD): first-party IL ships readable. Internal build only; use -Sale for customer builds.'
}
if ($Sale -and -not $Sign) {
    throw 'Sale build requires -Sign (vendor Authenticode certificate). See docs/PROTECTION.md.'
}

# Encrypt every app-owned data file into ShouTech.stpk, delete the
# plaintext, strip symbols/source/dev artifacts, audit fail-closed.
dotnet run --project 'tools/ProtPack/ProtPack.csproj' -c Release -- pack $publishDir
if ($LASTEXITCODE -ne 0) { throw 'Protection pack/audit failed; refusing to build an installer with plaintext program data.' }

if ($Sign) {
    $thumbprint = $env:SHOUTECH_SIGN_CERT_THUMBPRINT
    if (-not $thumbprint) { throw 'SHOUTECH_SIGN_CERT_THUMBPRINT is not set.' }
    $signtool = (Get-Command signtool.exe -ErrorAction SilentlyContinue).Source
    if (-not $signtool) { throw 'signtool.exe not found (install the Windows SDK).' }
    # Sign every first-party binary (tamper evidence + SmartScreen
    # identity). Third-party assemblies keep their publishers'
    # signatures; re-signing them would destroy that provenance.
    $firstParty = @('ShouTech.ERP.exe', 'ShouTech.ERP.dll', 'Domain.dll', 'App.dll', 'Infra.dll', 'StCore.dll', 'StUi.dll', 'StSupp.exe', 'StFix.exe', 'StSrv.exe', 'StUpd.exe', 'StAct.exe')
    if ($IncludeDeviceIdentity) { $firstParty += @('StDevId.exe', 'StDevId.dll') }
    foreach ($tool in $toolNames) {
        if (Test-Path (Join-Path $publishDir "$tool.exe")) {
            $firstParty += "$tool.exe"
            if (Test-Path (Join-Path $publishDir "$tool.dll")) { $firstParty += "$tool.dll" }
        }
    }
    foreach ($binary in $firstParty) {
        $binaryPath = Join-Path $publishDir $binary
        if (-not (Test-Path $binaryPath)) { throw "First-party binary missing from publish output: $binary" }
        & $signtool sign /fd SHA256 /tr http://timestamp.digicert.com /td SHA256 `
            /sha1 $thumbprint $binaryPath
        if ($LASTEXITCODE -ne 0) { throw "Signing $binary failed." }
        & $signtool verify /pa /q $binaryPath
        if ($LASTEXITCODE -ne 0) { throw "Signature verification failed for $binary." }
    }
    Write-Host 'First-party binaries signed and verified.'
}

$isccCandidates = @(
    (Get-Command ISCC.exe -ErrorAction SilentlyContinue).Source,
    "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe",
    "$env:ProgramFiles\Inno Setup 6\ISCC.exe"
)
$iscc = $isccCandidates | Where-Object { $_ -and (Test-Path $_) } | Select-Object -First 1
if (-not $iscc) { throw 'Inno Setup 6.7+ (ISCC.exe) not found. Install it from https://jrsoftware.org/isinfo.php' }

# Stage 17 style directives (dynamic light/dark, WizardBackColor,
# hidebevels) need Inno Setup 6.7+; an older ISCC would reject or
# silently degrade them, so refuse it explicitly.
$isccVersion = [version](Get-Item $iscc).VersionInfo.FileVersion
if ($isccVersion -lt [version]'6.7') {
    throw "Inno Setup 6.7 or newer is required (found $isccVersion at $iscc). Install it from https://jrsoftware.org/isinfo.php"
}
Write-Host "Inno Setup $isccVersion"

$isccArgs = @("/DMyAppVersion=$Version")
if ($IncludeDeviceIdentity) { $isccArgs += '/DIncludeDeviceIdentity' }
if ($Sign) {
    $isccArgs += '/DSignSetup'
    $isccArgs += "/Sshoutechsign=$signtool sign /fd SHA256 /tr http://timestamp.digicert.com /td SHA256 /sha1 $env:SHOUTECH_SIGN_CERT_THUMBPRINT `$f"
}
& $iscc @isccArgs (Join-Path $PSScriptRoot 'ShouTech.iss')
if ($LASTEXITCODE -ne 0) { throw 'Inno Setup compilation failed.' }

Write-Host "Installer written to pkg\output\ShouTech-ERP-Setup-$Version.exe"
