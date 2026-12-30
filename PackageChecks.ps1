function Assert-Payload([string]$Root) {
    foreach ($file in @('Samdive.exe','Samdive.dll','Samdive.runtimeconfig.json','Samdive.deps.json','Core.dll','Pilot/Pilot.exe','Pilot/Pilot.dll','Pilot/Pilot.runtimeconfig.json','Pilot/Pilot.deps.json','Pilot/coreclr.dll','Pilot/System.Windows.Forms.dll','SamdiveGate.dll','coreclr.dll','Microsoft.ui.xaml.dll','resources.pri','App.xbf','Desk.xbf')) {
        if (!(Test-Path -LiteralPath "$Root/$file" -PathType Leaf)) { throw "Missing $file" }
    }
}
# Inputs are checked before any compiler, test program or restore is started.
function Assert-OfflineFeed([string]$OfflineFeed) {
    if (!$OfflineFeed -or $OfflineFeed -notmatch '^[A-Za-z]:[\\/]' -or
        ([System.IO.DriveInfo]::new($OfflineFeed.Substring(0,3))).DriveType -ne 'Fixed' -or
        !(Test-Path -LiteralPath $OfflineFeed -PathType Container)) { throw 'Pass -OfflineFeed pointing to an approved local NuGet feed.' }
}
function Assert-PreviousVersion([version]$PreviousVersion) {
if ($PreviousVersion -lt [version]'0.1.0.0' -or $PreviousVersion.Major -gt 65535 -or $PreviousVersion.Minor -gt 65535 -or
    $PreviousVersion.Build -lt 0 -or $PreviousVersion.Build -ge 65535 -or
    $PreviousVersion.Revision -lt 0 -or $PreviousVersion.Revision -gt 65535) { throw 'Invalid four-part version' }
}
# One value per option in a single command line. A repeated option is refused, not left to the tool.
function Assert-UniqueOptions([string[]]$Arguments) {
    $seen=@{}
    foreach ($argument in $Arguments) {
        if ($argument -like '--*') {
            if ($seen.ContainsKey($argument)) { throw "Repeated option $argument" }
            $seen[$argument]=$true
        }
    }
}
# SHA-256 of the application resource index and both compiled pages at a payload root.
function Get-ResourceDigests([string]$Root) {
    $digests=@{}
    foreach ($name in 'resources.pri','App.xbf','Desk.xbf') {
        $path="$Root/$name"
        if (!(Test-Path -LiteralPath $path -PathType Leaf)) { throw "Missing $name" }
        $hash=(Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash
        # The second value is the digest of an empty file.
        if ($hash -notmatch '^[0-9A-Fa-f]{64}$' -or $hash -eq 'E3B0C44298FC1C149AFBF4C8996FB92427AE41E4649B934CA495991B7852B855') { throw "Empty or unreadable $name" }
        $digests[$name]=$hash
    }
    return $digests
}
function Assert-SameResources([hashtable]$Expected,[hashtable]$Actual,[string]$Stage) {
    if ($null -eq $Expected -or $null -eq $Actual -or $Expected.Count -ne 3 -or $Actual.Count -ne 3) { throw "Unexpected resource set $Stage" }
    foreach ($name in 'resources.pri','App.xbf','Desk.xbf') {
        if (!$Expected[$name] -or !$Actual[$name]) { throw "Missing digest for $name $Stage" }
        if ($Expected[$name] -ne $Actual[$name]) { throw "Resource $name changed $Stage" }
    }
}
# Path of a build output relative to the artifacts directory, as segments. Anything outside is refused.
function Get-ArtifactSegments([string]$Artifacts,[string]$Path) {
    $root=[IO.Path]::GetFullPath($Artifacts).TrimEnd('\','/')
    $full=[IO.Path]::GetFullPath($Path)
    if ($full.Length -le $root.Length+1 -or !$full.StartsWith($root,[StringComparison]::OrdinalIgnoreCase) -or '\/'.IndexOf($full[$root.Length]) -lt 0) { throw "Outside the build output: $Path" }
    return ,@($full.Substring($root.Length+1) -split '[\\/]')
}
# The compiled pages come from the application project's own output or intermediate directory
# (bin/Samdive or obj/Samdive under the artifacts directory). The pri-* work directory of the
# publish target only holds copies taken back from the publish directory: those copies must
# match, but they are not evidence of where the published page came from. Every same-named file
# in the build output must be the published file, at least one must be an independent build
# output, and the published index must be the single one generated in that work directory.
function Assert-ResourceCandidates([hashtable]$Published,[string]$Artifacts) {
    foreach ($name in 'App.xbf','Desk.xbf') {
        $independent=0
        foreach ($candidate in @(Get-ChildItem -LiteralPath $Artifacts -Recurse -File -Filter $name)) {
            if ((Get-FileHash -LiteralPath $candidate.FullName -Algorithm SHA256).Hash -ne $Published[$name]) { throw "Candidate differs from published ${name}: $($candidate.FullName)" }
            $segments=Get-ArtifactSegments $Artifacts $candidate.FullName
            $copied=@($segments | Where-Object { $_ -like 'pri-*' }).Count -ne 0
            if (!$copied -and $segments.Count -ge 3 -and ($segments[0] -eq 'bin' -or $segments[0] -eq 'obj') -and $segments[1] -eq 'Samdive') { $independent++ }
        }
        if ($independent -eq 0) { throw "No independent build output for $name" }
    }
    $generated=@(Get-ChildItem -LiteralPath $Artifacts -Recurse -File -Filter 'resources.pri' | Where-Object {
        $segments=Get-ArtifactSegments $Artifacts $_.FullName
        $segments.Count -ge 4 -and $segments[0] -eq 'obj' -and $segments[1] -eq 'Samdive' -and $segments[-2] -like 'pri-*' })
    if ($generated.Count -ne 1) { throw "Expected one generated resources.pri, found $($generated.Count)" }
    if ((Get-FileHash -LiteralPath $generated[0].FullName -Algorithm SHA256).Hash -ne $Published['resources.pri']) { throw 'Published resources.pri is not the generated index' }
}
