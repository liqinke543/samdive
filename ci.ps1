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
    $toolCode = $LASTEXITCODE
    if ($null -eq $toolCode -or $toolCode -ne 0) { throw "$Tool failed ($toolCode)" }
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
if (Test-Path -LiteralPath $run) { throw 'Build path already exists' }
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
        if ($project -eq 'CrossApp/CrossApp.csproj' -and (Test-Path -LiteralPath "$run/artifacts/bin/CrossApp") -and @(Get-ChildItem -LiteralPath "$run/artifacts/bin/CrossApp" -Recurse -File -Force).Count -ne 0) { throw 'Stale apphost' }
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
function Test-CrossAppResult([int]$Code,[string]$OutText,[string]$ErrorText,[bool]$Lifecycle) {
    $expected = if ($Lifecycle) { "PASS 30 lifecycle cases`r`n" } else { "PASS 45 synthetic cases`r`n" }
    return ($Code -eq 0 -and $ErrorText.Length -eq 0 -and
        [string]::Equals($OutText,$expected,[StringComparison]::Ordinal))
}
foreach ($life in @($false,$true)) {
    $pass = if ($life) { "PASS 30 lifecycle cases`r`n" } else { "PASS 45 synthetic cases`r`n" }
    if (!(Test-CrossAppResult 0 $pass '' $life) -or
        (Test-CrossAppResult 1 $pass '' $life) -or
        (Test-CrossAppResult 0 $pass 'error' $life) -or
        (Test-CrossAppResult 0 ($pass+$pass) '' $life) -or
        (Test-CrossAppResult 0 $pass.TrimEnd() '' $life) -or
        (Test-CrossAppResult 0 '' '' $life)) { throw 'CrossApp result check failed' }
    foreach ($stale in @('20 synthetic','34 synthetic','7 lifecycle','12 lifecycle','17 lifecycle','26 lifecycle')) {
        if (Test-CrossAppResult 0 "PASS $stale cases`r`n" '' $life) { throw 'Accepted obsolete result' }
    }
}
# Run only from fresh, local build output. No inherited runner variables or stdin.
function Assert-LocalPath([string]$ItemPath) {
    if ($ItemPath -notmatch '^[A-Za-z]:[\\/]') { throw 'Expected local path' }
    $full = [IO.Path]::GetFullPath($ItemPath)
    $part = [IO.Path]::GetPathRoot($full)
    foreach ($segment in $full.Substring($part.Length).Split([char]92)) {
        $part = Join-Path $part $segment
        if ([IO.File]::GetAttributes($part) -band [IO.FileAttributes]::ReparsePoint) { throw 'Linked component' }
    }
    $node = Get-Item -LiteralPath $ItemPath -Force -ErrorAction Stop
    while ($null -ne $node) {
        if ($node.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw 'Unexpected link' }
        if ($node -is [IO.DirectoryInfo]) { $node = $node.Parent } else { $node = $node.Directory }
    }
}
function Assert-LabStopped {
    $left = [Diagnostics.Process]::GetProcessesByName('CrossApp')
    try {
        foreach ($item in $left) {
            if (!$item.HasExited) { throw 'CrossApp process present' }
        }
    } finally { foreach ($item in $left) { $item.Dispose() } }
}
$binRoot = [IO.Path]::GetFullPath("$PSScriptRoot/$run/artifacts/bin/CrossApp")
Assert-LocalPath $binRoot
$labDir = $lab[0].DirectoryName
if (![string]::Equals([IO.Path]::GetDirectoryName($labDir),$binRoot,[StringComparison]::OrdinalIgnoreCase)) { throw 'Unexpected output directory' }
$dotnetRoot = Join-Path ([Environment]::GetFolderPath('ProgramFiles')) 'dotnet'
$cli = Join-Path $dotnetRoot 'dotnet.exe'
Assert-LocalPath $cli
$isolated = (New-Item -ItemType Directory -Path "$PSScriptRoot/$run/synthetic").FullName
Assert-LocalPath $isolated
$files = @('CrossApp.exe','CrossApp.dll','CrossApp.runtimeconfig.json','CrossApp.deps.json','Core.dll')
foreach ($file in $files) {
    $source = Join-Path $labDir $file
    Assert-LocalPath $source
    $dest = Join-Path $isolated $file
    [IO.File]::Copy($source,$dest,$false)
    Assert-LocalPath $dest
    if ((Get-FileHash -LiteralPath $source).Hash -cne (Get-FileHash -LiteralPath $dest).Hash) { throw 'Copy mismatch' }
}
function Invoke-CrossAppSuite([bool]$Lifecycle) {
    Assert-LabStopped
    Assert-LocalPath $isolated
    Assert-LocalPath $cli
    if (@(Get-ChildItem -LiteralPath $isolated -Force).Count -ne $files.Count) { throw 'Unexpected runtime file' }
    foreach ($file in $files) {
        $dest = Join-Path $isolated $file
        Assert-LocalPath (Join-Path $labDir $file)
        Assert-LocalPath $dest
        if ((Get-FileHash -LiteralPath $dest).Hash -cne (Get-FileHash -LiteralPath (Join-Path $labDir $file)).Hash) { throw 'Runtime file changed' }
    }

    try {
        $actual = [CrossCheck]::Run($isolated,$dotnetRoot,$Lifecycle)
        if (!(Test-CrossAppResult $actual.Code $actual.OutText $actual.ErrorText $Lifecycle)) { throw 'CrossApp result rejected' }
        Write-Output $actual.OutText.TrimEnd()
    } finally { Assert-LabStopped }
}
Add-Type -TypeDefinition @'
using System;
using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

