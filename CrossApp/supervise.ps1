# Runs the supervisor cases once, as an ordinary user would run them. Called by
# ci.ps1 only. The log is public: a line of the cases is printed only in one of a
# few fixed shapes, and anything else is counted, not shown, and fails the run.
# Late, left over, cut, out of order or incomplete is a failure, whatever follows.
param([string]$Folder,[string]$Runtime)
$ErrorActionPreference='Stop'
try {
Add-Type -TypeDefinition @'
using System;
using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Text.RegularExpressions;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

public static class SupervisorRun {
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
    [DllImport(Kernel)] static extern nint GetCurrentProcess();
    [DllImport(Kernel,SetLastError=true)] static extern bool CloseHandle(nint handle);
    [DllImport(Kernel,SetLastError=true)] static extern uint WaitForSingleObject(SafeProcessHandle process,uint milliseconds);
    [DllImport(Kernel,SetLastError=true)] static extern bool GetExitCodeProcess(SafeProcessHandle process,out uint code);
    [DllImport(Security,SetLastError=true)] static extern bool OpenProcessToken(nint process,uint access,out nint token);
    [DllImport(Security,SetLastError=true)] static extern bool CreateRestrictedToken(nint token,uint flags,uint disabled,nint disable,
        uint deleted,nint delete,uint restricted,nint restrict,out nint result);
    [DllImport(Security,SetLastError=true)] static extern bool SetTokenInformation(nint token,int kind,ref nint value,uint size);
    [DllImport(Security,SetLastError=true,CharSet=CharSet.Unicode,ExactSpelling=true)]
    static extern bool CreateProcessAsUserW(nint token,string file,StringBuilder command,nint processSecurity,nint threadSecurity,
        bool inherit,uint flags,nint environment,string directory,ref StartupEx startup,out Created created);

    // Which step of this launcher failed, and the number Windows gave. No message.
    public sealed class Fault : Exception {
        public readonly string Step;
        public readonly int Code;
        public Fault(string step,int code) : base("Supervisor launcher fault") { Step=step; Code=code; }
    }
    static void Native(string step,bool ok) {
        int error=Marshal.GetLastWin32Error();
        if (!ok) throw new Fault(step,error);
    }
    public sealed class Result {
        public uint Code=uint.MaxValue,Left=uint.MaxValue;
        public bool Late,Unread;
        public long Milliseconds,ErrorBytes;
        public Story Story;
    }
    // What the cases print, line by line. Every case is to begin and to end once,
    // in the order of the list in Suite.cs, and the count is the last line.
    public sealed class Story {
        const string Id="[0-9RS]{1,4}",Word="[a-z0-9-]{1,40}",Type=@"[A-Za-z0-9_.<>`|]{1,100}",Yes="(?:True|False)",Place=@"([A-Za-z]{1,32}\.cs):([0-9]{1,5})";
        static readonly Regex begin=Whole("BEGIN ("+Id+" "+Word+")");
        static readonly Regex end=Whole("CASE ("+Id+" "+Word+") (PASS|FAIL) [0-9]{1,9} ms");
        static readonly Regex pass=Whole("PASS ([0-9]{1,4}) supervisor cases");
        // The creation and the terminations of a run, in numbers (ContainedProcess.Calls).
        const string Calls="call=(?:none|(?:real|feigned) done="+Yes+" error=-?[0-9]{1,10} order=[0-9]{1,9}-[0-9]{1,9} us=[0-9]{1,12}-[0-9]{1,12}) crossed="+Yes+" torn="+Yes+
            " blows=[0-9]{1,3}(?: [0-9]{1,9}-[0-9]{1,9}@[0-9]{1,12}-[0-9]{1,12}[+-]){0,8}";
        const string Told="(?:none|Evidence@"+Place+"|[A-Za-z0-9_`]{1,64}@[0-9A-F]{8})",Kept="(?:none|LaunchFailure@[0-9A-F]{8})";
        // The watch behind the cases: one line a round, and one for what they come to.
        static readonly Regex watch=Whole("WATCH [0-9]{1,3} gap=[0-9]{1,6} armed="+Yes+" entered="+Yes+" code=-?[0-9]{1,3} (?:unjudged|"+
            "result=[0-9]{1,3} fault="+Told+" kept="+Kept+" resumes=[0-9]{1,9} "+Calls+")");
        static readonly Regex sum=Whole("WATCH rounds=([0-9]{1,3}) of ([0-9]{1,3}) sure=([0-9]{1,3}) crossed=([0-9]{1,3}) unmade=([0-9]{1,3}) both=([0-9]{1,3}) (observed|unobserved) [0-9]{1,9} of [0-9]{1,9} ms");
        // The facts of a round, out of a line that has the shape above.
        static readonly Regex turn=new Regex(@"\AWATCH ([0-9]{1,3}) gap=[0-9]{1,6} armed=(True|False) entered=(True|False) ",RegexOptions.CultureInvariant);
        // The most rounds there can be (Suite.cs).
        const int Turns=24;
        static readonly Regex[] facts={
            Whole("  error "+Type+" hr=[0-9A-F]{8}(?: at "+Place+")?"),
            Whole("  frame [A-Za-z0-9_.<>`|]{1,201} il=-?[0-9]{1,9}"),
            Whole("  (?:here|child) run --[a-z-]{1,24} result=[0-9]{1,3} stopped="+Yes+" gone="+Yes+" spare=-?[0-9]{1,9} attempts=[0-9]{1,9} refusals=[0-9]{1,9} "+
                "drains=[0-9]{1,9} resumes=[0-9]{1,9} renewals=[0-9]{1,9} left=(?:closed|[0-9]{1,10}) lag=[0-9]{1,9} host=(?:none|alive|[0-9]{1,10}) cleared="+Yes+
                " fault="+Told),
            Whole("  (?:here|child) made --[a-z-]{1,24} "+Calls+" kept="+Kept),
            Whole("  (?:here|child) unknown"),
            Whole("  ledger [0-9]{1,9} bytes (?:Settled|Open)"),
            Whole("  store unreadable "+Type),
            Whole("  behind "+Id+" which did not end"),
            Whole("GROUP "+Word+" [0-9]{1,9} of [0-9]{1,9} ms"),
            Whole("TOTAL [0-9]{1,9} ms"),
            Whole("LAG drains=[0-9]{1,9} later=[0-9]{1,9} most=[0-9]{1,9} ms"),
            Whole("FAIL [0-9]{1,4} of [0-9]{1,4} supervisor cases:(?: "+Id+"){1,200}"),
            Whole("CRASH")
        };
        static Regex Whole(string text) => new Regex(@"\A(?:"+text+@")\z",RegexOptions.CultureInvariant);
        readonly string[] cases;
        readonly string sources;
        int begun,ended,sure,crossed,unmade,both,unknown;
        bool passed,counted;
        public int Failed,Foreign,Disordered,Rounds,Sums;
        // Kept apart from everything else, and never taken back.
        public bool Cut,WatchFailed;
        public Story(string[] cases,string sources) { this.cases=cases; this.sources=sources; }
        public int Ended => ended;
        public string Open => begun>ended ? cases[ended] : "none";
        public bool Clean => passed && begun==cases.Length && ended==cases.Length && Failed==0 && Foreign==0 && Disordered==0 && !Cut && Watched;
        // The watch was summed up once, over as many rounds as it had lines, and did not fail.
        public bool Watched => Sums==1 && counted && !WatchFailed;
        void Print(string text) { if (!Cut) Console.WriteLine("SUP | "+text); }
        void Stray() { if (++Foreign<=20) Print("line withheld"); }
        void Wrong() { if (++Disordered<=20) Print("line out of order"); }
        // The condition itself, out of the reviewed source that lies here.
        void Quote(Match match) {
            for (int i=1;i+1<match.Groups.Count;i+=2) {
                if (!match.Groups[i].Success) continue;
                string file=Path.Combine(sources,match.Groups[i].Value);
                int number=int.Parse(match.Groups[i+1].Value);
                if (!File.Exists(file)) continue;
                string[] all=File.ReadAllLines(file);
                if (number<1 || number>all.Length) continue;
                var text=new StringBuilder("  source CrossApp/"+match.Groups[i].Value+":"+number+" ");
                foreach (char c in all[number-1].Trim()) if (text.Length<400) text.Append(c>=' ' && c<='~' ? c : '?');
                Print(text.ToString());
            }
        }
        // Counts a round by its own line. False when it is not the next one, or one too many.
        bool Counts(string line) {
            if (++Rounds>Turns) return false;
            Match match=turn.Match(line);
            if (!match.Success) { unknown++; return true; }
            if (match.Groups[1].Value!=(Rounds-1).ToString()) return false;
            // Only a round that was really looked at goes into the sums.
            if (match.Groups[2].Value!="True" || match.Groups[3].Value!="True") return true;
            bool met=line.Contains(" crossed=True "),failed=line.Contains(" done=False ");
            sure++;
            if (met) crossed++;
            if (failed) unmade++;
            if (met && failed) both++;
            return true;
        }
        // What the sum says is what the lines came to. A line that is told as unknown
        // can have been anything, and leaves room for one.
        bool Fits(string told,int seen) { int number=int.Parse(told); return number>=seen && number<=seen+unknown; }
        bool Agrees(Match told) => told.Groups[1].Value==Rounds.ToString() && told.Groups[2].Value==Turns.ToString() &&
            Fits(told.Groups[3].Value,sure) && Fits(told.Groups[4].Value,crossed) && Fits(told.Groups[5].Value,unmade) && Fits(told.Groups[6].Value,both) &&
            Joint(told) && (int.Parse(told.Groups[6].Value)==0)==(told.Groups[7].Value=="unobserved");
        // The four together. What the unknown lines add to each sum has to be possible for
        // so many lines: one with both is one of either kind, and each of them is sure.
        bool Joint(Match told) {
            int More(int at,int seen) => int.Parse(told.Groups[at].Value)-seen;
            int more=More(3,sure),met=More(4,crossed),failed=More(5,unmade),two=More(6,both);
            return two>=0 && two<=Math.Min(met,failed) && met+failed-two<=more && more<=unknown;
        }
        // A line of the watch. It stands behind every case: a round, known or not,
        // before the one sum, whose count is the count of those lines.
        bool Watch(string line) {
            if (ended!=cases.Length || passed) { Wrong(); return true; }
            if (line=="WATCH FAIL") { Print(line); return true; }
            Match match=sum.Match(line);
            if (match.Success) {
                if (++Sums!=1 || !Agrees(match)) { Wrong(); return true; }
                counted=true;
                Print(line);
                return true;
            }
            match=watch.Match(line);
            if (!match.Success && line!="WATCH unknown") return false;
            if (Sums!=0) { Wrong(); return true; }
            if (!Counts(line)) { Wrong(); return true; }
            Print(line);
            if (match.Success) Quote(match);
            return true;
        }
        public void Take(string line) {
            // Wherever it stands.
            if (line=="WATCH FAIL") WatchFailed=true;
            if (line.StartsWith("WATCH ",StringComparison.Ordinal) && Watch(line)) return;
            if (passed) { Wrong(); return; }
            Match match=begin.Match(line);
            if (match.Success) {
                if (begun!=ended || begun>=cases.Length || cases[begun]!=match.Groups[1].Value) { Wrong(); return; }
                begun++;
                Print(line);
                return;
            }
            match=end.Match(line);
            if (match.Success) {
                if (begun!=ended+1 || cases[ended]!=match.Groups[1].Value) { Wrong(); return; }
                ended++;
                if (match.Groups[2].Value!="PASS") Failed++;
                Print(line);
                return;
            }
            match=pass.Match(line);
            if (match.Success) {
                if (ended!=cases.Length || Failed!=0 || match.Groups[1].Value!=cases.Length.ToString()) { Wrong(); return; }
                passed=true;
                Print(line);
                return;
            }
            foreach (Regex fact in facts) {
                match=fact.Match(line);
                if (!match.Success) continue;
                Print(line);
                Quote(match);
                return;
            }
            Stray();
        }
        // At most so many bytes of a line and of the whole are ever kept. Behind
        // that it reads on, so that the writer never waits, and the run has failed.
        public void Read(Stream pipe) {
            const int longest=600,most=512*1024;
            var chunk=new byte[4096];
            var line=new StringBuilder();
            bool over=false;
            long total=0;
            int count;
            while ((count=pipe.Read(chunk,0,chunk.Length))>0) {
                total+=count;
                if (Cut) continue;
                if (total>most) { Print("output cut here"); Cut=true; continue; }
                for (int i=0;i<count;i++) {
                    byte b=chunk[i];
                    if (b==10) {
                        if (line.Length>0 && line[line.Length-1]=='\r') line.Length--;
                        if (over) Stray(); else Take(line.ToString());
                        line.Clear();
                        over=false;
                    } else if (line.Length>=longest) over=true;
                    else line.Append(b<128 ? (char)b : '?');
                }
            }
            if (line.Length!=0 || over) Stray();
        }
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
    static Task Follow(Action read) => Task.Factory.StartNew(read,CancellationToken.None,TaskCreationOptions.LongRunning,TaskScheduler.Default);
    // Not shown, only counted. A single byte fails the run.
    static void Swallow(Stream pipe,Result result) {
        var chunk=new byte[4096];
        int count;
        while ((count=pipe.Read(chunk,0,chunk.Length))>0) result.ErrorBytes+=count;
    }
    static Accounting Counts(SafeFileHandle job) {
        uint size=(uint)Marshal.SizeOf<Accounting>();
        Native("count",QueryInformationJobObject(job,1,out var counts,size,out var used) && used==size);
        return counts;
    }
    public static Result Run(nint token,string folder,string block,int limit,string[] cases,string sources) {
        const uint killOnClose=0x2000,activeLimit=8,extended=0x80000,detached=8,unicode=0x400,jobList=0x2000D,handleList=0x20002;
        var clock=Stopwatch.StartNew();
        var result=new Result{Story=new Story(cases,sources)};
        string file=Path.Combine(folder,"CrossApp.exe");
        using var job=CreateJobObjectW(0,0);
        Native("create job",!job.IsInvalid);
        var limits=new Limits{Flags=killOnClose|activeLimit,Active=64};
        Native("limit job",SetInformationJobObject(job,9,ref limits,(uint)Marshal.SizeOf<Limits>()));
        using var input=new AnonymousPipeServerStream(PipeDirection.Out,HandleInheritability.Inheritable);
        using var output=new AnonymousPipeServerStream(PipeDirection.In,HandleInheritability.Inheritable);
        using var error=new AnonymousPipeServerStream(PipeDirection.In,HandleInheritability.Inheritable);
        nuint bytes=0;
        InitializeProcThreadAttributeList(0,2,0,ref bytes);
        nint attributes=Marshal.AllocHGlobal((int)bytes),slots=Marshal.AllocHGlobal(4*IntPtr.Size),environment=Marshal.StringToHGlobalUni(block);
        bool ready=false;
        try {
            ready=InitializeProcThreadAttributeList(attributes,2,0,ref bytes);
            Native("attributes",ready);
            var start=new StartupEx{Size=(uint)Marshal.SizeOf<StartupEx>(),Attributes=attributes,Flags=0x100,
                Input=Client(input),Output=Client(output),Error=Client(error)};
            Marshal.WriteIntPtr(slots,job.DangerousGetHandle());
            Marshal.WriteIntPtr(slots,8,start.Input);
            Marshal.WriteIntPtr(slots,16,start.Output);
            Marshal.WriteIntPtr(slots,24,start.Error);
            Native("job attribute",UpdateProcThreadAttribute(attributes,0,jobList,slots,8,0,0));
            Native("handle attribute",UpdateProcThreadAttribute(attributes,0,handleList,slots+8,24,0,0));
            Native("start",CreateProcessAsUserW(token,file,new StringBuilder("\""+file+"\" --test-supervisor"),0,0,true,
                extended|detached|unicode,environment,folder,ref start,out var child));
            CloseHandle(child.Thread);
            using var process=new SafeProcessHandle(child.Process,true);
            input.DisposeLocalCopyOfClientHandle();
            input.Dispose();
            output.DisposeLocalCopyOfClientHandle();
            error.DisposeLocalCopyOfClientHandle();
            var readers=new Task[]{ Follow(()=>result.Story.Read(output)), Follow(()=>Swallow(error,result)) };
            // The limit counts from before the start. What is late stays late.
            long rest=limit-clock.ElapsedMilliseconds;
            uint wait=rest<=0 ? 258u : WaitForSingleObject(process,(uint)rest);
            Native("wait",wait!=uint.MaxValue);
            result.Milliseconds=clock.ElapsedMilliseconds;
            result.Late=wait!=0 || result.Milliseconds>limit;
            // The first count behind the end of the cases is the one that holds.
            // Whatever is still there was left over, also when it goes by itself.
            result.Left=Counts(job).Active;
            if (wait==0) Native("exit code",GetExitCodeProcess(process,out result.Code));
            // From here on it is only cleared up, and nothing above changes again.
            if (result.Left!=0) Native("end job",TerminateJobObject(job,91));
            var drain=Stopwatch.StartNew();
            while (Counts(job).Active!=0 && drain.ElapsedMilliseconds<5000) Thread.Sleep(20);
            var last=Counts(job);
            bool read=false;
            try { read=Task.WaitAll(readers,5000); } catch (AggregateException) { }
            result.Unread=!read;
            Console.WriteLine("Supervisor launcher ms="+result.Milliseconds+" limit="+limit+" late="+result.Late+" exit="+result.Code+
                " left="+result.Left+" active="+last.Active+" started="+last.Total+" unread="+result.Unread+" stderr="+result.ErrorBytes);
            Console.WriteLine("Supervisor cases ended="+result.Story.Ended+" of "+cases.Length+" failed="+result.Story.Failed+" withheld="+result.Story.Foreign+
                " disordered="+result.Story.Disordered+" cut="+result.Story.Cut+" open="+result.Story.Open+
                " rounds="+result.Story.Rounds+" sums="+result.Story.Sums+" watched="+result.Story.Watched+" watchfail="+result.Story.WatchFailed);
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
$cases=@([regex]::Matches([IO.File]::ReadAllText("$PSScriptRoot/Suite.cs"),'Of\("(\w+)","([a-z0-9-]+)"') | ForEach-Object { $_.Groups[1].Value+' '+$_.Groups[2].Value })
if ($cases.Count -ne 104 -or @($cases | Sort-Object -Unique).Count -ne 104) { throw 'Unexpected list of cases' }
$self=[Security.Principal.WindowsIdentity]::GetCurrent()
$user=$self.User
# The build output belongs to the administrators group, which the cases do without.
$rules=[IO.FileSystemAclExtensions]::GetAccessControl([IO.DirectoryInfo]::new($Folder))
$rules.AddAccessRule([Security.AccessControl.FileSystemAccessRule]::new($user,'ReadAndExecute','ContainerInherit,ObjectInherit','None','Allow'))
[IO.FileSystemAclExtensions]::SetAccessControl([IO.DirectoryInfo]::new($Folder),$rules)
$sid=[byte[]]::new($user.BinaryLength)
$user.GetBinaryForm($sid,0)
$list=[Security.AccessControl.RawAcl]::new([byte]2,2)
$system=[Security.Principal.SecurityIdentifier]::new('S-1-5-18')
$at=0
foreach ($who in @($user,$system)) {
    $list.InsertAce($at,[Security.AccessControl.CommonAce]::new('None','AccessAllowed',0x10000000,$who,$false,$null))
    $at++
}
$acl=[byte[]]::new($list.BinaryLength)
$list.GetBinaryForm($acl,0)
$local=[Environment]::GetFolderPath('LocalApplicationData')
$temp=[IO.Path]::Combine($local,'Temp')
$windows=[Environment]::GetFolderPath('Windows')
foreach ($place in @($temp,$windows,$Runtime,$Folder)) {
    if (![IO.Path]::IsPathFullyQualified($place) -or ![IO.Directory]::Exists($place)) { throw 'Supervisor folder missing' }
}
# Only what an ordinary start needs, in the order Windows expects.
$block=(@('DOTNET_CLI_TELEMETRY_OPTOUT=1','DOTNET_EnableDiagnostics=0',"DOTNET_ROOT_X64=$Runtime","SystemRoot=$windows",
    "TEMP=$temp","TMP=$temp","USERPROFILE=$([Environment]::GetFolderPath('UserProfile'))","windir=$windows") -join "`0")+"`0`0"
$token=[SupervisorRun]::Ordinary($sid,$acl)
try {
    $seen=[Security.Principal.WindowsIdentity]::new($token)
    try {
        $admin=[Security.Principal.WindowsPrincipal]::new($seen).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
    } finally { $seen.Dispose() }
    Write-Host "Supervisor launcher session=$([Diagnostics.Process]::GetCurrentProcess().SessionId) interactive=$([Environment]::UserInteractive) processors=$([Environment]::ProcessorCount) admin=$admin"
    if ($admin) { throw 'Supervisor cases would run as administrator' }
    # Five groups with 270 seconds between them and the watch with 12 behind them, inside one outer limit.
    $result=[SupervisorRun]::Run($token,$Folder,$block,300000,[string[]]$cases,$PSScriptRoot)
} finally { [SupervisorRun]::Close($token) }
$wrong=@(
    if ($result.Late) { 'ran past 300 seconds' }
    if ($result.Code -ne 0) { 'exit code' }
    if ($result.ErrorBytes -ne 0) { 'wrote to stderr' }
    if ($result.Unread) { 'output did not end' }
    if ($result.Left -ne 0) { 'left processes behind' }
    if (!$result.Story.Clean) { 'not every case passed exactly once' }
    if ($result.Story.WatchFailed) { 'the watch failed' }
    if (!$result.Story.Watched) { 'the watch was not summed up once over its rounds' }
)
foreach ($what in $wrong) { Write-Host "Supervisor verdict: $what" }
if ($wrong.Count -ne 0) { throw 'Supervisor cases did not pass' }
} catch {
    # Types, numbers and places in this file only. A message can carry a path.
    $cause=$_.Exception.GetBaseException()
    $step=if ($cause.GetType().FullName -ceq 'SupervisorRun+Fault') { " step=$($cause.Step) code=$($cause.Code)" } else { '' }
    Write-Host "Supervisor launcher stopped type=$($cause.GetType().Name) hr=$($cause.HResult.ToString('X8')) line=$($_.InvocationInfo.ScriptLineNumber)$step"
    foreach ($problem in $Error) {
        foreach ($found in [regex]::Matches([string]$problem,'\(\d{1,5},\d{1,5}\): error CS\d{4}')) { Write-Host "Supervisor launcher source $($found.Value)" }
    }
    throw 'Supervisor cases did not pass'
}
