[CmdletBinding(SupportsShouldProcess = $true, ConfirmImpact = "High")]
param(
    [Parameter(Mandatory = $true)]
    [string[]]$AllowedSmbRemoteAddress,
    [string[]]$AllowedPostgresRemoteAddress = @(),
    [ValidateRange(1, 65535)]
    [int]$PostgresPort = 5432,
    [string]$BackupDirectory = "$env:ProgramData\ShouTech\SecurityBaseline",
    [switch]$Apply
)

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"

function Assert-Administrator {
    $identity = [Security.Principal.WindowsIdentity]::GetCurrent()
    $principal = [Security.Principal.WindowsPrincipal]::new($identity)
    if (-not $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
        throw "Run this script from an elevated PowerShell session."
    }
}

function Assert-RemoteAddressList {
    param([string[]]$Addresses, [string]$Name)
    if ($null -eq $Addresses -or $Addresses.Count -eq 0) {
        throw "$Name must contain at least one explicit IP address or CIDR range."
    }
    foreach ($address in $Addresses) {
        if ([string]::IsNullOrWhiteSpace($address) -or $address -match '^(Any|Internet|LocalSubnet|DefaultGateway)$') {
            throw "$Name contains a broad or invalid address token: '$address'."
        }
        $parts = $address.Split("/")
        $ip = $null
        if (-not [System.Net.IPAddress]::TryParse($parts[0], [ref]$ip)) {
            throw "$Name contains an invalid IP address or CIDR range: '$address'."
        }
        if ($parts.Count -gt 2) {
            throw "$Name contains an invalid CIDR range: '$address'."
        }
        if ($parts.Count -eq 2) {
            $prefix = 0
            if (-not [int]::TryParse($parts[1], [ref]$prefix)) {
                throw "$Name contains an invalid CIDR prefix: '$address'."
            }
            $maxPrefix = if ($ip.AddressFamily -eq [System.Net.Sockets.AddressFamily]::InterNetwork) { 32 } else { 128 }
            if ($prefix -le 0 -or $prefix -gt $maxPrefix) {
                throw "$Name contains an out-of-range CIDR prefix: '$address'."
            }
        }
    }
}

function Get-EnabledInboundTcpRulesForPort {
    param([int]$Port)
    foreach ($rule in Get-NetFirewallRule -Direction Inbound -Enabled True) {
        foreach ($filter in @($rule | Get-NetFirewallPortFilter)) {
            if ($filter.Protocol -ne "TCP") { continue }
            $ports = @($filter.LocalPort | ForEach-Object { "$_".Split(",") } | ForEach-Object { $_.Trim() })
            if ($ports -contains "Any") {
                throw "Enabled inbound TCP rule '$($rule.DisplayName)' uses LocalPort Any. Narrow or split that rule manually before applying this baseline."
            }
            $matchedPort = $false
            foreach ($portSpec in $ports) {
                if ($portSpec -eq "$Port") {
                    $matchedPort = $true
                    continue
                }
                if ($portSpec -match '^(\d+)-(\d+)$') {
                    $rangeStart = [int]$Matches[1]
                    $rangeEnd = [int]$Matches[2]
                    if ($Port -ge $rangeStart -and $Port -le $rangeEnd) {
                        throw "Enabled inbound rule '$($rule.DisplayName)' includes TCP $Port inside a port range. Split the rule manually before applying this baseline."
                    }
                }
            }
            if ($matchedPort) {
                if ($ports.Count -ne 1) {
                    throw "Enabled inbound rule '$($rule.DisplayName)' combines TCP $Port with other ports. Split the rule manually before applying this baseline."
                }
                [pscustomobject]@{ Rule = $rule; Filter = $filter }
                break
            }
        }
    }
}