public static class CrossCheck {
    [StructLayout(LayoutKind.Sequential)]
    struct Limits {
        public long ProcessTime,JobTime;
        public uint Flags;
        public nuint Min,Max;
        public uint Active;
        public nuint Affinity;
        public uint Priority,Category;
        public ulong Reads,Writes,Other,ReadBytes,WriteBytes,OtherBytes;
        public nuint ProcessMemory,JobMemory,PeakProcess,PeakJob;
    }
    [StructLayout(LayoutKind.Sequential)]
    struct Accounting {
        public long User,Kernel,PeriodUser,PeriodKernel;
        public uint Faults,Total,Active,Terminated;
    }
    [StructLayout(LayoutKind.Sequential)]
    struct StartupEx {
        public uint Size;
        public nint Reserved,Desktop,Title;
        public uint X,Y,Width,Height,Cols,Rows,Fill,Flags;
        public ushort Show,ReservedSize;
        public nint ReservedBytes,Input,Output,Error,Attributes;
    }
    [StructLayout(LayoutKind.Sequential)]
    struct Created { public nint Process,Thread; public uint Pid,Tid; }
    const string Kernel="kernel32.dll";
    [DllImport(Kernel)] static extern SafeFileHandle CreateJobObjectW(nint attributes,nint name);
    [DllImport(Kernel)] static extern bool SetInformationJobObject(SafeFileHandle job,int kind,ref Limits limits,uint size);
    [DllImport(Kernel)] static extern bool QueryInformationJobObject(SafeFileHandle job,int kind,out Limits limits,uint size,out uint used);
    [DllImport(Kernel,EntryPoint="QueryInformationJobObject")] static extern bool QueryCounts(SafeFileHandle job,int kind,out Accounting counts,uint size,out uint used);
    [DllImport(Kernel)] static extern bool IsProcessInJob(SafeProcessHandle process,SafeFileHandle job,out bool inside);
    [DllImport(Kernel)] static extern bool InitializeProcThreadAttributeList(nint list,int count,int flags,ref nuint size);
    [DllImport(Kernel)] static extern bool UpdateProcThreadAttribute(nint list,uint flags,nuint attribute,nint value,nuint size,nint old,nint returned);
    [DllImport(Kernel)] static extern void DeleteProcThreadAttributeList(nint list);
    [DllImport(Kernel,CharSet=CharSet.Unicode,ExactSpelling=true)]
    static extern bool CreateProcessW(string file,StringBuilder command,nint processSecurity,nint threadSecurity,
        bool inherit,uint flags,nint environment,string directory,ref StartupEx startup,out Created created);
    [DllImport(Kernel)] static extern bool TerminateProcess(SafeProcessHandle process,uint code);
    [DllImport(Kernel)] static extern uint ResumeThread(SafeFileHandle thread);
    [DllImport(Kernel)] static extern bool TerminateJobObject(SafeFileHandle job,uint code);
    [DllImport(Kernel)] static extern uint WaitForSingleObject(SafeProcessHandle process,uint milliseconds);
    [DllImport(Kernel)] static extern bool GetExitCodeProcess(SafeProcessHandle process,out uint code);
    const uint KillOnClose=0x2000, ActiveLimit=8, Suspended=4, Extended=0x80000, NoWindow=0x08000000;
    const uint JobList=0x0002000D;
    public sealed class Result {
        public uint Code;
        public string OutText,ErrorText;
    }
    static void Check(bool valid) {
        if (!valid) throw new InvalidOperationException("CrossApp containment or time check failed");
    }
    static Accounting Counts(SafeFileHandle job) {
        uint size=(uint)Marshal.SizeOf<Accounting>();
        Check(QueryCounts(job,1,out var counts,size,out var used) && used==size);
        return counts;
    }
    static int Remaining(Stopwatch clock) {
        long left=45000-clock.ElapsedMilliseconds;
        Check(left>0);
        return (int)left;
    }
    static Task<string> Capture(Stream pipe) {
        return Task.Factory.StartNew(()=>{
            byte[] buffer=new byte[257];
            int count=0;
            while (true) {
                int read=pipe.Read(buffer,count,buffer.Length-count);
                if (read==0) return Encoding.ASCII.GetString(buffer,0,count);
                count+=read;
                Check(count<=256);
            }
        },CancellationToken.None,TaskCreationOptions.LongRunning,TaskScheduler.Default);
    }
    static nint Client(AnonymousPipeServerStream pipe) =>
        new IntPtr(long.Parse(pipe.GetClientHandleAsString(),System.Globalization.CultureInfo.InvariantCulture));

