$ErrorActionPreference='Stop'
. "$PSScriptRoot/../PackageChecks.ps1"
Assert-PreviousVersion ([version]'0.1.0.0')
foreach ($version in @('1.2.3','65536.1.0.0','1.2.65535.0','1.1.1.65536')) {
    $failed=$false
    try { Assert-PreviousVersion ([version]$version) } catch { $failed=$true }
    if (!$failed) { throw 'Invalid version passed' }
}
# Scope the synthetic inventory to this test script. No real payload or disk writes.
& {
    function Test-Path([string]$LiteralPath,[string]$PathType) { return $LiteralPath -ne "fixture/$missing" }
    $missing=''
    Assert-Payload fixture
    foreach ($missing in @('Core.dll','App.xbf','Desk.xbf','resources.pri','SamdiveGate.dll','Pilot/coreclr.dll','Pilot/Pilot.exe','Samdive.exe','Samdive.runtimeconfig.json','Samdive.deps.json','Pilot/Pilot.deps.json','Pilot/Pilot.runtimeconfig.json')) {
        $failed=$false
        try { Assert-Payload fixture } catch { $failed=$true }
        if (!$failed) { throw "Missed $missing" }
    }
}
# Feed validation happens before anything else in build.ps1. No path below is created or read.
foreach ($feed in @('','relative\feed','\\server\share\feed',('Z:\samdive-absent-'+[guid]::NewGuid().ToString('N')))) {
    $failed=$false
    try { Assert-OfflineFeed $feed } catch { $failed=$true }
    if (!$failed) { throw "Invalid feed passed: $feed" }
}
Write-Output 'Synthetic package gate tests passed'
