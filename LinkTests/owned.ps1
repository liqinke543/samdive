# Runs the owned cases once: this program at x\Samdive.exe, in the part of the main
# application, and the real CrossApp in x\CrossApp, both as an ordinary user would
# run them. Called by ci.ps1 only. The log is public: a line is printed only in one of
# three fixed shapes.
# Anything else is counted, not shown, and fails the run. So does a case that is
# missing, repeated or out of order, and whatever is late, left over or too much.
# What passes here says nothing about the real main application. It has no part in it.
#
# The real supervisor writes the one ledger of this user. So the suite itself refuses
# to start where a ledger is already, or where nobody can tell (Book.cs). It removes
# the one it has made if every case has passed, or says that it stays. Case 29 of
# supervise.ps1 does the same with one of its own, so neither has to come first. What
# one of them leaves behind a failure makes the other fail as well. Run all of ci.ps1
# only on a clean account that is thrown away afterwards.
param([string]$Folder,[string]$Lab,[string]$Runtime,[string]$Place)
$ErrorActionPreference='Stop'
$limit=240000
$most=65536
# By name, on the whole machine: also one that is in no job of ours.
function Get-Left {
    $found=@(foreach ($name in 'Samdive','Other','CrossApp') { [Diagnostics.Process]::GetProcessesByName($name) })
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
    # The cases, what became of the ledger, the count, and an empty piece behind the last line.
    if ($lines.Count -ne $Cases.Count+3 -or $lines[-3] -cnotmatch $ledger -or $lines[-1] -cne '' -or $lines[-2] -cne "PASS $($Cases.Count) owned cases" -or
        ($passed -join '|') -cne ($Cases -join '|')) { 'not every case passed exactly once' }
}
# What the suite says about the ledger, reason by reason. "refused" is never part of a good run.
$ledger='\ALEDGER (?:removed|kept (?:after-a-failure|unclear|another-file|with-alarm|changed-since|with-other-runs|not-removable)(?: win32=[0-9]{1,10})?) at %LOCALAPPDATA%\\Samdive\\supervisor\.ledger\z'
$refused='\ALEDGER refused (?:present|unclear)(?: win32=[0-9]{1,10})? at %LOCALAPPDATA%\\Samdive\\supervisor\.ledger\z'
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

public static class OwnedRun {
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
    const string Kernel="kernel32.dll",Security="advapi32.dll";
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
    [DllImport(Kernel)] static extern nint GetCurrentProcess();
    [DllImport(Security,SetLastError=true)] static extern bool OpenProcessToken(nint process,uint access,out nint token);
    [DllImport(Security,SetLastError=true)] static extern bool CreateRestrictedToken(nint token,uint flags,uint disabled,nint disable,
        uint deleted,nint delete,uint restricted,nint restrict,out nint result);
    [DllImport(Security,SetLastError=true)] static extern bool SetTokenInformation(nint token,int kind,ref nint value,uint size);
    [DllImport(Security,SetLastError=true,CharSet=CharSet.Unicode,ExactSpelling=true)]
    static extern bool CreateProcessAsUserW(nint token,string file,StringBuilder command,nint processSecurity,nint threadSecurity,
        bool inherit,uint flags,nint environment,string directory,ref StartupEx startup,out Created created);