Assert-RemoteAddressList -Addresses $AllowedSmbRemoteAddress -Name "AllowedSmbRemoteAddress"
if ($AllowedPostgresRemoteAddress.Count -gt 0) {
    Assert-RemoteAddressList -Addresses $AllowedPostgresRemoteAddress -Name "AllowedPostgresRemoteAddress"
}

Write-Host "Planned ShouTech server hardening:"
Write-Host " - Disable SMBv1; require SMB signing on client and server."
Write-Host " - Enable SMB encryption on the server and each non-special share."
Write-Host " - Restrict inbound TCP 445 to: $($AllowedSmbRemoteAddress -join ', ')."
if ($AllowedPostgresRemoteAddress.Count -gt 0) {
    Write-Host " - Restrict inbound TCP $PostgresPort to: $($AllowedPostgresRemoteAddress -join ', ')."
} else {
    Write-Host " - Disable inbound TCP $PostgresPort rules; PostgreSQL remains local-only."
}

if (-not $Apply) {
    Write-Host "Dry run only. Review the plan, then rerun with -Apply from an elevated session."
    return
}

Assert-Administrator
if (-not (Test-Path -LiteralPath $BackupDirectory)) {
    New-Item -ItemType Directory -Path $BackupDirectory -Force | Out-Null
}
$stamp = Get-Date -Format "yyyyMMdd-HHmmss"
$backupPath = Join-Path $BackupDirectory $stamp
New-Item -ItemType Directory -Path $backupPath -Force | Out-Null

if ($PSCmdlet.ShouldProcess($env:COMPUTERNAME, "Back up current firewall and SMB settings")) {
    netsh advfirewall export (Join-Path $backupPath "firewall.wfw") | Out-Null
    Get-SmbServerConfiguration | Export-Clixml (Join-Path $backupPath "smb-server.xml")
    Get-SmbClientConfiguration | Export-Clixml (Join-Path $backupPath "smb-client.xml")
    Get-SmbShare | Export-Csv (Join-Path $backupPath "smb-shares.csv") -NoTypeInformation
}

if ($PSCmdlet.ShouldProcess($env:COMPUTERNAME, "Disable SMBv1, require SMB signing, and enable SMB encryption")) {
    Set-SmbServerConfiguration -EnableSMB1Protocol $false -RequireSecuritySignature $true -EncryptData $true -Force
    Set-SmbClientConfiguration -EnableSecuritySignature $true -RequireSecuritySignature $true -Force
    foreach ($share in Get-SmbShare | Where-Object { -not $_.Special -and $_.Name -ne "IPC$" }) {
        Set-SmbShare -Name $share.Name -EncryptData $true -Force
    }
}

if ($PSCmdlet.ShouldProcess("Inbound TCP 445", "Restrict existing SMB firewall rules to approved remote ranges")) {
    foreach ($entry in @(Get-EnabledInboundTcpRulesForPort -Port 445)) {
        $entry.Rule | Get-NetFirewallAddressFilter | Set-NetFirewallAddressFilter -RemoteAddress $AllowedSmbRemoteAddress
    }
    $customSmbRule = Get-NetFirewallRule -DisplayName "ShouTech SMB 445 - Approved Branch Networks" -ErrorAction SilentlyContinue
    if ($null -eq $customSmbRule) {
        New-NetFirewallRule -DisplayName "ShouTech SMB 445 - Approved Branch Networks" -Direction Inbound -Action Allow -Protocol TCP -LocalPort 445 -RemoteAddress $AllowedSmbRemoteAddress -Profile Domain,Private | Out-Null
    } else {
        $customSmbRule | Set-NetFirewallRule -Enabled True -Action Allow -Profile Domain,Private
        $customSmbRule | Get-NetFirewallAddressFilter | Set-NetFirewallAddressFilter -RemoteAddress $AllowedSmbRemoteAddress
    }
}

