# SPDX-License-Identifier: GPL-3.0-only
# Pester 5 tests for the pure helpers in the PowerShell backup scripts.
# Each helper is lifted out of its script by the parser, so no script body runs.
# Run: Invoke-Pester -Path tests/SwissArmyVpn.Tests.ps1

BeforeDiscovery {
    $scriptNames = @(
        'Switch Swiss Army VPN Server.ps1'
        'Install Swiss Army VPN.ps1'
        'Uninstall Swiss Army VPN.ps1'
        'Emergency Unlock.ps1'
        'Update Swiss Army VPN.ps1'
    )
}

BeforeAll {
    $root = Split-Path -Parent $PSScriptRoot
    $backup = Join-Path (Join-Path (Join-Path $root 'installer') 'Programs') 'PowershellBackup'

    function Get-FunctionText([string]$File, [string]$Name) {
        $errors = $null
        $tokens = $null
        $ast = [Management.Automation.Language.Parser]::ParseFile(
            (Join-Path $backup $File), [ref]$tokens, [ref]$errors)
        $found = @($ast.FindAll({
                    param($node)
                    $node -is [Management.Automation.Language.FunctionDefinitionAst] -and
                    $node.Name -eq $Name
                }, $true))
        if ($found.Count -ne 1) { throw "Expected one $Name in $File, found $($found.Count)." }
        return $found[0].Extent.Text
    }

    $publisher = 'Justichuu'
    $legacyPublisher = 'OldPublisher'
    $update = 'Update Swiss Army VPN.ps1'
    foreach ($name in @(
            'Get-ExpectedFileVersion', 'Test-SupportedPublisher', 'Test-ManagedServerAddress',
            'Get-ValidatedTransactionId', 'Get-ExactReleaseAssets', 'Get-ExpectedChecksum',
            'New-UpdatedObject')) {
        . ([scriptblock]::Create((Get-FunctionText $update $name)))
    }
    . ([scriptblock]::Create((Get-FunctionText 'Switch Swiss Army VPN Server.ps1' 'Test-AllowedVpnIPv4')))
}

Describe 'Backup script <_>' -ForEach $scriptNames {
    It 'parses without errors' {
        $errors = $null
        $tokens = $null
        [void][Management.Automation.Language.Parser]::ParseFile(
            (Join-Path $backup $_), [ref]$tokens, [ref]$errors)
        $errors | Should -BeNullOrEmpty
    }

    It 'carries the same Test-ManagedServerAddress as the updater' {
        Get-FunctionText $_ 'Test-ManagedServerAddress' |
            Should -BeExactly (Get-FunctionText $update 'Test-ManagedServerAddress')
    }
}

Describe 'Test-ManagedServerAddress' {
    It 'accepts <Value>' -ForEach @(
        @{ Value = 'ch221.nordvpn.com' }
        @{ Value = 'US1234.NordVPN.com' }
        @{ Value = 'vpn.company.local' }
        @{ Value = 'gate_way.corp.internal' }
        @{ Value = 'xn--bcher-kva.example' }
        @{ Value = '10.0.0.1' }
        @{ Value = '203.0.113.10' }
    ) {
        Test-ManagedServerAddress -Value $Value | Should -BeTrue
    }

    It 'rejects <Value>' -ForEach @(
        @{ Value = '' }
        @{ Value = 'localhost' }
        @{ Value = 'https://ikev2.example.com' }
        @{ Value = 'ikev2.example.com:500' }
        @{ Value = 'ikev2.example.com;calc.exe' }
        @{ Value = '127.0.0.1' }
        @{ Value = '169.254.1.1' }
        @{ Value = '224.0.0.1' }
        @{ Value = '::1' }
        @{ Value = 'exa..mple.com' }
        @{ Value = '127.1' }
        @{ Value = '1.2.3' }
        @{ Value = '0x7f.1' }
        @{ Value = '999.1.1.1' }
    ) {
        Test-ManagedServerAddress -Value $Value | Should -BeFalse
    }

    It 'rejects a name longer than 253 characters' {
        $long = (('a' * 60) + '.') * 5 + 'example'
        Test-ManagedServerAddress -Value $long | Should -BeFalse
    }
}

Describe 'Test-AllowedVpnIPv4' {
    It '<Value> is <Allowed>' -ForEach @(
        @{ Value = '10.0.0.1'; Allowed = $true }
        @{ Value = '100.64.1.2'; Allowed = $true }
        @{ Value = '0.0.0.0'; Allowed = $false }
        @{ Value = '127.0.0.1'; Allowed = $false }
        @{ Value = '169.254.9.9'; Allowed = $false }
        @{ Value = '239.1.1.1'; Allowed = $false }
        @{ Value = '::1'; Allowed = $false }
    ) {
        Test-AllowedVpnIPv4 -Address ([Net.IPAddress]::Parse($Value)) | Should -Be $Allowed
    }
}

