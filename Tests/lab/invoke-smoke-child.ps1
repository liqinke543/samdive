# Child host entry. Must be launched with Windows PowerShell 5.1 x64 -NoProfile -MTA.
param(
    [Parameter(Mandatory=$true)][ValidateSet('Original','Diagnostic','Candidate')][string]$Variant,
    [Parameter(Mandatory=$true)][string]$Version,
    [Parameter(Mandatory=$true)][string]$ExpectedDllSha256,
    [Parameter(Mandatory=$true)][string]$EtlPath,
    [Parameter(Mandatory=$true)][string]$SnapDir,
    [Parameter(Mandatory=$true)][string]$DetailPath,
    [Parameter(Mandatory=$true)][string]$SmokePath,
    [Parameter(Mandatory=$true)][string]$ReaderScript
)

$ErrorActionPreference = 'Stop'
. $ReaderScript
$reader = New-EtwTraceReader -EtlPath $EtlPath -SnapDir $SnapDir -DetailPath $DetailPath
& $SmokePath -IsolatedLab -Variant $Variant -Version ([version]$Version) -ExpectedDllSha256 $ExpectedDllSha256 -ReadTrace $reader
