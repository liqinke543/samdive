param([string]$Thumbprint, [string]$OfflineFeed,[Parameter(Mandatory)][version]$PreviousVersion,[switch]$PrepareLocks)
$ErrorActionPreference='Stop'
Set-Location $PSScriptRoot
$env:DOTNET_CLI_TELEMETRY_OPTOUT='1'
$env:DOTNET_SKIP_FIRST_TIME_EXPERIENCE='1'
$env:DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE='true'
function Invoke-Checked {
    param([string]$Tool,[string[]]$Arguments)
    & $Tool @Arguments
    if ($LASTEXITCODE -ne 0) { throw "$Tool failed ($LASTEXITCODE)" }
}
$run="build/run-"+[guid]::NewGuid().ToString('N')
. "$PSScriptRoot/PackageChecks.ps1"
# Validate every input first. Nothing is compiled, executed or restored before this point.
Assert-PreviousVersion $PreviousVersion
Assert-OfflineFeed $OfflineFeed
$stage="$run/package"
$env:NUGET_PACKAGES="$PSScriptRoot/$run/nuget"
$env:NUGET_HTTP_CACHE_PATH="$PSScriptRoot/$run/http"
$projects=@('Tests/Tests.csproj','Pilot/Pilot.csproj','App/Samdive.csproj')
$artifacts=@("--artifacts-path","$PSScriptRoot/$run/artifacts")
$restore=@('-p:NuGetAudit=false','--use-lock-file','--no-http-cache','-p:DisableImplicitNuGetFallbackFolder=true','--source',$OfflineFeed)+$artifacts
if ($PrepareLocks) {
    # Restore only: no compiler, no native test program, no DLL and no managed build.
    foreach ($project in $projects) { Invoke-Checked dotnet (@('restore',$project)+$restore) }
    Write-Output 'Locks generated for review only'
    return
}
New-Item -ItemType Directory "$stage/Assets" | Out-Null
Invoke-Checked cl @('/nologo','/std:c++17','/EHsc','/W4','/WX','/MT','Native/test.cpp',"/Fo$run/test.obj","/Fe$run/test.exe")
Invoke-Checked "$run/test.exe" @()
Invoke-Checked cl @('/nologo','/std:c++17','/EHsc','/MT','/LD','Native/gate.cpp',"/Fo$run/gate.obj","/Fe$run/SamdiveGate.dll",'/link',"/IMPLIB:$run/gate.lib")
$gate=(Resolve-Path "$run/SamdiveGate.dll").Path
# Core records this digest and refuses to load any other file as the gate.
$gateHash=(Get-FileHash $gate -Algorithm SHA256).Hash
$common=@("-p:GateFile=$gate","-p:GateHash=$gateHash")+$artifacts
$restore+=$common+'--locked-mode'
foreach ($project in $projects) {
    Invoke-Checked dotnet (@('restore',$project)+$restore)
    if ($project -like 'Tests/*') {
        Invoke-Checked dotnet (@('build',$project,'-c','Release','--no-restore')+$common)
    } else {
        $destination=if($project -like 'Pilot/*'){"$stage/Pilot"}else{$stage}
        Invoke-Checked dotnet (@('publish',$project,'-c','Release','--no-restore','--self-contained','true','-o',$destination,'-p:DebugType=None','-p:DebugSymbols=false')+$common)
    }
}
Assert-Payload $stage
if ((Get-FileHash $gate).Hash -ne (Get-FileHash "$stage/SamdiveGate.dll").Hash) { throw 'DLL hash mismatch' }
$test=(Get-ChildItem "$run/artifacts/bin/Tests" -Recurse -Filter Tests.dll | Select-Object -First 1).FullName
# Clean child processes first: nothing has loaded the gate, so each one exercises the real
# application-directory lookup and the pre-load checks. A missing or altered DLL must be refused.
foreach ($case in @('default','missing','altered')) {
    $probe="$PSScriptRoot/$run/probe-$case"
    Copy-Item -LiteralPath (Split-Path $test) -Destination $probe -Recurse
    if ($case -ne 'missing') { Copy-Item -LiteralPath "$stage/SamdiveGate.dll" -Destination $probe }
    if ($case -eq 'altered') {
        $bytes=[System.IO.File]::ReadAllBytes("$probe/SamdiveGate.dll")
        $bytes[$bytes.Length-1]=$bytes[$bytes.Length-1] -bxor 1
        [System.IO.File]::WriteAllBytes("$probe/SamdiveGate.dll",$bytes)
    }
    Invoke-Checked dotnet @("$probe/Tests.dll",$(if($case -eq 'default'){'--gate-default'}else{'--gate-refused'}))
}
Invoke-Checked dotnet @($test,(Resolve-Path "$stage/SamdiveGate.dll").Path)
& "$PSScriptRoot/Tests/Package.Tests.ps1"
[xml]$manifest=Get-Content -Raw -Encoding UTF8 AppxManifest.xml
if ($PreviousVersion -lt [version]'0.1.0.0' -or $PreviousVersion.Build -ge 65535) { throw 'Invalid previous version' }
$manifest.Package.Identity.Version="$($PreviousVersion.Major).$($PreviousVersion.Minor).$($PreviousVersion.Build+1).0"
$manifest.Save("$PSScriptRoot/$stage/AppxManifest.xml")
Add-Type -AssemblyName System.Drawing
foreach($size in @(44,150,50)) {
    $name=if($size -eq 50){'StoreLogo'}else{"Square$size"}
    $img=[System.Drawing.Bitmap]::new($size,$size)
    $g=[System.Drawing.Graphics]::FromImage($img)
    $g.Clear([System.Drawing.Color]::FromArgb(9,100,82))
    $g.SmoothingMode='AntiAlias'
    $font=[System.Drawing.Font]::new('Segoe UI',[single]($size*0.48),[System.Drawing.FontStyle]::Bold)
    $g.DrawString('S',$font,[System.Drawing.Brushes]::White,[single]($size*0.21),[single]($size*0.06))
    $img.Save("$PSScriptRoot/$stage/Assets/$name.png",[System.Drawing.Imaging.ImageFormat]::Png)
    $font.Dispose(); $g.Dispose(); $img.Dispose()
}
Invoke-Checked MakeAppx.exe @('pack','/d',$stage,'/p',"$run/Samdive.msix")
Invoke-Checked MakeAppx.exe @('unpack','/p',"$run/Samdive.msix",'/d',"$run/check")
Assert-Payload "$run/check"
[xml]$actual=Get-Content -Raw -Encoding UTF8 "$run/check/AppxManifest.xml"
foreach ($field in @('Name','Publisher','Version','ProcessorArchitecture')) {
    if ($actual.Package.Identity.$field -cne $manifest.Package.Identity.$field) { throw "Wrong identity $field" }
}
if ((Get-FileHash "$run/check/SamdiveGate.dll").Hash -ne (Get-FileHash $gate).Hash) { throw 'Packed gate mismatch' }
if ($Thumbprint) {
    Invoke-Checked SignTool.exe @('sign','/fd','SHA256','/sha1',$Thumbprint,"$run/Samdive.msix")
    Invoke-Checked SignTool.exe @('verify','/pa',"$run/Samdive.msix")
} else { throw 'Unsigned intermediate only. No deployment.' }
Get-FileHash "$run/Samdive.msix" -Algorithm SHA256
Get-ChildItem $stage -File -Recurse | Get-FileHash -Algorithm SHA256 | Export-Csv "$run/files.csv" -NoTypeInformation
Write-Output $run
