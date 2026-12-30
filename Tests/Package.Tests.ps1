$ErrorActionPreference='Stop'
. "$PSScriptRoot/../PackageChecks.ps1"
Assert-PreviousVersion ([version]'0.1.0.0')
foreach ($version in @('1.2.3','65536.1.0.0','1.2.65535.0','1.1.1.65536','0.0.0.0','0.0.9.0','0.0.65534.65535')) {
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
# One value per option. Values and single-dash switches may repeat.
Assert-UniqueOptions @('restore','a.csproj','--source','D:\feed','--artifacts-path','D:\run','-p:A=1','-p:A=1','D:\run')
Assert-UniqueOptions @()
foreach ($bad in @(,@('restore','--artifacts-path','a','--source','b','--artifacts-path','a')),@(,@('--locked-mode','--locked-mode'))) {
    $failed=$false
    try { Assert-UniqueOptions $bad[0] } catch { $failed=$true }
    if (!$failed) { throw "Repeated option passed: $($bad[0] -join ' ')" }
}
# Resource digests and build candidates, on a synthetic file table. Nothing is read from disk.
& {
    $empty='E3B0C44298FC1C149AFBF4C8996FB92427AE41E4649B934CA495991B7852B855'
    $pri='A'*64; $app='B'*64; $desk='C'*64; $other='D'*64
    $table=@{}
    function Test-Path([string]$LiteralPath,[string]$PathType) { return $table.ContainsKey($LiteralPath) }
    function Get-FileHash([string]$LiteralPath,[string]$Algorithm) { return [pscustomobject]@{Hash=$table[$LiteralPath]} }
    function Get-ChildItem([string]$LiteralPath,[switch]$Recurse,[switch]$File,[string]$Filter) {
        foreach ($path in @($table.Keys | Sort-Object)) {
            $parts=$path -split '/'
            if ($path.StartsWith("$LiteralPath/") -and $parts[-1] -eq $Filter) {
                [pscustomobject]@{FullName=$path}
            }
        }
    }
    function Reset-Table {
        $table.Clear()
        $table['stage/resources.pri']=$pri; $table['stage/App.xbf']=$app; $table['stage/Desk.xbf']=$desk
        $table['check/resources.pri']=$pri; $table['check/App.xbf']=$app; $table['check/Desk.xbf']=$desk
        $table['art/bin/Samdive/App.xbf']=$app; $table['art/obj/Samdive/App.xbf']=$app
        $table['art/obj/Samdive/Desk.xbf']=$desk
        $table['art/obj/Samdive/pri-1/resources.pri']=$pri
        $table['art/obj/Samdive/pri-1/files/App.xbf']=$app; $table['art/obj/Samdive/pri-1/files/Desk.xbf']=$desk
        # An index produced by the ordinary build is a different file and is not the candidate.
        $table['art/bin/Samdive/resources.pri']=$other
    }
    function Refused([scriptblock]$Work,[string]$What) {
        $failed=$false
        try { & $Work } catch { $failed=$true }
        if (!$failed) { throw "Resource check missed: $What" }
    }
    Reset-Table
    $published=Get-ResourceDigests stage
    if ($published.Count -ne 3 -or $published['resources.pri'] -ne $pri -or $published['App.xbf'] -ne $app -or $published['Desk.xbf'] -ne $desk) { throw 'Wrong digests' }
    Assert-ResourceCandidates $published art
    Assert-SameResources $published (Get-ResourceDigests stage) 'before packing'
    Assert-SameResources $published (Get-ResourceDigests check) 'after unpacking'
    foreach ($name in 'resources.pri','App.xbf','Desk.xbf') {
        # Missing or empty resource.
        Reset-Table; $table.Remove("stage/$name")
        Refused { Get-ResourceDigests stage } "missing $name"
        Reset-Table; $table["stage/$name"]=$empty
        Refused { Get-ResourceDigests stage } "empty $name"
        # Changed between publish and pack, or between pack and unpack.
        Reset-Table; $table["stage/$name"]=$other
        Refused { Assert-SameResources $published (Get-ResourceDigests stage) 'before packing' } "changed before packing $name"
        Reset-Table; $table["check/$name"]=$other
        Refused { Assert-SameResources $published (Get-ResourceDigests check) 'after unpacking' } "changed after unpacking $name"
    }
    Refused { Assert-SameResources $published @{'resources.pri'=$pri;'App.xbf'=$app} 'short' } 'incomplete set'
    Refused { Assert-SameResources $published $null 'null' } 'null set'
    # A build candidate that is not the published page, or no candidate at all.
    Reset-Table; $table['art/bin/Samdive/App.xbf']=$other
    Refused { Assert-ResourceCandidates $published art } 'divergent page candidate'
    Reset-Table; $table.Remove('art/obj/Samdive/Desk.xbf'); $table.Remove('art/obj/Samdive/pri-1/files/Desk.xbf')
    Refused { Assert-ResourceCandidates $published art } 'no page candidate'
    # Only the copies taken back into the pri work directory exist: they prove nothing.
    foreach ($name in 'App.xbf','Desk.xbf') {
        Reset-Table; $table.Remove("art/bin/Samdive/$name"); $table.Remove("art/obj/Samdive/$name")
        if (!$table.ContainsKey("art/obj/Samdive/pri-1/files/$name")) { throw 'Fixture lost the copy' }
        Refused { Assert-ResourceCandidates $published art } "only the copied-back $name"
    }
    # A matching page in another project's output, or directly under bin or obj, is not this application's.
    foreach ($elsewhere in 'art/obj/Pilot/App.xbf','art/bin/App.xbf','art/publish/Samdive/App.xbf','art/obj/Samdive/pri-9/App.xbf') {
        Reset-Table; $table.Remove('art/bin/Samdive/App.xbf'); $table.Remove('art/obj/Samdive/App.xbf'); $table[$elsewhere]=$app
        Refused { Assert-ResourceCandidates $published art } "page only at $elsewhere"
    }
    # One independent output is enough, in either directory, and a deeper pivot directory is fine.
    Reset-Table; $table.Remove('art/bin/Samdive/App.xbf')
    Assert-ResourceCandidates $published art
    Reset-Table; $table.Remove('art/obj/Samdive/App.xbf'); $table.Remove('art/bin/Samdive/App.xbf'); $table['art/bin/Samdive/release_win-x64/App.xbf']=$app
    Assert-ResourceCandidates $published art
    # A copy that differs from the published page is refused even though it is only a copy.
    Reset-Table; $table['art/obj/Samdive/pri-1/files/Desk.xbf']=$other
    Refused { Assert-ResourceCandidates $published art } 'divergent copy'
    # The generated index must sit in the application's own intermediate directory.
    Reset-Table; $table.Remove('art/obj/Samdive/pri-1/resources.pri'); $table['art/obj/Pilot/pri-1/resources.pri']=$pri
    Refused { Assert-ResourceCandidates $published art } 'index generated elsewhere'
    Refused { Get-ArtifactSegments art 'other/obj/Samdive/App.xbf' } 'path outside the build output'
    Refused { Get-ArtifactSegments art 'art' } 'the build output itself'
    Refused { Get-ArtifactSegments art 'artful/App.xbf' } 'sibling with the same prefix'
    if (((Get-ArtifactSegments art 'art/obj/Samdive/App.xbf') -join '|') -ne 'obj|Samdive|App.xbf') { throw 'Wrong segments' }
    # The published index is not the generated one, the generated one is missing, or there are two.
    Reset-Table; $table['art/obj/Samdive/pri-1/resources.pri']=$other
    Refused { Assert-ResourceCandidates $published art } 'index from another candidate path'
    Reset-Table; $table.Remove('art/obj/Samdive/pri-1/resources.pri')
    Refused { Assert-ResourceCandidates $published art } 'no generated index'
    Reset-Table; $table['art/obj/Samdive/pri-2/resources.pri']=$pri
    Refused { Assert-ResourceCandidates $published art } 'two generated indexes'
}
Write-Output 'Synthetic package gate tests passed'
