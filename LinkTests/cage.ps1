# Runs the cage cases once. Called by ci.ps1 only. The log is public: a line is
# printed only in one of two fixed shapes. Anything else is counted, not shown,
# and fails the run. So does a case that is missing, repeated or out of order.
# Late, left over or too much output is a failure, whatever follows. Before the
# cases the runner has to refuse six runs that are wrong in one of these ways.
param([string]$Folder,[string]$Runtime)
$ErrorActionPreference='Stop'
$limit=180000
$most=65536
# By name, on the whole machine: also one that is in no job of ours.
function Get-Left {
    $found=@([Diagnostics.Process]::GetProcessesByName('LinkTests'))
    foreach ($item in $found) { $item.Dispose() }
    return $found.Count
}
# What is wrong with a run, by what its own job says.
function Get-Wrong($Result,[int]$Limit,[string[]]$Cases) {
    if ($Result.Late -or $Result.Milliseconds -gt $Limit) { 'ran past its limit' }
    if ($Result.Code -ne 0) { 'exit code' }
    if ($Result.Left -ne 0) { 'left processes behind' }
    if ($Result.Unread) { 'output did not end' }
    if ($Result.OutputCut -or $Result.ErrorCut) { 'too much output' }
    if ($Result.ErrorBytes -ne 0) { 'wrote to stderr' }
    $lines=@($Result.Output -split "`r`n")
    $passed=@(foreach ($line in $lines) { if ($line -cmatch '\ACASE ([0-9]{1,3} [a-z0-9-]{1,40}) OK ms=[0-9]{1,9}\z') { $Matches[1] } })
    # The cases, the count, and an empty piece behind the last line.
    if ($lines.Count -ne $Cases.Count+2 -or $lines[-1] -cne '' -or $lines[-2] -cne "PASS $($Cases.Count) cage cases" -or
        ($passed -join '|') -cne ($Cases -join '|')) { 'not every case passed exactly once' }
}
$wrong=@()
try {
Add-Type -TypeDefinition @'
using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Microsoft.Win32.SafeHandles;

public static class CageRun {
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
    [DllImport(Kernel,SetLastError=true)] static extern bool QueryInformationJobObject(SafeFileHandle job,int kind,out Accounting counts,uint size,out uint used);
    [DllImport(Kernel,SetLastError=true)] static extern bool TerminateJobObject(SafeFileHandle job,uint code);
    [DllImport(Kernel,SetLastError=true)] static extern bool InitializeProcThreadAttributeList(nint list,int count,int flags,ref nuint size);
    [DllImport(Kernel,SetLastError=true)] static extern bool UpdateProcThreadAttribute(nint list,uint flags,nuint attribute,nint value,nuint size,nint old,nint returned);
    [DllImport(Kernel)] static extern void DeleteProcThreadAttributeList(nint list);
    [DllImport(Kernel,SetLastError=true)] static extern bool CloseHandle(nint handle);
    [DllImport(Kernel,SetLastError=true)] static extern uint WaitForSingleObject(SafeProcessHandle process,uint milliseconds);
    [DllImport(Kernel,SetLastError=true)] static extern bool GetExitCodeProcess(SafeProcessHandle process,out uint code);
    [DllImport(Kernel,SetLastError=true,CharSet=CharSet.Unicode,ExactSpelling=true)]
    static extern bool CreateProcessW(string file,StringBuilder command,nint processSecurity,nint threadSecurity,
        bool inherit,uint flags,nint environment,string directory,ref StartupEx startup,out Created created);

    static void Require(bool ok) { if (!ok) throw new Win32Exception(); }
    public sealed class Result {
        public uint Code=uint.MaxValue,Left=uint.MaxValue,Later=uint.MaxValue;
        public bool Late=true,Unread=true;
        public volatile bool OutputCut,ErrorCut;
        public long Milliseconds,ErrorBytes;
        public string Output="";
    }
    static uint Active(SafeFileHandle job) {
        uint size=(uint)Marshal.SizeOf<Accounting>();
        Require(QueryInformationJobObject(job,1,out var counts,size,out var used) && used==size);
        return counts.Active;
    }
    static nint Client(AnonymousPipeServerStream pipe) =>
        new IntPtr(long.Parse(pipe.GetClientHandleAsString(),System.Globalization.CultureInfo.InvariantCulture));
    // Keeps at most so many bytes. Behind that it reads on, so that the writer
    // never waits, and says that it was too much.
    static Thread Follow(Stream pipe,int most,Action<int> cut,MemoryStream kept) {
        var thread=new Thread(()=>{
            var chunk=new byte[4096];
            long total=0;
            int count;
            try {
                while ((count=pipe.Read(chunk,0,chunk.Length))>0) {
                    total+=count;
                    if (total>most) cut(0); else lock (kept) kept.Write(chunk,0,count);
                }
            } catch (Exception) { cut(1); }
        }) {IsBackground=true};
        thread.Start();
        return thread;
    }
    public static Result Run(string folder,string argument,string block,int limit,int most,int pause) {
        const uint killOnClose=0x2000,extended=0x80000,detached=8,unicode=0x400,jobList=0x2000D,handleList=0x20002;
        // Everything counts from here, the start too.
        var clock=Stopwatch.StartNew();
        var result=new Result();
        string file=Path.Combine(folder,"LinkTests.exe");
        using var job=CreateJobObjectW(0,0);
        Require(!job.IsInvalid);
        var limits=new Limits{Flags=killOnClose};
        Require(SetInformationJobObject(job,9,ref limits,(uint)Marshal.SizeOf<Limits>()));
        using var input=new AnonymousPipeServerStream(PipeDirection.Out,HandleInheritability.Inheritable);
        using var output=new AnonymousPipeServerStream(PipeDirection.In,HandleInheritability.Inheritable);
        using var error=new AnonymousPipeServerStream(PipeDirection.In,HandleInheritability.Inheritable);
        nuint bytes=0;
        InitializeProcThreadAttributeList(0,2,0,ref bytes);
        nint attributes=Marshal.AllocHGlobal((int)bytes),slots=Marshal.AllocHGlobal(4*IntPtr.Size),environment=Marshal.StringToHGlobalUni(block);
        bool ready=false;
        try {
            ready=InitializeProcThreadAttributeList(attributes,2,0,ref bytes);
            Require(ready);
            var start=new StartupEx{Size=(uint)Marshal.SizeOf<StartupEx>(),Attributes=attributes,Flags=0x100,
                Input=Client(input),Output=Client(output),Error=Client(error)};
            Marshal.WriteIntPtr(slots,job.DangerousGetHandle());
            Marshal.WriteIntPtr(slots,8,start.Input);
            Marshal.WriteIntPtr(slots,16,start.Output);
            Marshal.WriteIntPtr(slots,24,start.Error);
            Require(UpdateProcThreadAttribute(attributes,0,jobList,slots,8,0,0));
            Require(UpdateProcThreadAttribute(attributes,0,handleList,slots+8,24,0,0));
            if (pause>0) Thread.Sleep(pause); // a start that takes long, for a check of this runner
            Require(CreateProcessW(file,new StringBuilder("\""+file+"\" "+argument),0,0,true,
                extended|detached|unicode,environment,folder,ref start,out var child));
            CloseHandle(child.Thread);
            using var process=new SafeProcessHandle(child.Process,true);
            input.DisposeLocalCopyOfClientHandle();
            input.Dispose();
            output.DisposeLocalCopyOfClientHandle();
            error.DisposeLocalCopyOfClientHandle();
            MemoryStream said=new MemoryStream(),wrong=new MemoryStream();
            var first=Follow(output,most,_=>result.OutputCut=true,said);
            var second=Follow(error,most,_=>result.ErrorCut=true,wrong);
            long rest=limit-clock.ElapsedMilliseconds;
            uint wait=rest<=0 ? 258u : WaitForSingleObject(process,(uint)rest);
            // The first count behind the exit is the one that holds, and so is the
            // time. What goes a moment later was left over all the same.
            result.Left=Active(job);
            result.Milliseconds=clock.ElapsedMilliseconds;
            Require(wait!=uint.MaxValue);
            result.Late=wait!=0 || result.Milliseconds>limit;
            if (wait==0) Require(GetExitCodeProcess(process,out result.Code));
            // From here on it is only cleared up, and nothing above changes again.
            if (result.Left!=0) TerminateJobObject(job,91);
            var drain=Stopwatch.StartNew();
            while ((result.Later=Active(job))!=0 && drain.ElapsedMilliseconds<5000) Thread.Sleep(20);
            // One limit for both.
            var rests=Stopwatch.StartNew();
            bool ended=first.Join(5000);
            result.Unread=!(second.Join((int)Math.Max(0,5000-rests.ElapsedMilliseconds)) && ended);
            lock (said) result.Output=Encoding.ASCII.GetString(said.ToArray());
            lock (wrong) result.ErrorBytes=wrong.Length;
            return result;
        } finally {
            if (ready) DeleteProcThreadAttributeList(attributes);
            Marshal.FreeHGlobal(environment);
            Marshal.FreeHGlobal(slots);
            Marshal.FreeHGlobal(attributes);
        }
    }
}
'@
    # The list of the cases, out of the reviewed source.
    $cases=@([regex]::Matches([IO.File]::ReadAllText("$PSScriptRoot/Cases.cs"),'Of\("(\w+)","([a-z0-9-]+)"') | ForEach-Object { $_.Groups[1].Value+' '+$_.Groups[2].Value })
    if ($cases.Count -ne 50 -or @($cases | Sort-Object -Unique).Count -ne 50) { throw 'Unexpected list of cases' }
    if ((Get-Left) -ne 0) { throw 'LinkTests process present' }
    $windows=[Environment]::GetFolderPath('Windows')
    $temp=[IO.Path]::GetTempPath()
    foreach ($place in @($Folder,$Runtime,$windows,$temp)) {
        if (![IO.Path]::IsPathFullyQualified($place) -or ![IO.Directory]::Exists($place)) { throw 'Folder missing' }
    }
    # Only what an ordinary start needs, in the order Windows expects.
    $block=(@('DOTNET_CLI_TELEMETRY_OPTOUT=1','DOTNET_DISABLE_GUI_ERRORS=1','DOTNET_EnableDiagnostics=0',"DOTNET_ROOT_X64=$Runtime",
        "SystemRoot=$windows","TEMP=$temp","TMP=$temp","windir=$windows") -join "`0")+"`0`0"

    # The runner first: what it has to refuse, and for which reason.
    function Assert-Refused([string]$Name,$Result,[int]$Limit,[string]$Reason) {
        $found=@(Get-Wrong $Result $Limit @('1 one'))
        if ($found -cnotcontains $Reason) { throw "Runner accepted $Name" }
        Write-Host "Cage runner refuses $Name"
    }
    $good=[CageRun+Result]::new()
    $good.Code=0; $good.Left=0; $good.Later=0; $good.Late=$false; $good.Unread=$false
    $good.Output="CASE 1 one OK ms=1`r`nPASS 1 cage cases`r`n"
    $good.Milliseconds=1000
    if (@(Get-Wrong $good 1000 @('1 one')).Count -ne 0) { throw 'Runner refused a good run' }
    $good.Milliseconds=1001
    Assert-Refused 'one millisecond too many' $good 1000 'ran past its limit'
    Assert-Refused 'a late end' ([CageRun]::Run($Folder,'--late',$block,3000,$most,0)) 3000 'ran past its limit'
    # It takes 8 seconds and has 12. With 8 of them gone before it is created, it is
    # cut off at 12 and does not get its own 12 from then on. Four seconds to spare
    # each way: for a slow start, and for a count that comes late to the one left.
    $quick=[CageRun]::Run($Folder,'--eight',$block,12000,$most,0)
    if ($quick.Code -ne 0 -or $quick.Late) { throw 'Unexpected end' }
    $slow=[CageRun]::Run($Folder,'--eight',$block,12000,$most,8000)
    if ($slow.Code -ne [uint32]::MaxValue -or $slow.Left -ne 1) { throw 'Unexpected end' }
    Assert-Refused 'a slow creation' $slow 12000 'ran past its limit'
    # It exits with 0, and what it leaves goes by itself soon after.
    $short=[CageRun]::Run($Folder,'--leave',$block,30000,$most,0)
    if ($short.Code -ne 0 -or $short.Late) { throw 'Unexpected end' }
    Assert-Refused 'a short remainder' $short 30000 'left processes behind'
    $spill=[CageRun]::Run($Folder,'--spill',$block,30000,$most,0)
    if ($spill.Code -ne 0 -or $spill.Late -or !$spill.OutputCut -or !$spill.ErrorCut -or $spill.Output.Length -gt $most -or $spill.ErrorBytes -gt $most) { throw 'Unexpected end' }
    Assert-Refused 'too much on both streams' $spill 30000 'too much output'
    $spill=$null
    $good.Milliseconds=1; $good.ErrorBytes=1
    Assert-Refused 'one byte on stderr' $good 1000 'wrote to stderr'

    $result=[CageRun]::Run($Folder,'--test',$block,$limit,$most,0)
    # And by name, when the output has been read. Looked for again and again until two
    # seconds have gone since then. Inside our job, none may be left at all.
    $rest=[Diagnostics.Stopwatch]::StartNew()
    while (($named=Get-Left) -ne 0 -and $rest.ElapsedMilliseconds -lt 2000) { Start-Sleep -Milliseconds 20 }
    if ($named -ne 0) { $wrong+='left processes by name' }
    $withheld=0
    foreach ($line in @($result.Output -split "`r`n")) {
        if ($line -cmatch '\ACASE [0-9]{1,3} [a-z0-9-]{1,40} (?:OK|FAIL line=[0-9]{1,5}|FAIL type=[A-Za-z0-9_`]{1,64} hr=[0-9A-F]{8}) ms=[0-9]{1,9}\z' -or
            $line -cmatch '\A(?:PASS [0-9]{1,3}|FAILED [0-9]{1,3} of [0-9]{1,3}) cage cases\z') { Write-Host "CAGE | $line" }
        elseif ($line -cne '') { $withheld++ }
    }
    if ($withheld -ne 0) { $wrong+='unexpected output' }
    $wrong+=@(Get-Wrong $result $limit $cases)
    Write-Host "Cage launcher ms=$($result.Milliseconds) limit=$limit late=$($result.Late) exit=$($result.Code) left=$($result.Left) later=$($result.Later) named=$named unread=$($result.Unread) withheld=$withheld stderr=$($result.ErrorBytes)"
} catch {
    # A type, a number and a place in this file only. A message can carry a path.
    $cause=$_.Exception.GetBaseException()
    Write-Host "Cage launcher stopped type=$($cause.GetType().Name) hr=$($cause.HResult.ToString('X8')) line=$($_.InvocationInfo.ScriptLineNumber)"
    foreach ($problem in $Error) {
        foreach ($found in [regex]::Matches([string]$problem,'\(\d{1,5},\d{1,5}\): error CS\d{4}')) { Write-Host "Cage launcher source $($found.Value)" }
    }
    $wrong+='launcher stopped'
}
foreach ($what in $wrong) { Write-Host "Cage verdict: $what" }
if ($wrong.Count -ne 0) { throw 'Cage cases did not pass' }
