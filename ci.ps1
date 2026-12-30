# Synthetic CI only. Never sign, install or launch either application.
[version]$PreviousVersion = '0.1.0.0' # fixture, not an upgrade claim
$ErrorActionPreference='Stop'
Set-Location $PSScriptRoot
$env:DOTNET_CLI_TELEMETRY_OPTOUT='1'
$env:DOTNET_SKIP_FIRST_TIME_EXPERIENCE='1'
$env:DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE='true'
function Invoke-Checked {
    param([string]$Tool,[string[]]$Arguments)
    Assert-UniqueOptions $Arguments
    & $Tool @Arguments
    if ($LASTEXITCODE -ne 0) { throw "$Tool failed ($LASTEXITCODE)" }
}
$run="build/run-"+[guid]::NewGuid().ToString('N')
. "$PSScriptRoot/PackageChecks.ps1"
# Validate every input first. Nothing is compiled, executed or restored before this point.
Assert-PreviousVersion $PreviousVersion
# Use the installed Windows SDK only within this CI process and its children.
$pf86 = [Environment]::GetFolderPath([Environment+SpecialFolder]::ProgramFilesX86)
if (!$pf86 -or ![IO.Path]::IsPathFullyQualified($pf86)) { throw 'Cannot locate Program Files (x86).' }
$kits = Join-Path $pf86 'Windows Kits\10\bin'
if (!(Test-Path -LiteralPath $kits -PathType Container)) { throw "Windows SDK bin directory missing: $kits" }
$sdkBin = $null
$versions = Get-ChildItem -LiteralPath $kits -Directory |
    Where-Object { $_.Name -match '^10\.0\.\d+\.\d+$' -and [version]$_.Name -ge [version]'10.0.26100.0' } |
    Sort-Object { [version]$_.Name } -Descending
foreach ($versionDir in $versions) {
    $bin = Join-Path $versionDir.FullName 'x64'
    if ((Test-Path -LiteralPath (Join-Path $bin 'MakePri.exe') -PathType Leaf) -and
        (Test-Path -LiteralPath (Join-Path $bin 'MakeAppx.exe') -PathType Leaf)) {
        $sdkBin = $bin
        break
    }
}
if (!$sdkBin) { throw "Missing x64 MakePri.exe or MakeAppx.exe in Windows SDK 10.0.26100.0 or later under $kits" }
$env:Path = "$sdkBin;$env:Path"
function Test-SdkToolPaths([string]$ExpectedPath, [string[]]$Candidates) {
    if ($null -eq $Candidates -or $Candidates.Count -eq 0 -or ![IO.Path]::IsPathFullyQualified($ExpectedPath)) { return $false }
    $canonical = [IO.Path]::GetFullPath($ExpectedPath)
    foreach ($candidate in $Candidates) {
        if ([string]::IsNullOrWhiteSpace($candidate) -or ![IO.Path]::IsPathFullyQualified($candidate)) { return $false }
        $actual = [IO.Path]::GetFullPath($candidate)
        if (![StringComparer]::OrdinalIgnoreCase.Equals($canonical, $actual)) { return $false }
    }
    return $true
}
foreach ($toolName in 'MakePri.exe','MakeAppx.exe') {
    $expected = Join-Path $sdkBin $toolName
    # Exercise the exact comparison without executing any test path.
    $versionRoot = [IO.Path]::GetDirectoryName($sdkBin)
    $duplicate = $versionRoot + '\\x64\' + $toolName.ToLowerInvariant()
    $wrong = Join-Path $versionRoot "x86\$toolName"
    if (!(Test-SdkToolPaths $expected @($expected)) -or
        !(Test-SdkToolPaths $expected @($expected.ToLowerInvariant(), $duplicate)) -or
        (Test-SdkToolPaths $expected @()) -or
        (Test-SdkToolPaths $expected @($toolName)) -or
        (Test-SdkToolPaths $expected @($wrong)) -or
        (Test-SdkToolPaths $expected @($wrong, $expected)) -or
        (Test-SdkToolPaths $expected @($expected, $wrong))) {
        throw "SDK path comparison self-test failed for $toolName"
    }
    $first = Get-Command -Name $toolName -ErrorAction Stop | Select-Object -First 1
    if ($first.CommandType -ne 'Application') {
        throw "Non-application command takes precedence over $toolName"
    }
    $commands = @(Get-Command -Name $toolName -CommandType Application -All -ErrorAction Stop)
    $paths = @($commands | ForEach-Object { $_.Path })
    if (!(Test-SdkToolPaths $expected $paths)) {
        throw "Expected only $expected but found: $($paths -join ' | ')"
    }
    Write-Output "Windows SDK tool: $expected ($($paths.Count) matching entries)"
}
$stage="$run/package"
$env:NUGET_PACKAGES="$PSScriptRoot/$run/nuget"
$env:NUGET_HTTP_CACHE_PATH="$PSScriptRoot/$run/http"
$artifacts=@("--artifacts-path","$PSScriptRoot/$run/artifacts")
New-Item -ItemType Directory "$stage/Assets" | Out-Null
Invoke-Checked cl @('/nologo','/std:c++17','/EHsc','/W4','/WX','/MT','Native/test.cpp',"/Fo$run/test.obj","/Fe$run/test.exe")
Invoke-Checked "$run/test.exe" @()
Invoke-Checked cl @('/nologo','/std:c++17','/EHsc','/MT','/LD','Native/gate.cpp',"/Fo$run/gate.obj","/Fe$run/SamdiveGate.dll",'/link',"/IMPLIB:$run/gate.lib")
$gate=(Resolve-Path "$run/SamdiveGate.dll").Path
# Core records this digest and refuses to load any other file as the gate.
$gateHash=(Get-FileHash $gate -Algorithm SHA256).Hash
$common=@("-p:GateFile=$gate","-p:GateHash=$gateHash")+$artifacts