if ($PSCmdlet.ShouldProcess("Inbound TCP $PostgresPort", "Restrict PostgreSQL to approved private/VPN ranges or local-only")) {
    $postgresRules = @(Get-EnabledInboundTcpRulesForPort -Port $PostgresPort)
    if ($AllowedPostgresRemoteAddress.Count -eq 0) {
        foreach ($entry in $postgresRules) {
            $entry.Rule | Disable-NetFirewallRule
        }
    } else {
        foreach ($entry in $postgresRules) {
            $entry.Rule | Get-NetFirewallAddressFilter | Set-NetFirewallAddressFilter -RemoteAddress $AllowedPostgresRemoteAddress
        }
        $customPgRule = Get-NetFirewallRule -DisplayName "ShouTech PostgreSQL - Approved VPN Networks" -ErrorAction SilentlyContinue
        if ($null -eq $customPgRule) {
            New-NetFirewallRule -DisplayName "ShouTech PostgreSQL - Approved VPN Networks" -Direction Inbound -Action Allow -Protocol TCP -LocalPort $PostgresPort -RemoteAddress $AllowedPostgresRemoteAddress -Profile Domain,Private | Out-Null
        } else {
            $customPgRule | Set-NetFirewallRule -Enabled True -Action Allow -Profile Domain,Private
            $customPgRule | Get-NetFirewallAddressFilter | Set-NetFirewallAddressFilter -RemoteAddress $AllowedPostgresRemoteAddress
        }
    }
}

Write-Host "Hardening commands completed. Backup: $backupPath"
Write-Host "Verify SMB encryption, firewall scope, PostgreSQL listener/TLS, and branch VPN connectivity before production use."
) {
                    $rangeStart = [int]$Matches[1]
                    $rangeEnd = [int]$Matches[2]
                    if ($Port -ge $rangeStart -and $Port -le $rangeEnd) {
                        throw "Enabled inbound rule '$($rule.DisplayName)' includes TCP $Port inside a port range. Split the rule manually before applying this baseline."
                    }
                }
            }
            if ($matchedPort) {
                if ($ports.Count -ne 1) {
                    throw "Enabled inbound rule '$($rule.DisplayName)' combines TCP $Port with other ports. Split the rule manually before applying this baseline."
                }
                [pscustomobject]@{ Rule = $rule; Filter = $filter }
                break
            }
        }
    }
}

Assert-RemoteAddressList -Addresses $AllowedSmbRemoteAddress -Name "AllowedSmbRemoteAddress"
if ($AllowedPostgresRemoteAddress.Count -gt 0) {
    Assert-RemoteAddressList -Addresses $AllowedPostgresRemoteAddress -Name "AllowedPostgresRemoteAddress"
}

Write-Host "Planned ShouTech server hardening:"
Write-Host " - Disable SMBv1; require SMB signing on client and server."
Write-Host " - Enable SMB encryption on the server and each non-special share."
Write-Host " - Restrict inbound TCP 445 to: $($AllowedSmbRemoteAddress -join ', ')."
if ($AllowedPostgresRemoteAddress.Count -gt 0) {
    Write-Host " - Restrict inbound TCP $PostgresPort to: $($AllowedPostgresRemoteAddress -join ', ')."
} else {
    Write-Host " - Disable inbound TCP $PostgresPort rules; PostgreSQL remains local-only."
}

if (-not $Apply) {
    Write-Host "Dry run only. Review the plan, then rerun with -Apply from an elevated session."
    return
}

Assert-Administrator
if (-not (Test-Path -LiteralPath $BackupDirectory)) {
    New-Item -ItemType Directory -Path $BackupDirectory -Force | Out-Null
}
$stamp = Get-Date -Format "yyyyMMdd-HHmmss"
$backupPath = Join-Path $BackupDirectory $stamp
New-Item -ItemType Directory -Path $backupPath -Force | Out-Null