Describe 'Get-ExpectedFileVersion' {
    It 'pads a three-part version' { Get-ExpectedFileVersion '1.4.3' | Should -BeExactly '1.4.3.0' }
    It 'keeps a four-part version' { Get-ExpectedFileVersion '1.5.0.0' | Should -BeExactly '1.5.0.0' }

    It 'gives the same answers as the installer copy' {
        $text = (Get-FunctionText 'Install Swiss Army VPN.ps1' 'Get-ExpectedFileVersion').Replace(
            'function Get-ExpectedFileVersion', 'function Get-InstallerFileVersion')
        . ([scriptblock]::Create($text))
        Get-InstallerFileVersion '1.4.3' | Should -BeExactly '1.4.3.0'
        Get-InstallerFileVersion '1.5.0.0' | Should -BeExactly '1.5.0.0'
    }
}

Describe 'Test-SupportedPublisher' {
    It 'accepts the current and the old publisher' {
        Test-SupportedPublisher 'Justichuu' | Should -BeTrue
        Test-SupportedPublisher 'OldPublisher' | Should -BeTrue
    }
    It 'is case-sensitive' { Test-SupportedPublisher 'justichuu' | Should -BeFalse }
}

Describe 'Get-ValidatedTransactionId' {
    It 'returns 32 lower-case hex digits unchanged' {
        Get-ValidatedTransactionId -Value ('a' * 32) | Should -BeExactly ('a' * 32)
    }
    It 'refuses <Value>' -ForEach @(
        @{ Value = ('A' * 32) }
        @{ Value = ('a' * 31) }
        @{ Value = ('g' * 32) }
    ) {
        { Get-ValidatedTransactionId -Value $Value } | Should -Throw
    }
}

Describe 'Get-ExpectedChecksum' {
    BeforeAll {
        $hash = 'ab' * 32
        $path = Join-Path $TestDrive 'sums.txt'
    }

    It 'reads <FileName>' -ForEach @(
        @{ FileName = 'Swiss Army VPN Distribution 1.5.0.0.zip' }
        @{ FileName = 'Swiss.Army.VPN.Distribution.1.5.0.0.zip' }
    ) {
        Set-Content -LiteralPath $path -Value "$hash  *$FileName"
        Get-ExpectedChecksum -ChecksumPath $path -Version '1.5.0.0' | Should -BeExactly $hash.ToUpperInvariant()
    }

    It 'refuses a file for another version' {
        Set-Content -LiteralPath $path -Value "$hash  *Swiss Army VPN Distribution 1.4.0.0.zip"
        { Get-ExpectedChecksum -ChecksumPath $path -Version '1.5.0.0' } | Should -Throw
    }

    It 'does not let a dot in the version match any character' {
        Set-Content -LiteralPath $path -Value "$hash  *Swiss Army VPN Distribution 1x5x0x0.zip"
        { Get-ExpectedChecksum -ChecksumPath $path -Version '1.5.0.0' } | Should -Throw
    }
}

Describe 'Get-ExactReleaseAssets' {
    It 'picks the one zip and the one checksum' {
        $release = [pscustomobject]@{ assets = @(
                [pscustomobject]@{ name = 'Swiss.Army.VPN.Distribution.1.5.0.0.zip' }
                [pscustomobject]@{ name = 'Swiss.Army.VPN.Distribution.1.5.0.0.SHA256.txt' }
                [pscustomobject]@{ name = 'Swiss.Army.VPN.Source.1.5.0.0.zip' }
            )
        }
        $picked = Get-ExactReleaseAssets -Release $release -Version '1.5.0.0'
        $picked.Zip.name | Should -BeExactly 'Swiss.Army.VPN.Distribution.1.5.0.0.zip'
        $picked.Checksum.name | Should -BeExactly 'Swiss.Army.VPN.Distribution.1.5.0.0.SHA256.txt'
    }

    It 'refuses a release with no checksum file' {
        $release = [pscustomobject]@{ assets = @(
                [pscustomobject]@{ name = 'Swiss.Army.VPN.Distribution.1.5.0.0.zip' }
            )
        }
        { Get-ExactReleaseAssets -Release $release -Version '1.5.0.0' } | Should -Throw
    }
}

Describe 'New-UpdatedObject' {
    It 'sets Version and UpdatedUtc on a copy' {
        $source = [pscustomobject]@{ Version = '1.4.0.0'; ServerAddress = 'ch221.nordvpn.com' }
        $copy = New-UpdatedObject -Source $source -Version '1.5.0.0'
        $copy.Version | Should -BeExactly '1.5.0.0'
        $copy.ServerAddress | Should -BeExactly 'ch221.nordvpn.com'
        $copy.UpdatedUtc | Should -Not -BeNullOrEmpty
        $source.Version | Should -BeExactly '1.4.0.0'
    }
}