$projects=@('Tests/Tests.csproj','Pilot/Pilot.csproj','App/Samdive.csproj','CrossApp/CrossApp.csproj')
$restore=@('--configfile','NuGet.Config','--use-lock-file','--no-http-cache','-p:DisableImplicitNuGetFallbackFolder=true','-p:NuGetAudit=true','-p:NuGetAuditMode=all','-p:TreatWarningsAsErrors=true','-p:Configuration=Release')+$common
Invoke-Checked dotnet @('--version')
foreach ($project in $projects) {
    Invoke-Checked dotnet (@('restore',$project)+$restore)
}
$feed=(New-Item -ItemType Directory "$run/feed").FullName
Assert-OfflineFeed $feed
$inventory=foreach ($pkg in Get-ChildItem $env:NUGET_PACKAGES -Recurse -File -Filter '*.nupkg') {
    Invoke-Checked dotnet @('nuget','verify',$pkg.FullName,'--all') | Out-Host
    $nuspec=@(Get-ChildItem $pkg.DirectoryName -File -Filter '*.nuspec')
    if ($nuspec.Count -ne 1) { throw 'Invalid package metadata' }
    [xml]$xml=Get-Content -LiteralPath $nuspec[0].FullName -Raw
    $meta=$xml.package.metadata
    $license=$meta.SelectSingleNode("*[local-name()='license']")
    if (!$license -and !$meta.licenseUrl) { throw "Missing license: $($pkg.Name)" }
    Copy-Item -LiteralPath $pkg.FullName -Destination $feed
    [pscustomobject]@{Id=$meta.id;Version=$meta.version;Kind=$license.type;License=$license.InnerText;Url=$meta.licenseUrl;SHA256=(Get-FileHash $pkg.FullName).Hash}
}
if (!$inventory) { throw 'Empty dependency inventory' }
$inventory | Export-Csv build/licenses.csv -NoTypeInformation
$env:NUGET_PACKAGES="$PSScriptRoot/$run/locked"
foreach ($project in $projects) {
    Invoke-Checked dotnet (@('restore',$project,'--source',$feed,'--locked-mode','--force')+$restore)
}
foreach ($name in 'App','Core','Pilot','Tests','CrossApp') {
    if (!(Test-Path "$name/packages.lock.json" -PathType Leaf)) { throw "Missing lock: $name" }
}
foreach ($project in $projects) {
    if ($project -like 'Tests/*' -or $project -eq 'CrossApp/CrossApp.csproj') {
        Invoke-Checked dotnet (@('build',$project,'-c','Release','--no-restore')+$common)
    } else {
        $destination=if($project -like 'Pilot/*'){"$stage/Pilot"}else{$stage}
        Invoke-Checked dotnet (@('publish',$project,'-c','Release','--no-restore','--self-contained','true','-o',$destination,'-p:DebugType=None','-p:DebugSymbols=false')+$common)
    }
}
Assert-Payload $stage
# The published resources must be the build's own outputs, and stay the same up to the package.
$resources=Get-ResourceDigests $stage
Assert-ResourceCandidates $resources "$PSScriptRoot/$run/artifacts"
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
# Run only the synthetic entry point. Require a unique build output and exact count.
$lab = @(Get-ChildItem -LiteralPath "$run/artifacts/bin/CrossApp" -File -Recurse -Filter CrossApp.dll)
if ($lab.Count -ne 1) { throw 'Expected one CrossApp assembly' }
function Test-CrossAppResult([int]$Code, [string]$OutText, [string]$ErrorText) {
    return ($Code -eq 0 -and $ErrorText.Length -eq 0 -and
        [string]::Equals($OutText, "PASS 45 synthetic cases`r`n", [StringComparison]::Ordinal))
}
$pass = "PASS 45 synthetic cases`r`n"
if (!(Test-CrossAppResult 0 $pass '') -or
    (Test-CrossAppResult 1 $pass '') -or
    (Test-CrossAppResult 0 $pass 'error') -or
    (Test-CrossAppResult 0 "PASS 20 synthetic cases`r`n" '') -or
    (Test-CrossAppResult 0 "PASS 34 synthetic cases`r`n" '') -or
    (Test-CrossAppResult 0 ($pass+$pass) '') -or
    (Test-CrossAppResult 0 '' '')) { throw 'CrossApp result check failed' }