    static void Require(bool ok) { if (!ok) throw new Win32Exception(); }
    static void Native(string step,bool ok) => Require(ok);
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
    // The runner is an administrator, and the panel refuses to run as one. This is
    // the same user without that group and without its privileges. What it creates
    // belongs to the user and is open to the user and the system.
    public static nint Ordinary(byte[] user,byte[] list) {
        const uint assign=1,duplicate=2,query=8,adjust=0x80,luaToken=4;
        Native("open token",OpenProcessToken(GetCurrentProcess(),assign|duplicate|query|adjust,out nint own));
        nint token=0,sid=Marshal.AllocHGlobal(user.Length),acl=Marshal.AllocHGlobal(list.Length);
        bool done=false;
        try {
            Native("restrict token",CreateRestrictedToken(own,luaToken,0,0,0,0,0,0,out token));
            Marshal.Copy(user,0,sid,user.Length);
            Marshal.Copy(list,0,acl,list.Length);
            Native("token owner",SetTokenInformation(token,4,ref sid,(uint)IntPtr.Size));
            Native("token default access",SetTokenInformation(token,6,ref acl,(uint)IntPtr.Size));
            done=true;
            return token;
        } finally {
            Marshal.FreeHGlobal(acl);
            Marshal.FreeHGlobal(sid);
            CloseHandle(own);
            if (!done && token!=0) CloseHandle(token);
        }
    }
    public static void Close(nint token) { CloseHandle(token); }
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
    public static Result Run(nint token,string folder,string argument,string block,int limit,int most) {
        const uint killOnClose=0x2000,extended=0x80000,detached=8,unicode=0x400,jobList=0x2000D,handleList=0x20002;
        // Everything counts from here, the start too.
        var clock=Stopwatch.StartNew();
        var result=new Result();
        string file=Path.Combine(folder,"Samdive.exe");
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
            Require(CreateProcessAsUserW(token,file,new StringBuilder("\""+file+"\" "+argument),0,0,true,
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
    $cases=@([regex]::Matches([IO.File]::ReadAllText("$PSScriptRoot/Owned.cs"),'Of\("(\w+)","([a-z0-9-]+)"') | ForEach-Object { $_.Groups[1].Value+' '+$_.Groups[2].Value })
    if ($cases.Count -ne 25 -or @($cases | Sort-Object -Unique).Count -ne 25) { throw 'Unexpected list of cases' }
    if ((Get-Left) -ne 0) { throw 'Process of an earlier suite present' }
    $windows=[Environment]::GetFolderPath('Windows')
    foreach ($known in @($Folder,$Lab,$Runtime,$windows)) {
        if (![IO.Path]::IsPathFullyQualified($known) -or ![IO.Directory]::Exists($known)) { throw 'Folder missing' }
    }
    if (![IO.Path]::IsPathFullyQualified($Place) -or (Test-Path -LiteralPath $Place)) { throw 'Place taken' }
    # The folder x. Ours alone, and nothing of it gets into the package.
    $self=[Security.Principal.WindowsIdentity]::GetCurrent()
    $user=$self.User
    $made=[IO.Directory]::CreateDirectory($Place)
    $rules=[IO.FileSystemAclExtensions]::GetAccessControl($made)
    $rules.AddAccessRule([Security.AccessControl.FileSystemAccessRule]::new($user,'ReadAndExecute','ContainerInherit,ObjectInherit','None','Allow'))
    [IO.FileSystemAclExtensions]::SetAccessControl($made,$rules)
    # The one folder in it that the cases can write to: ledgers to try the refusals on.
    $scratch=[IO.Directory]::CreateDirectory("$Place/Scratch")
    $rules=[IO.FileSystemAclExtensions]::GetAccessControl($scratch)
    $rules.AddAccessRule([Security.AccessControl.FileSystemAccessRule]::new($user,'Modify','ContainerInherit,ObjectInherit','None','Allow'))
    [IO.FileSystemAclExtensions]::SetAccessControl($scratch,$rules)
    function Copy-Same([string]$From,[string]$To) {
        [IO.File]::Copy($From,$To,$false)
        if ((Get-FileHash -LiteralPath $From).Hash -cne (Get-FileHash -LiteralPath $To).Hash) { throw 'Copy mismatch' }
    }
    $elsewhere=[IO.Directory]::CreateDirectory("$Place/Elsewhere").FullName
    $inner=[IO.Directory]::CreateDirectory("$Place/CrossApp").FullName
    foreach ($target in @($made.FullName,$elsewhere)) {
        Copy-Same "$Folder/LinkTests.exe" "$target/Samdive.exe"
        foreach ($name in 'LinkTests.dll','LinkTests.runtimeconfig.json','LinkTests.deps.json','Samdive.Link.dll') { Copy-Same "$Folder/$name" "$target/$name" }
    }
    Copy-Same "$Folder/LinkTests.exe" "$Place/Other.exe"
    foreach ($name in 'CrossApp.exe','CrossApp.dll','CrossApp.runtimeconfig.json','CrossApp.deps.json','Core.dll') { Copy-Same "$Lab/$name" "$inner/$name" }
    # The same user without the administrators group, as in supervise.ps1.
    $sid=[byte[]]::new($user.BinaryLength)
    $user.GetBinaryForm($sid,0)
    $list=[Security.AccessControl.RawAcl]::new([byte]2,2)
    $at=0
    foreach ($who in @($user,[Security.Principal.SecurityIdentifier]::new('S-1-5-18'))) {
        $list.InsertAce($at,[Security.AccessControl.CommonAce]::new('None','AccessAllowed',0x10000000,$who,$false,$null))
        $at++
    }
    $acl=[byte[]]::new($list.BinaryLength)
    $list.GetBinaryForm($acl,0)
    # Only what an ordinary start needs, in the order Windows expects.
    $block=(@('DOTNET_CLI_TELEMETRY_OPTOUT=1','DOTNET_DISABLE_GUI_ERRORS=1','DOTNET_EnableDiagnostics=0',"DOTNET_ROOT_X64=$Runtime",
        "SystemRoot=$windows","USERPROFILE=$([Environment]::GetFolderPath('UserProfile'))","windir=$windows") -join "`0")+"`0`0"

    $gone="LEDGER removed at %LOCALAPPDATA%\Samdive\supervisor.ledger`r`n"
    # The runner first: what it has to refuse, and for which reason.
    function Assert-Refused([string]$Name,$Result,[int]$Limit,[string]$Reason) {
        $found=@(Get-Wrong $Result $Limit @('1 one'))
        if ($found -cnotcontains $Reason) { throw "Runner accepted $Name" }
        Write-Host "Owned runner refuses $Name"
    }
    function New-Good {
        $one=[OwnedRun+Result]::new()
        $one.Code=0; $one.Left=0; $one.Later=0; $one.Late=$false; $one.Unread=$false; $one.Milliseconds=1000
        $one.Output="CASE 1 one OK ms=1`r`n${gone}PASS 1 owned cases`r`n"
        return $one
    }
    if (@(Get-Wrong (New-Good) 1000 @('1 one')).Count -ne 0) { throw 'Runner refused a good run' }
    $bad=New-Good; $bad.Milliseconds=1001; Assert-Refused 'one millisecond too many' $bad 1000 'ran past its limit'
    $bad=New-Good; $bad.Code=1; Assert-Refused 'a failure exit' $bad 1000 'exit code'
    $bad=New-Good; $bad.Left=1; Assert-Refused 'one process left' $bad 1000 'left processes behind'
    $bad=New-Good; $bad.Unread=$true; Assert-Refused 'output without an end' $bad 1000 'output did not end'
    $bad=New-Good; $bad.OutputCut=$true; Assert-Refused 'too much output' $bad 1000 'too much output'
    $bad=New-Good; $bad.ErrorBytes=1; Assert-Refused 'one byte on stderr' $bad 1000 'wrote to stderr'
    foreach ($text in @("${gone}PASS 1 owned cases`r`n","CASE 1 one OK ms=1`r`n$gone","CASE 1 one OK ms=1`r`nCASE 1 one OK ms=1`r`n${gone}PASS 1 owned cases`r`n",
        "CASE 1 one FAIL line=1 ms=1`r`n${gone}PASS 1 owned cases`r`n","CASE 1 one OK ms=1`r`n${gone}PASS 2 owned cases`r`n","CASE 1 one OK ms=1`r`n${gone}PASS 1 owned cases",
        "CASE 1 one OK ms=1`r`nPASS 1 owned cases`r`n","CASE 1 one OK ms=1`r`n$($gone.Replace('removed','refused present'))PASS 1 owned cases`r`n",
        "CASE 1 one OK ms=1`r`n$($gone.Replace('removed','kept for-no-reason'))PASS 1 owned cases`r`n")) {
        $bad=New-Good; $bad.Output=$text; Assert-Refused 'an incomplete story' $bad 1000 'not every case passed exactly once'
    }
    $token=[OwnedRun]::Ordinary($sid,$acl)
    try {
        $seen=[Security.Principal.WindowsIdentity]::new($token)
        try {
            $admin=[Security.Principal.WindowsPrincipal]::new($seen).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
        } finally { $seen.Dispose() }
        if ($admin) { throw 'Owned cases would run as administrator' }
        Assert-Refused 'a late end' ([OwnedRun]::Run($token,$made.FullName,'--late',$block,3000,$most)) 3000 'ran past its limit'
        $result=[OwnedRun]::Run($token,$made.FullName,'--owned-test',$block,$limit,$most)
    } finally { [OwnedRun]::Close($token) }
    # And by name, when the output has been read. Looked for again and again until two
    # seconds have gone since then. Inside our job, none may be left at all.
    $rest=[Diagnostics.Stopwatch]::StartNew()
    while (($named=Get-Left) -ne 0 -and $rest.ElapsedMilliseconds -lt 2000) { Start-Sleep -Milliseconds 20 }
    if ($named -ne 0) { $wrong+='left processes by name' }
    $withheld=0
    foreach ($line in @($result.Output -split "`r`n")) {
        if ($line -cmatch '\ACASE [0-9]{1,3} [a-z0-9-]{1,40} (?:OK|(?:FAIL line=[0-9]{1,5}|FAIL type=[A-Za-z0-9_`]{1,64} hr=[0-9A-F]{8})(?: win32=[0-9]{1,10})?) ms=[0-9]{1,9}\z' -or
            $line -cmatch $ledger -or $line -cmatch $refused -or
            $line -cmatch '\A(?:PASS [0-9]{1,3}|FAILED [0-9]{1,3} of [0-9]{1,3}) owned cases\z') { Write-Host "OWNED | $line" }
        elseif ($line -cne '') { $withheld++ }
    }
    if ($withheld -ne 0) { $wrong+='unexpected output' }
    # A suite that was cut off says nothing. What it has made is still there then.
    if ($result.Output -cnotmatch '(?m)^LEDGER ') { Write-Host 'Owned ledger not reported. If this run made one, it is still at %LOCALAPPDATA%\Samdive\supervisor.ledger' }
    $wrong+=@(Get-Wrong $result $limit $cases)
    Write-Host "Owned launcher ms=$($result.Milliseconds) limit=$limit late=$($result.Late) exit=$($result.Code) left=$($result.Left) later=$($result.Later) named=$named unread=$($result.Unread) withheld=$withheld stderr=$($result.ErrorBytes)"
} catch {
    # A type, a number and a place in this file only. A message can carry a path.
    $cause=$_.Exception.GetBaseException()
    Write-Host "Owned launcher stopped type=$($cause.GetType().Name) hr=$($cause.HResult.ToString('X8')) line=$($_.InvocationInfo.ScriptLineNumber)"
    foreach ($problem in $Error) {
        foreach ($found in [regex]::Matches([string]$problem,'\(\d{1,5},\d{1,5}\): error CS\d{4}')) { Write-Host "Owned launcher source $($found.Value)" }
    }
    $wrong+='launcher stopped'
}
foreach ($what in $wrong) { Write-Host "Owned verdict: $what" }
if ($wrong.Count -ne 0) { throw 'Owned cases did not pass' }