    public static Result Run(string directory,string runtime,bool lifecycle) {
        var clock=Stopwatch.StartNew();
        Check(IntPtr.Size==8 && Marshal.SizeOf<Limits>()==144 && Marshal.SizeOf<StartupEx>()==112);
        string file=Path.Combine(directory,"CrossApp.exe");
        string root=Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        Check(Path.IsPathFullyQualified(root) && Path.IsPathFullyQualified(runtime) && Path.IsPathFullyQualified(file));
        var cmd=new StringBuilder("\""+file+"\" "+(lifecycle ? "--test-lifecycle" : "--test"));
        // New environment block, no parent environment, no PATH or runner secrets.
        string block=$"DOTNET_CLI_TELEMETRY_OPTOUT=1\0DOTNET_EnableDiagnostics=0\0DOTNET_ROOT_X64={runtime}\0SystemRoot={root}\0\0";
        using var job=CreateJobObjectW(0,0);
        Limits limits=new Limits{Flags=KillOnClose|ActiveLimit,Active=lifecycle ? 3u : 1u};
        uint size=(uint)Marshal.SizeOf<Limits>();
        Check(!job.IsInvalid && SetInformationJobObject(job,9,ref limits,size));
        Check(QueryInformationJobObject(job,9,out var actual,size,out var used) &&
              used==size && actual.Flags==limits.Flags && actual.Active==limits.Active);
        using var input=new AnonymousPipeServerStream(PipeDirection.Out,HandleInheritability.Inheritable);
        using var output=new AnonymousPipeServerStream(PipeDirection.In,HandleInheritability.Inheritable);
        using var error=new AnonymousPipeServerStream(PipeDirection.In,HandleInheritability.Inheritable);
        nuint bytes=0;
        InitializeProcThreadAttributeList(0,2,0,ref bytes);
        Check(bytes>0 && bytes<=65536);
        nint attrs=Marshal.AllocHGlobal((int)bytes);
        nint slots=Marshal.AllocHGlobal(4*IntPtr.Size);
        nint env=Marshal.StringToHGlobalUni(block);
        bool initialized=false,created=false,verified=false;
        try {
            initialized=InitializeProcThreadAttributeList(attrs,2,0,ref bytes);
            Check(initialized);
            StartupEx start=new StartupEx{Size=(uint)Marshal.SizeOf<StartupEx>(),Attributes=attrs,
                Flags=0x100,Input=Client(input),Output=Client(output),Error=Client(error)};
            Marshal.WriteIntPtr(slots,job.DangerousGetHandle());
            Marshal.WriteIntPtr(slots,8,start.Input);
            Marshal.WriteIntPtr(slots,16,start.Output);
            Marshal.WriteIntPtr(slots,24,start.Error);
            Check(UpdateProcThreadAttribute(attrs,0,JobList,slots,8,0,0));
            Check(UpdateProcThreadAttribute(attrs,0,0x20002,slots+8,24,0,0)); // stdio only
            Check(CreateProcessW(file,cmd,0,0,true,Suspended|Extended|NoWindow|0x400,env,directory,ref start,out var child));
            created=true;
            using var process=new SafeProcessHandle(child.Process,true);
            using var thread=new SafeFileHandle(child.Thread,true);
            if (!IsProcessInJob(process,job,out var member) || !member) {
                Check(TerminateProcess(process,91) && WaitForSingleObject(process,2000)==0);
                throw new InvalidOperationException("Job membership unavailable");
            }
            Check(Counts(job).Active==1 && Counts(job).Total==1);
            input.DisposeLocalCopyOfClientHandle();
            input.Dispose();
            output.DisposeLocalCopyOfClientHandle();
            error.DisposeLocalCopyOfClientHandle();
            var stdout=Capture(output);
            var stderr=Capture(error);
            Remaining(clock);
            Check(ResumeThread(thread)==1);
            Check(WaitForSingleObject(process,(uint)Remaining(clock))==0);
            Check(GetExitCodeProcess(process,out var code));
            Check(Task.WaitAll(new Task[]{stdout,stderr},Remaining(clock)));
            // No cleanup-assisted pass. Include short-lived descendants in the total.
            var counts=Counts(job);
            Check(counts.Active==0 && counts.Total==(lifecycle ? 30u : 1u));
            Remaining(clock);
            verified=true;
            return new Result{Code=code,OutText=stdout.Result,ErrorText=stderr.Result};
        } finally {
            try {
                if (created && !verified) {
                    Check(TerminateJobObject(job,91));
                    var cleanup=Stopwatch.StartNew();
                    while (Counts(job).Active!=0 && cleanup.ElapsedMilliseconds<2000) Thread.Sleep(10);
                    Check(Counts(job).Active==0);
                }
            } finally {
                if (initialized) DeleteProcThreadAttributeList(attrs);
                Marshal.FreeHGlobal(env);
                Marshal.FreeHGlobal(slots);
                Marshal.FreeHGlobal(attrs);
                GC.KeepAlive(job);
            }
        }
    }
}
'@
Invoke-CrossAppSuite $false
Invoke-CrossAppSuite $true
& "$PSScriptRoot/Tests/Package.Tests.ps1"
if (!$?) { throw 'Package checks failed' }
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