$start = [Diagnostics.ProcessStartInfo]::new((Get-Command dotnet.exe -CommandType Application | Select-Object -First 1).Source)
$start.UseShellExecute = $false
$start.CreateNoWindow = $true
$start.RedirectStandardOutput = $true
$start.RedirectStandardError = $true
$start.ArgumentList.Add($lab[0].FullName)
$start.ArgumentList.Add('--test')
$watch = [Diagnostics.Stopwatch]::StartNew()
$child = [Diagnostics.Process]::Start($start)
try {
    $outTask = $child.StandardOutput.ReadToEndAsync()
    $errTask = $child.StandardError.ReadToEndAsync()
    if (!$child.WaitForExit(60000) -or
        ![Threading.Tasks.Task]::WaitAll([Threading.Tasks.Task[]]@($outTask,$errTask), [int][Math]::Max(0L,60000L-$watch.ElapsedMilliseconds)) -or
        $watch.ElapsedMilliseconds -ge 60000) { throw 'CrossApp timed out' }
    if (!(Test-CrossAppResult $child.ExitCode $outTask.Result $errTask.Result)) { throw 'CrossApp synthetic checks failed' }
    Write-Output $outTask.Result.TrimEnd()
} finally {
    if (!$child.HasExited) { $child.Kill($true) }
    $child.Dispose()
}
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
Assert-SameResources $resources (Get-ResourceDigests $stage) 'before packing'
Invoke-Checked MakeAppx.exe @('pack','/d',$stage,'/p',"$run/Samdive.msix")
Invoke-Checked MakeAppx.exe @('unpack','/p',"$run/Samdive.msix",'/d',"$run/check")
Assert-Payload "$run/check"
Assert-SameResources $resources (Get-ResourceDigests "$run/check") 'after unpacking'
[xml]$actual=Get-Content -Raw -Encoding UTF8 "$run/check/AppxManifest.xml"
foreach ($field in @('Name','Publisher','Version','ProcessorArchitecture')) {
    if ($actual.Package.Identity.$field -cne $manifest.Package.Identity.$field) { throw "Wrong identity $field" }
}
if ((Get-FileHash "$run/check/SamdiveGate.dll").Hash -ne (Get-FileHash $gate).Hash) { throw 'Packed gate mismatch' }

if (Test-Path "$run/check/AppxSignature.p7x") { throw 'Unexpected signature' }
(Get-FileHash "$run/Samdive.msix" -Algorithm SHA256).Hash | Set-Content build/unsigned.sha256 -Encoding ascii
Write-Output 'Unsigned intermediate checked. No deployment.'
