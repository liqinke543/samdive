$ErrorActionPreference='Stop'
# Synthetic order test for build.ps1. Every external tool is replaced by a recorder in this
# scope, so nothing is compiled, executed, restored, downloaded or written.
$calls=[System.Collections.Generic.List[string]]::new()
function cl { $calls.Add('cl'); $global:LASTEXITCODE=0 }
$lines=[System.Collections.Generic.List[string]]::new()
function dotnet { $calls.Add("dotnet $($args[0])"); $lines.Add($args -join '|'); $global:LASTEXITCODE=0 }
function MakeAppx.exe { $calls.Add('MakeAppx'); $global:LASTEXITCODE=0 }
function SignTool.exe { $calls.Add('SignTool'); $global:LASTEXITCODE=0 }
function New-Item { $calls.Add('New-Item') }
$build=Join-Path (Split-Path $PSScriptRoot) 'build.ps1'
$saved=@($env:NUGET_PACKAGES,$env:NUGET_HTTP_CACHE_PATH)
Push-Location
try {
    # An invalid feed must stop both modes before any tool starts.
    foreach ($feed in @('','relative\feed','\\server\share\feed',('Z:\samdive-absent-'+[guid]::NewGuid().ToString('N')))) {
        foreach ($prepare in @($true,$false)) {
            $failed=$false
            try { & $build -OfflineFeed $feed -PreviousVersion 0.1.0.0 -PrepareLocks:$prepare | Out-Null } catch { $failed=$true }
            if (!$failed -or $calls.Count -ne 0) { throw "Invalid feed reached a tool: '$feed' $($calls -join ',')" }
        }
    }
    # An invalid previous version stops before any tool as well.
    $failed=$false
    try { & $build -OfflineFeed $PSScriptRoot -PreviousVersion 1.2.65535.0 -PrepareLocks | Out-Null } catch { $failed=$true }
    if (!$failed -or $calls.Count -ne 0) { throw 'Invalid version reached a tool' }
    # A version below the first release is refused in both modes, again before any tool.
    foreach ($version in @('0.0.0.0','0.0.9.0')) {
        foreach ($prepare in @($true,$false)) {
            $failed=$false
            try { & $build -OfflineFeed $PSScriptRoot -PreviousVersion $version -PrepareLocks:$prepare | Out-Null } catch { $failed=$true }
            if (!$failed -or $calls.Count -ne 0) { throw "Version $version reached a tool: $($calls -join ',')" }
        }
    }
    # Lock preparation restores the three projects and does nothing else.
    & $build -OfflineFeed $PSScriptRoot -PreviousVersion 0.1.0.0 -PrepareLocks | Out-Null
    if (($calls -join ',') -ne 'dotnet restore,dotnet restore,dotnet restore') { throw "PrepareLocks ran: $($calls -join ',')" }
    # Each restore names the artifacts path, the feed and the lock option exactly once.
    if ($lines.Count -ne 3) { throw "Expected three recorded command lines, found $($lines.Count)" }
    foreach ($line in $lines) {
        $argv=$line -split '\|'
        foreach ($option in '--artifacts-path','--source','--use-lock-file') {
            if (@($argv -eq $option).Count -ne 1) { throw "$option appears $(@($argv -eq $option).Count) times: $line" }
        }
        if ($argv -contains '--locked-mode') { throw "Lock preparation used locked mode: $line" }
    }
} finally {
    Pop-Location
    $env:NUGET_PACKAGES=$saved[0]; $env:NUGET_HTTP_CACHE_PATH=$saved[1]
}
Write-Output 'Synthetic build order tests passed'
