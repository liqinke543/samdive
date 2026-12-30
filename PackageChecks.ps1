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
if ($PreviousVersion.Major -gt 65535 -or $PreviousVersion.Minor -gt 65535 -or
    $PreviousVersion.Build -lt 0 -or $PreviousVersion.Build -ge 65535 -or
    $PreviousVersion.Revision -lt 0 -or $PreviousVersion.Revision -gt 65535) { throw 'Invalid four-part version' }
}
