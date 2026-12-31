# Synthetic CI only. Never sign, install or launch either application.
[version]$PreviousVersion = '0.1.3.0' # fixture, not an upgrade claim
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

$projects=@('Tests/Tests.csproj','Pilot/Pilot.csproj','App/Samdive.csproj','CrossApp/CrossApp.csproj','LinkTests/LinkTests.csproj')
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
foreach ($name in 'App','Core','Pilot','Tests','CrossApp','Link','LinkTests') {
    if (!(Test-Path "$name/packages.lock.json" -PathType Leaf)) { throw "Missing lock: $name" }
}
foreach ($project in $projects) {
    if ($project -like 'Tests/*' -or $project -eq 'CrossApp/CrossApp.csproj' -or $project -eq 'LinkTests/LinkTests.csproj') {
        if ($project -eq 'CrossApp/CrossApp.csproj' -and (Test-Path -LiteralPath "$run/artifacts/bin/CrossApp") -and @(Get-ChildItem -LiteralPath "$run/artifacts/bin/CrossApp" -Recurse -File -Force).Count -ne 0) { throw 'Stale apphost' }
        Invoke-Checked dotnet (@('build',$project,'-c','Release','--no-restore')+$common)
    } else {
        $destination=if($project -like 'Pilot/*'){"$stage/Pilot"}else{$stage}
        Invoke-Checked dotnet (@('publish',$project,'-c','Release','--no-restore','--self-contained','true','-o',$destination,'-p:DebugType=None','-p:DebugSymbols=false')+$common)
    }
}
Assert-Payload $stage
# Test programs, and what the application does not use yet, stay out of the package.
function Assert-Unshipped([string]$Root) {
    if (@(Get-ChildItem -LiteralPath $Root -Recurse -File -Force | Where-Object { $_.Name -match '^(Samdive\.Link|LinkTests|CrossApp|Tests)\.' }).Count -ne 0) { throw 'Unshipped file in the package' }
}
Assert-Unshipped $stage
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
    $script:crossPhase = "preflight"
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
        $script:crossPhase = "launcher"
        $actual = [CrossCheck]::Run($isolated,$dotnetRoot,$Lifecycle)
        $script:crossPhase = "result"
        if (!(Test-CrossAppResult $actual.Code $actual.OutText $actual.ErrorText $Lifecycle)) { throw 'CrossApp result rejected' }
        Write-Output $actual.OutText.TrimEnd()
    } finally {
        try { Assert-LabStopped } catch { $script:crossPhase = "residual"; throw }
    }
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
    [DllImport(Kernel,SetLastError=true)] static extern SafeFileHandle CreateJobObjectW(nint attributes,nint name);
    [DllImport(Kernel,SetLastError=true)] static extern bool SetInformationJobObject(SafeFileHandle job,int kind,ref Limits limits,uint size);
    [DllImport(Kernel,SetLastError=true)] static extern bool QueryInformationJobObject(SafeFileHandle job,int kind,out Limits limits,uint size,out uint used);
    [DllImport(Kernel,SetLastError=true,EntryPoint="QueryInformationJobObject")] static extern bool QueryCounts(SafeFileHandle job,int kind,out Accounting counts,uint size,out uint used);
    [DllImport(Kernel,SetLastError=true)] static extern bool IsProcessInJob(SafeProcessHandle process,SafeFileHandle job,out bool inside);
    [DllImport(Kernel,SetLastError=true)] static extern bool InitializeProcThreadAttributeList(nint list,int count,int flags,ref nuint size);
    [DllImport(Kernel,SetLastError=true)] static extern bool UpdateProcThreadAttribute(nint list,uint flags,nuint attribute,nint value,nuint size,nint old,nint returned);
    [DllImport(Kernel,SetLastError=true)] static extern void DeleteProcThreadAttributeList(nint list);
    [DllImport(Kernel,SetLastError=true,CharSet=CharSet.Unicode,ExactSpelling=true)]
    static extern bool CreateProcessW(string file,StringBuilder command,nint processSecurity,nint threadSecurity,
        bool inherit,uint flags,nint environment,string directory,ref StartupEx startup,out Created created);
    [DllImport(Kernel,SetLastError=true)] static extern bool TerminateProcess(SafeProcessHandle process,uint code);
    [DllImport(Kernel,SetLastError=true)] static extern uint ResumeThread(SafeFileHandle thread);
    [DllImport(Kernel,SetLastError=true)] static extern bool TerminateJobObject(SafeFileHandle job,uint code);
    [DllImport(Kernel,SetLastError=true)] static extern uint WaitForSingleObject(SafeProcessHandle process,uint milliseconds);
    [DllImport(Kernel,SetLastError=true)] static extern bool GetExitCodeProcess(SafeProcessHandle process,out uint code);
    const uint KillOnClose=0x2000, ActiveLimit=8, Suspended=4, Extended=0x80000, DetachedProcess=0x00000008;
    const uint JobList=0x0002000D;
    public sealed class Result {
        public uint Code;
        public string OutText,ErrorText;
    }
    [DllImport(Kernel,SetLastError=true,EntryPoint="IsProcessInJob")]
    static extern bool InAnyJob(nint process,nint job,out bool inside);
    static nint Client(AnonymousPipeServerStream pipe) =>
        new IntPtr(long.Parse(pipe.GetClientHandleAsString(),System.Globalization.CultureInfo.InvariantCulture));

    sealed class PipeLog {
        readonly byte[] bytes=new byte[257];
        volatile int count;
        public int Count => count;
        public Task<string> Capture(Stream pipe) => Task.Factory.StartNew(()=>{
            while (true) {
                int read=pipe.Read(bytes,count,bytes.Length-count);
                if (read==0) return Text;
                count+=read;
                if (count>256) {
                    // Failure is irrevocable. Keep consuming into fixed scratch space:
                    // the writer must be able to exit before the parent waits for EOF.
                    byte[] discard=new byte[4096];
                    while (pipe.Read(discard,0,discard.Length)>0) { }
                    throw new InvalidDataException();
                }
            }
        },CancellationToken.None,TaskCreationOptions.LongRunning,TaskScheduler.Default);
        public string Text => Encoding.ASCII.GetString(bytes,0,count);
        public string LifecycleFault() {
            // Only the fixed first record is decoded. Never forward the CLR dump.
            const string kind=@"(?:System\.|Microsoft\.|Samdive\.CrossApp\.)[A-Za-z0-9_.+\x60]{1,128}|Unknown|Order";
            const string site=@"[A-Za-z0-9_.<>\x60]{1,96}";
            var m=System.Text.RegularExpressions.Regex.Match(Text,
                @"\AX8\|("+kind+@")\|([0-9A-F]{8})\|("+kind+@")\|("+site+@")\|("+site+@")\r\n",
                System.Text.RegularExpressions.RegexOptions.CultureInvariant,TimeSpan.FromMilliseconds(100));
            if (!m.Success) return "LifecycleFault metadata=unavailable";
            var g=m.Groups;
            string result=$"LifecycleFault type={g[1].Value} hresult=0x{g[2].Value} inner={g[3].Value} method={g[4].Value} caller={g[5].Value}";
            if (g[1].Value=="Order" && g[3].Value=="Order")
                result=result.Replace("=Order ","=Samdive.CrossApp.ExitOrderFailure ");
            var prior=System.Text.RegularExpressions.Regex.Match(Text.Substring(m.Length),
                @"\AP\|([A-Za-z0-9_]{1,28})\|([A-Za-z0-9_]{1,28})\r\n");
            if (prior.Success)
                result+=$" previousRound={prior.Groups[1].Value} previousFixture={prior.Groups[2].Value}";
            if (prior.Success && g[1].Value=="Order") {
                var evidence=System.Text.RegularExpressions.Regex.Match(Text.Substring(m.Length+prior.Length),
                    @"\AInsufficient exit-order evidence \((parent|startup|running|fixture)\): parent FILETIME=(unavailable|-?[0-9]{1,19}), descendant FILETIME=(unavailable|-?[0-9]{1,19})\r\n");
                if (evidence.Success)
                    result+=$" stage={evidence.Groups[1].Value} parentTime={evidence.Groups[2].Value} descendantTime={evidence.Groups[3].Value}";
            }
            return result;
        }
        public string Preview() {
            string text=Text;
            // Never serialize arbitrary child data (even as hex) or exception messages.
            string prefix="";
            foreach (string known in new[]{
                "PASS 45 synthetic cases\r\n","PASS 30 lifecycle cases\r\n","PASS 34 synthetic cases\r\n",
                "PASS 26 lifecycle cases\r\n","PASS ","Unhandled exception. System.Exception: ",
                "Unhandled exception. System.InvalidOperationException: lifecycle assertion",
                "Unhandled exception. System.TimeoutException","Unhandled exception. System.",
                "A fatal error was encountered.","You must install or update .NET","Failed to load",
                "The application to execute does not exist","Insufficient exit-order evidence"}) {
                if (known.Length>prefix.Length && text.StartsWith(known,StringComparison.Ordinal)) prefix=known;
            }
            const string managed="Unhandled exception. System.Exception: ";
            if (prefix==managed) {
                foreach (string fault in new[]{"unexpected authorizations ","boundary authorizations ","late work ",
                        "unexpected boundary ","blocked ","concurrent run ","missed "})
                    foreach (string step in new[]{"sync next","late next","read","submitted","timeout next","timeout read",
                            "metadata","value","focus race","input race","control race","source race","draft race","stop race"})
                        if (text.StartsWith(managed+fault+step,StringComparison.Ordinal)) prefix=managed+fault+step;
                foreach (string name in new[]{"normal","draft first","already done","compare","conflict","injection","readback",
                        "replay","budget","compare at fill","real draft corruption","no isolation","cleanup not proven"})
                    if (text.StartsWith(managed+name+": ",StringComparison.Ordinal)) prefix=managed+name+": ";
            }
            string hint="none";
            foreach (string tag in new[]{"unexpected authorizations","boundary authorizations","late work",
                    "unexpected boundary","stop returned success","blocked ","concurrent run","lifecycle assertion",
                    "FileNotFoundException","UnauthorizedAccessException","TypeInitializationException","hostfxr","hostpolicy","coreclr"})
                if (text.Contains(tag,StringComparison.Ordinal)) { hint=tag; break; }
            return text.Length+(text.Length==257 ? "+" : "")+":hex="+
                Convert.ToHexString(Encoding.ASCII.GetBytes(prefix))+(prefix.Length<text.Length ? ":redacted" : "")+":hint="+hint;
        }
    }
    // Same anonymous pipe and reader as the suites. No additional test processes.
    public static void OverflowProbe() {
        using var input=new AnonymousPipeServerStream(PipeDirection.In,HandleInheritability.Inheritable);
        var log=new PipeLog();
        var read=log.Capture(input);
        var write=Task.Factory.StartNew(()=>{
            try {
                using var handle=new SafePipeHandle(Client(input),false);
                using var sender=new AnonymousPipeClientStream(PipeDirection.Out,handle);
                byte[] payload=new byte[8192];
                for (int block=0;block<128;block++) sender.Write(payload,0,payload.Length);
            } finally { input.DisposeLocalCopyOfClientHandle(); }
        },CancellationToken.None,TaskCreationOptions.LongRunning,TaskScheduler.Default);
        try { if (!Task.WaitAll(new Task[]{read,write},5000)) throw new TimeoutException(); }
        catch (AggregateException) { }
        if (!write.IsCompletedSuccessfully || !read.IsFaulted ||
            read.Exception.InnerExceptions.Count!=1 || !(read.Exception.InnerException is InvalidDataException) ||
            log.Count!=257) throw new InvalidOperationException("Pipe overflow probe failed");
    }
    public static Result Run(string directory,string runtime,bool lifecycle) =>
        new Probe().Execute(directory,runtime,lifecycle);

    // Read-only evidence. Neither the list nor notifications authorize any action.
    sealed class Trace {
        [StructLayout(LayoutKind.Sequential)]
        struct Association { public nint Key,Port; }
        [StructLayout(LayoutKind.Sequential)]
        struct Basic { public nint Status,Peb,Affinity,Priority,Pid,Parent; }
        [DllImport(Kernel,SetLastError=true,EntryPoint="QueryInformationJobObject")]
        static extern bool QueryIds(SafeFileHandle job,int kind,[Out] long[] data,uint size,out uint used);
        [DllImport(Kernel,SetLastError=true,EntryPoint="SetInformationJobObject")]
        static extern bool Associate(SafeFileHandle job,int kind,ref Association value,uint size);
        [DllImport(Kernel,SetLastError=true)]
        static extern SafeFileHandle CreateIoCompletionPort(nint file,nint existing,nuint key,uint threads);
        [DllImport(Kernel,SetLastError=true)]
        static extern bool GetQueuedCompletionStatus(SafeFileHandle port,out uint msg,out nuint key,out nint value,uint timeout);
        [DllImport(Kernel,SetLastError=true)]
        static extern SafeProcessHandle OpenProcess(uint access,bool inherit,uint pid);
        [DllImport(Kernel,SetLastError=true,CharSet=CharSet.Unicode,ExactSpelling=true)]
        static extern bool QueryFullProcessImageNameW(SafeProcessHandle p,uint flags,StringBuilder name,ref uint length);
        [DllImport(Kernel,SetLastError=true)]
        static extern bool GetProcessTimes(SafeProcessHandle p,out long start,out long end,out long kernel,out long user);
        [DllImport("ntdll.dll",ExactSpelling=true)]
        static extern int NtQueryInformationProcess(SafeProcessHandle p,int kind,out Basic info,uint size,out uint returned);

        readonly System.Collections.Generic.HashSet<string> seen=new();
        readonly System.Collections.Generic.HashSet<uint> live=new(),known=new();
        readonly System.Collections.Generic.List<string> rows=new();
        readonly long[] ids=new long[65];
        SafeFileHandle job,port;
        Stopwatch clock;
        Thread worker;
        volatile bool stop;
        bool linked;
        int polls,limits,added,dropped,errors,lastError;
        void Error() { lastError=Marshal.GetLastWin32Error(); errors++; }
        void Row(string line) {
            if (rows.Count<96) rows.Add(line);
            else dropped++;
        }
        public void Attach(SafeFileHandle target,Stopwatch timer) {
            job=target;
            clock=timer;
            try {
                port=CreateIoCompletionPort(new IntPtr(-1),0,0,1);
                if (port.IsInvalid) { Error(); return; }
                var assoc=new Association{Key=1,Port=port.DangerousGetHandle()};
                linked=Associate(job,7,ref assoc,(uint)Marshal.SizeOf<Association>());
                if (!linked) Error();
            } catch(Exception) { errors++; }
        }
        void Identify(uint pid,string source) {
            if (pid==0 || seen.Count>=96) { dropped++; return; }
            long ms=clock.ElapsedMilliseconds;
            using var p=OpenProcess(0x1000,false,pid); // PROCESS_QUERY_LIMITED_INFORMATION
            if (p.IsInvalid || !IsProcessInJob(p,job,out var member) || !member) {
                int err=Marshal.GetLastWin32Error();
                Row($"ms={ms} via={source} pid={pid} ppid=NA image=NA created=NA unverified={err}");
                return;
            }
            bool timed=GetProcessTimes(p,out long born,out _,out _,out _);
            if (!timed) Error();
            string created=timed ? born.ToString() : "NA";
            if (timed && !seen.Add(pid+"/"+created)) return;
            known.Add(pid);
            uint size=(uint)Marshal.SizeOf<Basic>();
            int status=NtQueryInformationProcess(p,0,out var info,size,out var used);
            string parent=status==0 && used==size && info.Pid==(nint)pid ? info.Parent.ToString() : "NA";
            var name=new StringBuilder(32768);
            uint length=(uint)name.Capacity;
            string image="NA";
            if (QueryFullProcessImageNameW(p,0,name,ref length)) {
                string leaf=Path.GetFileName(name.ToString());
                if (leaf.Length>64) leaf=leaf.Substring(0,64);
                image=System.Text.RegularExpressions.Regex.Replace(leaf,"[^A-Za-z0-9_.-]","_");
            } else Error();
            Row($"ms={ms} via={source} pid={pid} ppid={parent} image={image} created={created} nt={status:X8}");
        }
        void Sample() {
            polls++;
            // JobObjectBasicProcessIdList: two DWORDs then pointer-sized IDs (x64).
            if (!QueryIds(job,3,ids,(uint)(ids.Length*8),out var used)) { Error(); return; }
            int n=(int)(ids[0]>>32);
            if (n<0 || n>=ids.Length || used<8+n*8) { errors++; return; }
            live.RemoveWhere(pid=>Array.IndexOf(ids,(long)pid,1,n)<0);
            for (int i=1;i<=n;i++) {
                uint pid=(uint)ids[i];
                if (live.Add(pid) && !known.Contains(pid)) Identify(pid,"list");
            }
        }
        void Events(uint timeout) {
            for (int i=0;i<128;i++) {
                if (!GetQueuedCompletionStatus(port,out var msg,out var key,out var value,i==0 ? timeout : 0)) {
                    if (Marshal.GetLastWin32Error()!=258) Error();
                    break;
                }
                if (key!=1) continue;
                if (msg==3) limits++; // JOB_OBJECT_MSG_ACTIVE_PROCESS_LIMIT
                if (msg==6) { added++; Identify((uint)value,"new"); }
                if (msg==7 || msg==8) {
                    live.Remove((uint)value);
                    if (!known.Remove((uint)value))
                        Row($"ms={clock.ElapsedMilliseconds} via=exit pid={(uint)value} ppid=NA image=NA created=NA");
                }
            }
        }
        public void Start() {
            try {
                Sample();
                worker=new Thread(()=>{
                    try {
                        while (!stop && clock.ElapsedMilliseconds<45000) {
                            if (linked) Events(2); else Thread.Sleep(2);
                            if (!stop) Sample();
                        }
                        if (linked) Events(0);
                    } catch(Exception) { errors++; }
                }) { IsBackground=true };
                worker.Start();
            } catch(Exception) { errors++; }
        }
        public void Report(string suite,Accounting latest,bool available) {
            stop=true;
            try {
                if (worker!=null && !worker.Join(250)) {
                    Console.WriteLine($"JobTrace {suite} incomplete=join");
                    return;
                }
                foreach (string row in rows) Console.WriteLine($"JobTrace {suite} {row}");
                string counts=available ? latest.Total+"/"+latest.Active+"/"+latest.Terminated : "NA";
                Console.WriteLine($"JobTrace {suite} total/active/terminated={counts} observed={seen.Count} polls={polls} linked={linked} new={added} limitEvents={limits} dropped={dropped} errors={errors} lastError={lastError}");
            } catch(Exception) { }
            finally { try { port?.Dispose(); } catch(Exception) { } }
        }
    }

    sealed class Probe {
        readonly Trace trace=new();
        Accounting firstCounts;
        bool sampled;
        readonly Stopwatch clock=Stopwatch.StartNew();
        readonly PipeLog outputLog=new PipeLog(), errorLog=new PipeLog();
        SafeFileHandle job;
        SafeProcessHandle process;
        string suite, stage="C00 setup", first="NA", runner="NA";
        bool member,created;
        const string ExitCheck="C41 empty and exact total";
        long firstMs=-1;
        uint expected;
        string failureStage="NA";
        long failedMs=-1;
        uint used,wait=uint.MaxValue,resume=uint.MaxValue;
        Limits actual;
        Accounting latest;
        bool haveCounts;
        void Check(string id,bool valid,int win32=0) {
            stage=id;
            if (!valid) {
                if (failedMs<0) failedMs=clock.ElapsedMilliseconds;
                throw new CheckFailure(win32);
            }
        }
        sealed class CheckFailure : Exception {
            public readonly int Error;
            public CheckFailure(int error) { Error=error; }
        }
        void Native(string id,bool ok) => Check(id,ok,ok ? 0 : Marshal.GetLastWin32Error());
        Accounting Counts(string id) {
            uint size=(uint)Marshal.SizeOf<Accounting>();
            Native(stage=id+".1 query",QueryCounts(job,1,out var value,size,out used));
            Check(id+".2 size",used==size);
            latest=value;
            haveCounts=true;
            return value;
        }
        int Remaining(string id) {
            long left=45000-clock.ElapsedMilliseconds;
            Check(id,left>0);
            return (int)left;
        }
        static void Log(string line) {
            try { Console.Error.WriteLine(line); } catch(Exception) { }
        }
        string Snapshot(Exception failure) {
            try { return Describe(failure); }
            catch(Exception) { return "CrossCheck "+stage+" diagnostic unavailable"; }
        }
        string Describe(Exception failure) {
            long elapsed=clock.ElapsedMilliseconds;
            int win32=failure is CheckFailure e ? e.Error : Marshal.GetLastWin32Error();
            try {
                runner=InAnyJob(new IntPtr(-1),0,out var inside) ? inside.ToString() : "unknown/"+Marshal.GetLastWin32Error();
            } catch(Exception) { runner="unknown"; }
            string active="NA", total="NA", exit="NA";
            long snapshotMs=clock.ElapsedMilliseconds;
            if (job!=null && !job.IsInvalid && !job.IsClosed) {
                uint size=(uint)Marshal.SizeOf<Accounting>();
                if (QueryCounts(job,1,out var c,size,out var n) && n==size) {
                    active=c.Active.ToString(); total=c.Total.ToString();
                } else active=total="unknown/"+Marshal.GetLastWin32Error();
            }
            if (process!=null && !process.IsInvalid && !process.IsClosed)
                exit=GetExitCodeProcess(process,out var code) ? code+"/0x"+code.ToString("X8") : "unknown/"+Marshal.GetLastWin32Error();
            string sample=haveCounts ? latest.Active+"/"+latest.Total : "NA";
            string line=$"CrossCheck {suite} {stage} win32={win32} hr={failure.HResult:X8} ms={elapsed} failureStage={failureStage} failedMs={failedMs} snapshotMs={snapshotMs} Active={active} Total={total} exit={exit} firstMs={firstMs} first={first} expectedTotal={expected} sampled={sample} runnerJob={runner} member={member} flags={actual.Flags:X} limit={actual.Active} used={used} resume={resume} wait={wait} stdout={outputLog.Preview()} stderr={errorLog.Preview()}";
            Log(line);
            return line;
        }
        // Unreachable on success. Read-only probes cannot update the latched evidence.
        void FollowUp(string id) {
            try {
                if (clock.ElapsedMilliseconds+60>=45000) return;
                Thread.Sleep(55);
                long ms=clock.ElapsedMilliseconds;
                uint size=(uint)Marshal.SizeOf<Accounting>();
                bool ok=QueryCounts(job,1,out var c,size,out var n);
                int error=ok ? 0 : Marshal.GetLastWin32Error();
                Log(ok && n==size
                    ? $"CrossCheck {suite} {id} diagnostic-only ms={ms} Active={c.Active} Total={c.Total}"
                    : $"CrossCheck {suite} {id} diagnostic-only ms={ms} Active=NA Total=NA win32={error} used={n}");
            } catch(Exception) { }
        }
        public Result Execute(string directory,string runtime,bool lifecycle) {
            suite=lifecycle ? "lifecycle" : "synthetic";
            expected=lifecycle ? 30u : 1u;
            try {
                return Launch(directory,runtime,lifecycle);
            } catch(Exception failure) {
                if (failedMs<0) failedMs=clock.ElapsedMilliseconds;
                failureStage=stage;
                string reason;
                try {
                    reason=Snapshot(failure);
                    if (lifecycle && errorLog.Count!=0) {
                        try { Log(errorLog.LifecycleFault()); } catch(Exception) { }
                    }
                    if (failureStage==ExitCheck) {
                        FollowUp("C39 follow up one");
                        FollowUp("C40 follow up two");
                    }
                } finally {
                    if (created) Cleanup();
                }
                throw new InvalidOperationException(reason);
            } finally {
                long elapsed=clock.ElapsedMilliseconds;
                if (lifecycle) {
                    try {
                        var probe=System.Text.RegularExpressions.Regex.Match(outputLog.Text,
                            @"\AFP\|(nonzero|ok)\|(Mapped|Create|BadId|Encode|Oversize|Open|WriteView|Write|NoMap|ReadView|Read|NoRecord|BadLength|ShortRead|BadRecord)\|([0-9A-F]{8})\|([A-Za-z0-9_.<>\x60]{1,32})\|([A-Za-z0-9_.<>\x60]{1,32})\r\n\z");
                        if (probe.Success) {
                            var g=probe.Groups;
                            Log($"FixtureProbe case={g[1].Value} map={g[2].Value} hr=0x{g[3].Value} method={g[4].Value} caller={g[5].Value}");
                        }
                    } catch(Exception) { }
                    try { Console.WriteLine($"LifecycleTiming elapsedMs={elapsed} budgetMs=45000 remainingMs={45000-elapsed}"); }
                    catch(Exception) { }
                }
                trace.Report(suite,firstCounts,sampled);
                process?.Dispose();
                job?.Dispose();
            }
        }
        void Cleanup() {
            try {
                if (!member && process!=null) {
                    Native(stage="K01 terminate unverified handle",TerminateProcess(process,91));
                    stage="K02 unverified exit";
                    wait=WaitForSingleObject(process,2000);
                    Check(stage,wait==0,wait==uint.MaxValue ? Marshal.GetLastWin32Error() : 0);
                }
            } catch(Exception ex) { Snapshot(ex); }
            finally {
                try {
                    Native(stage="K03 terminate job",TerminateJobObject(job,91));
                    var cleanup=Stopwatch.StartNew();
                    while (Counts("K04 draining").Active!=0 && cleanup.ElapsedMilliseconds<2000) Thread.Sleep(10);
                    Check("K06 empty",Counts("K05 final").Active==0);
                } catch(Exception ex) { Snapshot(ex); }
            }
        }
        Result Launch(string directory,string runtime,bool lifecycle) {
            Check("C01 ABI",IntPtr.Size==8 && Marshal.SizeOf<Limits>()==144 &&
                  Marshal.SizeOf<StartupEx>()==112);
            string file=Path.Combine(directory,"CrossApp.exe");
            string root=Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            Check("C02 paths",Path.IsPathFullyQualified(root) && Path.IsPathFullyQualified(runtime) && Path.IsPathFullyQualified(file));
            var cmd=new StringBuilder("\""+file+"\" "+(lifecycle ? "--test-lifecycle" : "--test"));
            string block=$"DOTNET_CLI_TELEMETRY_OPTOUT=1\0DOTNET_EnableDiagnostics=0\0DOTNET_ROOT_X64={runtime}\0SystemRoot={root}\0\0";
            stage="C04 create job";
            job=CreateJobObjectW(0,0);
            Native(stage,!job.IsInvalid);
            Limits limits=new Limits{Flags=KillOnClose|ActiveLimit,Active=lifecycle ? 3u : 1u};
            uint size=(uint)Marshal.SizeOf<Limits>();
            Native(stage="C05 set limits",SetInformationJobObject(job,9,ref limits,size));
            Native(stage="C06 read limits",QueryInformationJobObject(job,9,out actual,size,out used));
            Check("C07 limit size",used==size);
            Check("C08 limit flags",actual.Flags==limits.Flags);
            Check("C09 active limit",actual.Active==limits.Active);
            trace.Attach(job,clock);
            stage="C10 stdin";
            using var input=new AnonymousPipeServerStream(PipeDirection.Out,HandleInheritability.Inheritable);
            stage="C11 stdout";
            using var output=new AnonymousPipeServerStream(PipeDirection.In,HandleInheritability.Inheritable);
            stage="C12 stderr";
            using var error=new AnonymousPipeServerStream(PipeDirection.In,HandleInheritability.Inheritable);
            nuint bytes=0;
            stage="C13 size attributes";
            InitializeProcThreadAttributeList(0,2,0,ref bytes);
            int sizingError=Marshal.GetLastWin32Error();
            Check(stage,bytes>0 && bytes<=65536,sizingError);
            stage="C14 allocate";
            nint attrs=Marshal.AllocHGlobal((int)bytes);
            nint slots=Marshal.AllocHGlobal(4*IntPtr.Size);
            nint env=Marshal.StringToHGlobalUni(block);
            bool initialized=false;
            try {
                stage="C15 initialize attributes";
                initialized=InitializeProcThreadAttributeList(attrs,2,0,ref bytes);
                Native(stage,initialized);
                stage="C16 stdio handles";
                StartupEx start=new StartupEx{Size=(uint)Marshal.SizeOf<StartupEx>(),Attributes=attrs,
                    Flags=0x100,Input=Client(input),Output=Client(output),Error=Client(error)};
                Marshal.WriteIntPtr(slots,job.DangerousGetHandle());
                Marshal.WriteIntPtr(slots,8,start.Input);
                Marshal.WriteIntPtr(slots,16,start.Output);
                Marshal.WriteIntPtr(slots,24,start.Error);
                Native(stage="C21 job list",UpdateProcThreadAttribute(attrs,0,JobList,slots,8,0,0));
                Native(stage="C22 handle list",UpdateProcThreadAttribute(attrs,0,0x20002,slots+8,24,0,0));
                Native(stage="C23 suspended create",CreateProcessW(file,cmd,0,0,true,Suspended|Extended|DetachedProcess|0x400,env,directory,ref start,out var child));
                created=true;
                process=new SafeProcessHandle(child.Process,true);
                using var thread=new SafeFileHandle(child.Thread,true);
                Native(stage="C24 membership",IsProcessInJob(process,job,out var inside));
                member=inside;
                Check("C25 in job",member);
                Check("C27 single root",Counts("C26 suspended active").Active==1 && Counts("C17 suspended total").Total==1);
                trace.Start();
                stage="C28 close local clients";
                input.DisposeLocalCopyOfClientHandle();
                input.Dispose();
                output.DisposeLocalCopyOfClientHandle();
                error.DisposeLocalCopyOfClientHandle();
                stage="C29 start drains";
                var stdout=outputLog.Capture(output);
                var stderr=errorLog.Capture(error);
                Remaining("C30 before resume");
                stage="C31 resume";
                resume=ResumeThread(thread);
                Check(stage,resume==1,resume==uint.MaxValue ? Marshal.GetLastWin32Error() : 0);
                int left=Remaining("C32 wait budget");
                stage="C33 wait exit";
                wait=WaitForSingleObject(process,(uint)left);
                Check(stage,wait==0,wait==uint.MaxValue ? Marshal.GetLastWin32Error() : 0);
                Native(stage="C34 exit code",GetExitCodeProcess(process,out var code));
                int budget=Remaining("C35 capture budget");
                stage="C36 stream fault";
                try {
                    Check("C37 stream EOF",Task.WaitAll(new Task[]{stdout,stderr},budget));
                } catch(AggregateException) {
                    if (outputLog.Count>256) stage="C42 stdout overflow";
                    else if (errorLog.Count>256) stage="C43 stderr overflow";
                    else if (stdout.IsFaulted) stage="C18 stdout fault";
                    else if (stderr.IsFaulted) stage="C19 stderr fault";
                    throw;
                }
                var counts=Counts("C38 first exit");
                firstMs=clock.ElapsedMilliseconds;
                firstCounts=counts;
                sampled=true;
                first=counts.Active+"/"+counts.Total;
                Check(ExitCheck,counts.Active==0 && counts.Total==(lifecycle ? 30u : 1u));
                Remaining("C47 completion budget");
                // Mirror the existing PowerShell rejection for diagnostics only.
                var result=new Result{Code=code,OutText=stdout.Result,ErrorText=stderr.Result};
                if (code!=0 || result.ErrorText.Length!=0 ||
                    result.OutText!=(lifecycle ? "PASS 30 lifecycle cases\r\n" : "PASS 45 synthetic cases\r\n")) {
                    stage=code!=0 ? "C44 child exit" : result.ErrorText.Length!=0 ? "C45 child stderr" : "C46 child stdout";
                    failureStage=stage;
                    failedMs=clock.ElapsedMilliseconds;
                    Snapshot(new CheckFailure(0));
                    if (lifecycle && errorLog.Count!=0) {
                        try { Log(errorLog.LifecycleFault()); } catch(Exception) { }
                    }
                }
                return result;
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
[CrossCheck]::OverflowProbe()
$syntheticOK = $false
$lifecycleOK = $false
try {
    Invoke-CrossAppSuite $false
    $syntheticOK = $true
} catch { Write-Output "CrossCheck synthetic FAILED phase=$script:crossPhase" }
try {
    Invoke-CrossAppSuite $true
    $lifecycleOK = $true
} catch { Write-Output "CrossCheck lifecycle FAILED phase=$script:crossPhase" }
# The owned cases: a stand-in for the main application at the door of the real supervisor.
# They run only where this user has no ledger yet, and leave none. So does case 29 of the
# supervisor cases, so the order of the two does not matter.
$ownedOK = $false
try {
    Assert-LabStopped
    $cage = @(Get-ChildItem -LiteralPath "$run/artifacts/bin/LinkTests" -File -Recurse -Filter LinkTests.exe)
    if ($cage.Count -ne 1) { throw 'Expected one LinkTests program' }
    & "$PSScriptRoot/LinkTests/owned.ps1" -Folder $cage[0].DirectoryName -Lab $isolated -Runtime $dotnetRoot -Place "$PSScriptRoot/$run/owned"
    Assert-LabStopped
    $ownedOK = $true
} catch { Write-Output "Owned cases FAILED" }
# The supervisor cases run whatever came of the suites above, so one run shows all.
$supervisorOK = $false
try {
    Assert-LabStopped
    & "$PSScriptRoot/CrossApp/supervise.ps1" -Folder $isolated -Runtime $dotnetRoot
    Assert-LabStopped
    $supervisorOK = $true
} catch { Write-Output "Supervisor cases FAILED" }
# The cage cases too, whatever came of the three suites above.
$cageOK = $false
try {
    $cage = @(Get-ChildItem -LiteralPath "$run/artifacts/bin/LinkTests" -File -Recurse -Filter LinkTests.exe)
    if ($cage.Count -ne 1) { throw 'Expected one LinkTests program' }
    & "$PSScriptRoot/LinkTests/cage.ps1" -Folder $cage[0].DirectoryName -Runtime $dotnetRoot
    $cageOK = $true
} catch { Write-Output "Cage cases FAILED" }
# The record of pending runs, with a stand-in for the supervisor.
$pendingOK = $false
try {
    $cage = @(Get-ChildItem -LiteralPath "$run/artifacts/bin/LinkTests" -File -Recurse -Filter LinkTests.exe)
    if ($cage.Count -ne 1) { throw 'Expected one LinkTests program' }
    & "$PSScriptRoot/LinkTests/pending.ps1" -Folder $cage[0].DirectoryName -Runtime $dotnetRoot -Place "$PSScriptRoot/$run/pending"
    $pendingOK = $true
} catch { Write-Output "Pending cases FAILED" }
Write-Output "CrossCheck syntheticOK=$syntheticOK lifecycleOK=$lifecycleOK"
Write-Output "Supervisor supervisorOK=$supervisorOK"
Write-Output "Cage cageOK=$cageOK"
Write-Output "Owned ownedOK=$ownedOK"
Write-Output "Pending pendingOK=$pendingOK"
if (!$syntheticOK -or !$lifecycleOK) { throw 'CrossApp suite failure' }
if (!$supervisorOK) { throw 'Supervisor suite failure' }
if (!$cageOK) { throw 'Cage suite failure' }
if (!$ownedOK) { throw 'Owned suite failure' }
if (!$pendingOK) { throw 'Pending suite failure' }
& "$PSScriptRoot/Tests/Package.Tests.ps1"
if (!$?) { throw 'Package checks failed' }
[xml]$manifest=Get-Content -Raw -Encoding UTF8 AppxManifest.xml
if ($PreviousVersion -lt [version]'0.1.0.0' -or $PreviousVersion.Build -ge 65535) { throw 'Invalid previous version' }
$manifest.Package.Identity.Version="$($PreviousVersion.Major).$($PreviousVersion.Minor).$($PreviousVersion.Build+1).0"
if ($manifest.Package.Identity.Version -cne '0.1.4.0') { throw 'Unexpected package version' }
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
Assert-Unshipped "$run/check"
Assert-SameResources $resources (Get-ResourceDigests "$run/check") 'after unpacking'
Invoke-Checked python @('-I','-B','-X','utf8','Tests/audit.py','--package-pri',$run,$sdkBin,$env:NUGET_PACKAGES)
[xml]$actual=Get-Content -Raw -Encoding UTF8 "$run/check/AppxManifest.xml"
foreach ($field in @('Name','Publisher','Version','ProcessorArchitecture')) {
    if ($actual.Package.Identity.$field -cne $manifest.Package.Identity.$field) { throw "Wrong identity $field" }
}
if ((Get-FileHash "$run/check/SamdiveGate.dll").Hash -ne (Get-FileHash $gate).Hash) { throw 'Packed gate mismatch' }

if (Test-Path "$run/check/AppxSignature.p7x") { throw 'Unexpected signature' }
(Get-FileHash "$run/Samdive.msix" -Algorithm SHA256).Hash | Set-Content build/unsigned.sha256 -Encoding ascii
Write-Output 'Unsigned intermediate checked. No deployment.'