if ($PSCmdlet.ShouldProcess($env:COMPUTERNAME, "Back up current firewall and SMB settings")) {
    netsh advfirewall export (Join-Path $backupPath "firewall.wfw") | Out-Null
    Get-SmbServerConfiguration | Export-Clixml (Join-Path $backupPath "smb-server.xml")
    Get-SmbClientConfiguration | Export-Clixml (Join-Path $backupPath "smb-client.xml")
    Get-SmbShare | Export-Csv (Join-Path $backupPath "smb-shares.csv") -NoTypeInformation
}

if ($PSCmdlet.ShouldProcess($env:COMPUTERNAME, "Disable SMBv1, require SMB signing, and enable SMB encryption")) {
    Set-SmbServerConfiguration -EnableSMB1Protocol $false -RequireSecuritySignature $true -EncryptData $true -Force
    Set-SmbClientConfiguration -EnableSecuritySignature $true -RequireSecuritySignature $true -Force
    foreach ($share in Get-SmbShare | Where-Object { -not $_.Special -and $_.Name -ne "IPC$" }) {
        Set-SmbShare -Name $share.Name -EncryptData $true -Force
    }
}

if ($PSCmdlet.ShouldProcess("Inbound TCP 445", "Restrict existing SMB firewall rules to approved remote ranges")) {
    foreach ($entry in @(Get-EnabledInboundTcpRulesForPort -Port 445)) {
        $entry.Rule | Get-NetFirewallAddressFilter | Set-NetFirewallAddressFilter -RemoteAddress $AllowedSmbRemoteAddress
    }
    $customSmbRule = Get-NetFirewallRule -DisplayName "ShouTech SMB 445 - Approved Branch Networks" -ErrorAction SilentlyContinue
    if ($null -eq $customSmbRule) {
        New-NetFirewallRule -DisplayName "ShouTech SMB 445 - Approved Branch Networks" -Direction Inbound -Action Allow -Protocol TCP -LocalPort 445 -RemoteAddress $AllowedSmbRemoteAddress -Profile Domain,Private | Out-Null
    } else {
        $customSmbRule | Set-NetFirewallRule -Enabled True -Action Allow -Profile Domain,Private
        $customSmbRule | Get-NetFirewallAddressFilter | Set-NetFirewallAddressFilter -RemoteAddress $AllowedSmbRemoteAddress
    }
}

if ($PSCmdlet.ShouldProcess("Inbound TCP $PostgresPort", "Restrict PostgreSQL to approved private/VPN ranges or local-only")) {
    $postgresRules = @(Get-EnabledInboundTcpRulesForPort -Port $PostgresPort)
    if ($AllowedPostgresRemoteAddress.Count -eq 0) {
        foreach ($entry in $postgresRules) {
            $entry.Rule | Disable-NetFirewallRule
        }
    } else {
        foreach ($entry in $postgresRules) {
            $entry.Rule | Get-NetFirewallAddressFilter | Set-NetFirewallAddressFilter -RemoteAddress $AllowedPostgresRemoteAddress
        }
        $customPgRule = Get-NetFirewallRule -DisplayName "ShouTech PostgreSQL - Approved VPN Networks" -ErrorAction SilentlyContinue
        if ($null -eq $customPgRule) {
            New-NetFirewallRule -DisplayName "ShouTech PostgreSQL - Approved VPN Networks" -Direction Inbound -Action Allow -Protocol TCP -LocalPort $PostgresPort -RemoteAddress $AllowedPostgresRemoteAddress -Profile Domain,Private | Out-Null
        } else {
            $customPgRule | Set-NetFirewallRule -Enabled True -Action Allow -Profile Domain,Private
            $customPgRule | Get-NetFirewallAddressFilter | Set-NetFirewallAddressFilter -RemoteAddress $AllowedPostgresRemoteAddress
        }
    }
}

Write-Host "Hardening commands completed. Backup: $backupPath"
Write-Host "Verify SMB encryption, firewall scope, PostgreSQL listener/TLS, and branch VPN connectivity before production use."
