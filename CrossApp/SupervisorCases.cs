using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using Microsoft.Win32.SafeHandles;

namespace Samdive.CrossApp;

sealed partial class ContainedProcess {
    internal bool SiblingDenied => HostExited && GetExitCodeProcess(process!,out var code) && code==57;
    internal bool Alive => outer && process!=null && !Exited;
    internal long Born => GetProcessTimes(process!,out long created,out _,out _,out _) ? created : throw new Rejected(Failure.Unproven);
    // Tests of a refusal only: a handle to this process instead of its creator.
    internal Supervisor.Bequest Mistaken() => new(process!);
    // Test rigs only: give the still-empty outer job limits a host must refuse.
    internal void Relimit(uint extraFlags,uint active) {
        Limits limits=new(){Flags=KillOnClose|ActiveLimit|extraFlags,Active=active};
        Require(outer && process==null && SetInformationJobObject(job,9,ref limits,(uint)Marshal.SizeOf<Limits>()));
    }
    // Every process that was ever in the job, as the kernel counted them.
    internal uint Total() {
        uint size=(uint)Marshal.SizeOf<Accounting>();
        Require(outer);
        Require(QueryCounts(job,1,out var counts,size,out var used) && used==size);
        return counts.Total;
    }
}

// Two kinds of adversary, both outside the shipped code:
//  - a scripted host (--rogue-*) run under the shipped Supervise(), for every
//    check the supervisor makes;
//  - a scripted supervisor (Script) around an honest host that runs the
//    shipped Admit/Pulse/Halt, for every check the host makes.
static partial class Supervisor {
    internal static bool Scripted(string mode) => mode is "--rogue-plain" or "--rogue-receipt" or "--rogue-echo" or
        "--rogue-stale" or "--rogue-slow" or "--rogue-leftover" or "--rogue-deaf" or "--rogue-still" or "--rogue-mute" or
        "--rogue-proxy" or "--rogue-agent" or "--tree-warden" or "--tree-forger" or "--tree-broker";
    internal static Task<int> Stray(string role,string key,long until) => role switch {
        "--rogue-proxy"=>Proxy(key,until),
        "--rogue-agent"=>Agent(key,until),
        "--tree-warden"=>Warden(key,until),
        "--tree-broker"=>Broker(key,until),
        // A sibling of the process it knocks at: "<pipe name>|<request>".
        "--tree-forger"=>Round.Peer(key,until,async (pipe,_)=>{
            string[] order=(await pipe.Receive()).Split('|');
            Check(order.Length==2);
            await pipe.Send("reply/"+await Knock(order[0],order[1]));
        }),
        _=>Round.Peer(key,until,async (pipe,_)=>{
            Check(await pipe.Receive()=="--panel-host");
            await pipe.Receive(); // the job token is deliberately never verified
            await Play(role,pipe,until);
        })
    };
    // Compliant in everything the supervisor can observe, except the one
    // deviation named by the role. "--rogue-plain" has none: in the third round
    // it says that its user stopped it.
    static async Task Play(string role,Channel pipe,long until) {
        if (role=="--rogue-leftover") await Branch("--tree-leaf",until);
        // Never completes the handshake.
        if (role=="--rogue-mute") await Task.Delay(25000);
        await pipe.Send(role=="--rogue-receipt" ? "accepted" : "bound");
        string previous="";
        for (int round=1;;round++) {
            string challenge=await pipe.Receive();
            // "--rogue-deaf" goes on answering and never stops anything. Nor does
            // "--rogue-still", which is the host of the watch and of nothing else:
            // whatever ends a run of it came from outside.
            if (round==3 && role is not ("--rogue-deaf" or "--rogue-still")) {
                // The word of another run is not the word of this one.
                await pipe.Send("stop/"+(role=="--rogue-stale" ? Guid.NewGuid().ToString("N") : challenge.Split('/')[0]));
                await Task.Delay(25000);
            }
            if (role=="--rogue-slow" && round==2) await Task.Delay(LeaseMs+400);
            await pipe.Send("alive/"+(role=="--rogue-echo" && round==2 ? previous : challenge));
            previous=challenge;
        }
    }
    // The launched host never connects. A descendant answers in its place.
    static async Task<int> Proxy(string key,long until) {
        try {
            using var budget=new CancellationTokenSource((int)Math.Clamp(until-now,1L,30000L));
            using var agent=Spawn("--rogue-agent",key,until.ToString());
            await agent.WaitForExitAsync(budget.Token);
            return agent.ExitCode==0 ? 0 : 7;
        } catch { return 7; }
    }
    static async Task<int> Agent(string key,long until) {
        try {
            using var budget=new CancellationTokenSource((int)Math.Clamp(until-now,1L,30000L));
            using var pipe=new NamedPipeClientStream(".",key,PipeDirection.InOut,
                PipeOptions.Asynchronous|PipeOptions.CurrentUserOnly);
            await pipe.ConnectAsync(budget.Token);
            var channel=new Channel(pipe,until,budget.Token);
            Check(await channel.Receive()=="--panel-host");
            await channel.Receive();
            await Play("--rogue-agent",channel,until);
            return 0;
        } catch { return 7; }
    }
    // A whole supervisor in a child process, so the test is the process that
    // created it and can stop it, or kill it, for real. Exits with the
    // supervisor's result. Order: "<folder>|<host>|<run, early, hold or stuck>". The host
    // "shipped" runs the shipped panel through the shipped entry, with no
    // callback at all.
    static async Task<int> Warden(string key,long until) {
        int result=7;
        string folder="";
        int status=await Round.Peer(key,until,async (pipe,_)=>{
            string[] order=(await pipe.Receive()).Split('|');
            Check(order.Length==3);
            folder=order[0];
            if (order[1]=="shipped") result=await Shipped(()=>In(order[0]),Environment.ProcessPath!);
            else {
                var plan=new Plan(()=>In(order[0]),order[1],until) {
                    Committed=()=>pipe.Send("armed"),
                    // Tells when the thread of the host runs, before the handshake.
                    Running=order[2]=="early" ? _=>pipe.Send("running") : null,
                    Launched=_=>pipe.Send("launched")
                };
                // Holds the run between its verdict and its last write.
                if (order[2]=="hold") plan.Judged=async (_,code)=>{
                    await pipe.Send("judged/"+code);
                    Check(await pipe.Receive()=="go");
                };
                // The one system call that lets the host run does not come back.
                if (order[2]=="stuck") plan.Thaw=thaw=>{
                    pipe.Send("thawing").GetAwaiter().GetResult();
                    Thread.Sleep(25000);
                    return thaw();
                };
                result=await Supervise(plan);
            }
            Leave(folder);
            await pipe.Send("result/"+result);
        });
        if (status!=0 && folder!="") Leave(folder);
        return status==0 ? result : 7;
    }
    // What this process noted, next to its ledger, for the log of the test.
    static void Leave(string folder) {
        try { File.WriteAllLines(Path.Combine(In(folder),"notes.txt"),notes); } catch (IOException) { }
    }
    // Stands between the test and a supervisor: creates it as its own child,
    // outside any job of its own, and can then be killed alone.
    // Order: "<folder>|<pause or run>".
    // The second parameter has a name, or every "out _" below would mean it.
    static Task<int> Broker(string key,long until) => Round.Peer(key,until,async (pipe,parent)=>{
        string[] order=(await pipe.Receive()).Split('|');
        Check(order.Length==2);
        string inner=Guid.NewGuid().ToString("N");
        using var server=new NamedPipeServerStream(inner,PipeDirection.InOut,1,PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous|PipeOptions.CurrentUserOnly);
        using var ward=Spawn(true,"--tree-warden",inner,until.ToString());
        using var timeout=new CancellationTokenSource((int)Math.Clamp(until-now,1L,30000L));
        await server.WaitForConnectionAsync(timeout.Token);
        Check(GetNamedPipeClientProcessId(server.SafePipeHandle,out var actual) && actual==checked((uint)ward.Id));
        Check(GetProcessTimes(ward.SafeHandle,out long born,out _,out _,out _));
        var channel=new Channel(server,until,timeout.Token);
        await channel.Send(order[0]+"|--tree-halt|run");
        string verb=order[1]=="run" ? "resume" : "look";
        Check(await Ask(Door.Name("Stop",actual,born),verb,actual)==(verb=="resume" ? "resumed" : "paused"));
        if (verb=="resume") Check(await channel.Receive()=="armed" && await channel.Receive()=="launched");
        await pipe.Send("ready");
        await Task.Delay(25000);
    });
    // One request to a door: connect, one frame out, one frame back.
    static async Task<string> Knock(string name,string request,uint server=0) {
        using var pipe=new NamedPipeClientStream(".",name,PipeDirection.InOut,
            PipeOptions.Asynchronous|PipeOptions.CurrentUserOnly);
        using var budget=new CancellationTokenSource(2500);
        await pipe.ConnectAsync(budget.Token);
        // What a requester must do: talk only to the process it started.
        if (server!=0) Check(GetNamedPipeServerProcessId(pipe.SafePipeHandle,out var actual) && actual==server);
        var channel=new Channel(pipe,now+2500,budget.Token);
        try {
            await channel.Send(request);
            return await channel.Receive();
        } catch (IOException) { return "eof"; }
    }
    // Both siblings are launched directly by the witness. A timeout or an
    // ordinary transport failure cannot yield the expected client exit.
    internal static async Task<int> Sibling(string role,string key,long end) {
        if (!Guid.TryParseExact(key,"N",out _) || end<=now || end-now>6000) return 7;
        if (role=="--tree-server") {
            using var pipe=new NamedPipeServerStream(key,PipeDirection.InOut,1,PipeTransmissionMode.Byte,
                PipeOptions.Asynchronous|PipeOptions.CurrentUserOnly);
            using var timeout=new CancellationTokenSource((int)(end-now));
            await pipe.WaitForConnectionAsync(timeout.Token);
            Check(GetNamedPipeClientProcessId(pipe.SafePipeHandle,out var client) && client!=Environment.ProcessId);
            Check(await pipe.ReadAsync(new byte[1].AsMemory(),timeout.Token)==0);
            return 0;
        }
        // No callback and no flag: this client calls Peer exactly as a host does.
        bool entered=false;
        int status=await Round.Peer(key,end,async (channel,_)=>{ entered=true; await channel.Send("entered"); });
        return status==3 && !entered && Round.Refused==Refusal.Sibling ? 57 : 7;
    }
    static async Task Siblings(long end) {
        long until=Math.Min(end,now+5000);
        string key=Guid.NewGuid().ToString("N");
        using var server=new ContainedProcess(until,outer:true);
        using var client=new ContainedProcess(until,outer:true);
        server.Start("--tree-server",key,until,()=>Check(now<until));
        client.Start("--tree-client",key,until,()=>Check(now<until));
        await Until(()=>server.TreeEmpty && client.TreeEmpty && server.HostSucceeded && client.SiblingDenied,until);
        Check(server.Id!=client.Id && server.Aborts==0 && client.Aborts==0);
    }

    // The test speaks for the supervisor over the real pipe of a real host.
    sealed class Script : IDisposable {
        public readonly ContainedProcess Tree;
        readonly CancellationTokenSource budget;
        readonly Channel wire;
        long sequence;
        public int Renewals;
        public long Last;
        public string First="";
        Script(ContainedProcess tree,long until) {
            Tree=tree;
            budget=new CancellationTokenSource((int)Math.Clamp(until-now,1L,30000L));
            wire=new Channel(tree.Link!,until,budget.Token);
        }
        // A supervisor is handed its creator. "will" hands over something else, or nothing.
        public static async Task<Script> Start(string mode,long until,ContainedProcess? custom=null,Func<Bequest?>? will=null) {
            var tree=custom ?? new ContainedProcess(until+2500,outer:true);
            try {
                using var given=will!=null ? will() : mode=="--tree-warden" ? new Bequest() : null;
                tree.Heir=given;
                await Connect(tree,mode,until);
                return new Script(tree,until);
            } catch { tree.Dispose(); throw; }
        }
        public Task Say(string text)=>wire.Send(text);
        public async Task<string> Hear() {
            try { return await wire.Receive(); }
            catch (IOException) { return "eof"; }
        }
        public async Task<string> Offer(string grant,long token) {
            await Say(grant);
            await Say(token.ToString());
            return await Hear();
        }
        public async Task Renew(int rounds) {
            for (int i=0;i<rounds;i++) {
                string challenge=Tree.Key+"/"+(++sequence)+"/"+Guid.NewGuid().ToString("N");
                if (sequence==1) First=challenge;
                await Say(challenge);
                Check(await Hear()=="alive/"+challenge);
                Renewals++;
                Last=now;
                await Task.Delay(250);
            }
        }
        public string Plain() => Tree.Key+"/"+(++sequence)+"/"+Guid.NewGuid().ToString("N");
        public void Dispose() {
            budget.Dispose();
            Tree.Dispose();
        }
    }
    static async Task<Script> Honest(long until,string mode) {
        var script=await Script.Start(mode,until);
        try {
            Check(await script.Offer("--panel-host",script.Tree.JobToken)=="bound");
            return script;
        } catch { script.Dispose(); throw; }
    }
    // The host ends on its own with the refusal code. Nobody terminated it.
    static async Task Refuses(Script script,long until) {
        await Until(()=>script.Tree.Refused && script.Tree.TreeEmpty,until);
        Check(script.Tree.Attempts==0 && script.Tree.Aborts==0);
    }
    // After the last renewal the host must outlive most of one lease, then go.
    static async Task Dropped(Script script,long end) {
        long last=script.Last;
        await Task.Delay((int)Math.Max(1,last+LeaseMs-500-now));
        Check(script.Tree.Alive);
        await Until(()=>script.Tree.Refused && script.Tree.TreeEmpty,Math.Min(end,last+LeaseMs+1200));
        long lost=now-last;
        Check(lost>=LeaseMs-150 && lost<LeaseMs+1200 && script.Tree.Attempts==0 && script.Tree.Aborts==0);
    }
    // With five rounds the host itself attests the count: "--tree-drop" exits
    // with the refusal code only when it saw exactly five renewals. With any
    // other number the host cannot know how many are coming.
    static async Task Drop(int rounds,long end) {
        using var script=await Honest(Math.Min(end,now+8000),rounds==5 ? "--tree-drop" : "--tree-tether");
        await script.Renew(rounds);
        Check(script.Renewals==rounds);
        await Dropped(script,end);
    }
    // Two challenges, each later than half a lease, carry the host past the
    // first lease. Only then does the supply stop.
    static async Task Late(long end) {
        using var script=await Honest(Math.Min(end,now+9500),"--tree-tether");
        long bound=now;
        for (int i=0;i<2;i++) {
            await Task.Delay(1300);
            await script.Renew(1);
        }
        Check(now-bound>=LeaseMs+300 && script.Tree.Alive);
        await Dropped(script,end);
    }
    static async Task Invalid(string kind,int rounds,long end) {
        using var script=await Honest(Math.Min(end,now+7000),kind=="nonce" ? "--tree-corrupt" : "--tree-tether");
        await script.Renew(rounds);
        string fresh=Guid.NewGuid().ToString("N");
        string forged=kind switch {
            "nonce"=>script.Tree.Key+"/"+(rounds+1)+"/bad",
            "replay"=>script.First,
            "order"=>script.Tree.Key+"/"+(rounds+2)+"/"+fresh,
            "key"=>Guid.NewGuid().ToString("N")+"/"+(rounds+1)+"/"+fresh,
            "bare"=>fresh,
            _=>throw new InvalidOperationException()
        };
        await script.Say(forged);
        Check(await script.Hear()=="invalid-challenge" && script.Renewals==rounds);
        await Refuses(script,Math.Min(end,now+4000));
    }
    static async Task Limits(uint extraFlags,uint active,long end) {
        long until=Math.Min(end,now+5000);
        var tree=new ContainedProcess(until+2500,outer:true);
        try { tree.Relimit(extraFlags,active); }
        catch { tree.Dispose(); throw; }
        using var script=await Script.Start("--tree-other",until,tree);
        Check(await script.Offer("--panel-host",tree.JobToken)=="wrong-limits");
        await Refuses(script,Math.Min(end,now+4000));
    }

    // A test store is one real temporary directory. A seeded one already holds
    // one settled run, written by the shipped code.
    static readonly List<string> stores=new();
    static string In(string folder) => folder;
    static string StateFile(string folder) => Ledger.Name(In(folder));
    static Ledger.Reading Peek(string folder) => Ledger.Peek(In(folder));
    static byte[] Text(string text) => System.Text.Encoding.ASCII.GetBytes(text);
    static string Store(bool seeded=true) {
        string folder=Path.Combine(Path.GetTempPath(),"samdive-supervisor-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        // Named the way the system names it, without short names or links.
        folder=Ledger.Canonical(folder);
        stores.Add(folder);
        if (seeded) {
            using var first=new Ledger(In(folder),new Ledger.Disk());
            first.Take();
            Check(first.Look()==Ledger.Reading.Settled && first.Begin() && first.Settle());
        }
        return folder;
    }
    static void Sweep() {
        foreach (string folder in stores) {
            try { Directory.Delete(folder,true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
        stores.Clear();
    }
    // Empty when there is no file. Can be read while a supervisor holds it.
    static byte[] State(string folder) {
        if (!File.Exists(StateFile(folder))) return [];
        using var view=new FileStream(StateFile(folder),FileMode.Open,FileAccess.Read,FileShare.ReadWrite);
        var bytes=new byte[checked((int)view.Length)];
        view.ReadExactly(bytes);
        return bytes;
    }
    static bool Same(byte[] left,byte[] right) => left.AsSpan().SequenceEqual(right);
    // What the next start reads, through a new instance on the same directory.
    static Ledger.Reading Reopen(string folder) {
        using var restart=new Ledger(In(folder),new Ledger.Disk());
        restart.Take();
        return restart.Look();
    }
    [DllImport("kernel32.dll")] static extern SafeProcessHandle OpenProcess(uint access,bool inherit,uint id);
    // This process in the place of the main application, for supervisors that
    // run inside it. The door judges the connection as it does any other.
    static Patron Self() => new(OpenProcess(0x00101000,false,(uint)Environment.ProcessId),(uint)Environment.ProcessId);
    // What this process wants done, in every request it makes.
    static readonly string errand=Guid.NewGuid().ToString("N");
    // Asks for an offer and makes the one frame it is good for. A single word
    // when nothing was offered.
    static async Task<string> Order(string door,string verb,uint server,string? task=null) {
        string nonce=Guid.NewGuid().ToString("N");
        task??=errand;
        string[] part=(await Knock(door,"ask/"+verb+"/"+task+"/"+nonce,server)).Split('/');
        Check(part.Length<2 || part[1]==nonce);
        if (part.Length!=6) return part[0];
        Check(part[0]=="offer" && part[2] is "paused" or "blocked" && part[5]=="2000");
        return verb+"/"+part[3]+"/"+task+"/"+part[4];
    }
    static async Task<string> Show(string door,string frame,uint server) {
        string[] part=(await Knock(door,frame,server)).Split('/');
        Check(part.Length<2 || part[1]==frame.Split('/')[1]);
        return part[0];
    }
    // Without the digits it echoes. "clear" and "resume" are a fresh request of
    // the user each time: an offer, and the frame made from it.
    static async Task<string> Ask(string door,string verb,uint server) {
        if (verb is "clear" or "resume") {
            string frame=await Order(door,verb,server);
            return frame.Contains('/') ? await Show(door,frame,server) : frame;
        }
        string nonce=Guid.NewGuid().ToString("N");
        string[] part=(await Knock(door,verb+"/"+nonce,server)).Split('/');
        Check(part.Length<2 || part[1]==nonce);
        return part.Length==3 ? part[0]+"/"+part[2] : part[0];
    }
    static Task<string> Ask(string verb) => Ask(Address("Stop"),verb,(uint)Environment.ProcessId);
    static Task<string> Tell(Script warden,string verb) =>
        Ask(Door.Name("Stop",warden.Tree.Id,warden.Tree.Born),verb,warden.Tree.Id);
    // A run that a stop has ended cleanly must not hide what a callback found.
    static void Unspoiled(Plan plan,int code) {
        if (code==0 && plan.Fault is Evidence missing && missing.Site.Contains("Cases.cs:",StringComparison.Ordinal))
            throw new InvalidOperationException("A clean end hides a fault",missing);
    }
    // One supervisor inside this process, whose user asks to go on. When that
    // is refused the user gives up, which ends the pause.
    static async Task<int> Run(Plan plan) {
        Exception? broken=null;
        plan.Hold=_=>Self();
        plan.Paused=async()=>{
            try {
                string answer=await Ask("resume");
                if (answer!="resumed") Check(answer=="blocked" && await Ask("stop")=="accepted/"+StopMs);
            } catch (Exception error) { broken=error; throw; }
        };
        int code=await Supervise(plan);
        if (broken!=null) throw new InvalidOperationException("The door did not answer",broken);
        Unspoiled(plan,code);
        return code;
    }

    // One scripted host under the shipped supervisor, on a fresh real store.
    // Without "evidence" the run has no callback at all.
    static async Task<Plan> Hostile(string mode,int expected,long end,Action<ContainedProcess,int>? evidence=null,int denials=0,
                                      Func<ContainedProcess,Task>? arrived=null) {
        string folder=Store();
        byte[] before=State(folder);
        bool judged=false;
        var plan=new Plan(()=>In(folder),mode,Math.Min(end,now+9000)) {Denials=denials,Launched=arrived};
        if (evidence!=null) plan.Judged=(tree,result)=>{
            evidence(tree,result);
            judged=true;
            return Task.CompletedTask;
        };
        int launched=Launches;
        Check(await Run(plan)==expected && judged==(evidence!=null) && Launches==launched+1);
        // What was there stays, and one line or two were added.
        byte[] after=State(folder);
        Wellformed(before,after,expected==0,denials>0);
        Check(Same(after[..before.Length],before) && after.Count(x=>x==(byte)'\n')==(expected==0 ? 4 : denials>0 ? 5 : 3));
        Check(Reopen(folder)==(expected==0 ? Ledger.Reading.Settled : Ledger.Reading.Open));
        return plan;
    }

    // Exactly one open line, and exactly the seal that belongs to it or none.
    // Behind a stop that failed there is the line that says so as well.
    static void Wellformed(byte[] before,byte[] after,bool sealedToo,bool denounced=false) {
        string added=System.Text.Encoding.ASCII.GetString(after[before.Length..]);
        string[] line=added.Split('\n');
        Check(line.Length==(sealedToo ? 3 : denounced ? 4 : 2) && line[^1]=="");
        if (denounced) { Check(line[1]==""); Failed(after); }
        Check(line[0].Length==37 && line[0].StartsWith("open ",StringComparison.Ordinal) && Guid.TryParseExact(line[0][5..],"N",out _));
        if (!sealedToo) return;
        byte[] covered=after[..(before.Length+38)];
        Check(line[1]=="seal stopped "+covered.Length+" "+Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(covered)));
    }
    // One whole line more for a stop during the pause, and nothing else: a seal
    // over what was settled, or a line that is none on top of an alarm.
    static void OnRecord(byte[] before,byte[] after,bool blocked) {
        if (before.Length>Ledger.Most-Ledger.Room) { Check(Same(after,before)); return; }
        Check(after.Length>before.Length && Same(after[..before.Length],before));
        if (blocked) {
            // Half a line is ended first.
            Check(Same(Unhalted(after),before[^1]==(byte)'\n' ? before : before.Append((byte)'\n').ToArray()));
            return;
        }
        Check(Same(after[before.Length..],Text("seal unstarted "+before.Length+" "+
            Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(before))+"\n")));
    }
    // What stood there before the last line, which is "halt" and 32 hex digits,
    // on a line of its own.
    static byte[] Unhalted(byte[] all) {
        Check(all.Length>=39);
        string last=System.Text.Encoding.ASCII.GetString(all[^38..]);
        Check(last.StartsWith("halt ",StringComparison.Ordinal) && last[^1]=='\n' && Guid.TryParseExact(last[5..^1],"N",out _));
        Check(all[^39]==(byte)'\n');
        return all[..^38];
    }
    sealed class Died : Exception { }
    enum Cut { Hold, Load, Blank, Torn, Written, Synced, Lied }
    // Wraps the real primitives of one Disk. "fatal" stands for the process
    // dying at that point: nothing after it runs. Otherwise the call reports an
    // I/O error and the caller carries on. Every line appended is two writes
    // and one flush, so "stage" picks which line is interrupted: 1 the open
    // line, 2 the seal.
    static void Break(Ledger.Disk disk,Cut cut,bool fatal,Action fired,int stage=1) {
        Exception Fail() {
            fired();
            return fatal ? new Died() : new IOException("injected");
        }
        var write=disk.Write;
        var sync=disk.Sync;
        int writes=0,syncs=0;
        if (cut==Cut.Hold) disk.Hold=_=>throw Fail();
        if (cut==Cut.Load) disk.Load=_=>throw Fail();
        disk.Write=(file,bytes)=>{
            writes++;
            if ((writes+1)/2==stage) {
                if (cut==Cut.Blank || cut==Cut.Torn && writes%2==0) throw Fail();
                // Reports success without having written anything.
                if (cut==Cut.Lied) { fired(); return; }
            }
            write(file,bytes);
        };
        disk.Sync=file=>{
            syncs++;
            if (syncs==stage && cut==Cut.Written) throw Fail();
            sync(file);
            if (syncs==stage && cut==Cut.Synced) throw Fail();
        };
    }
    static readonly Cut[] cuts=Enum.GetValues<Cut>();
    // Interrupted while writing the open line. Either nothing of it is in the
    // file, or the next supervisor is blocked. A launch is never allowed.
    static string ArmFault(Cut cut,bool fatal) {
        string folder=Store();
        byte[] before=State(folder);
        var disk=new Ledger.Disk();
        bool fired=false,died=false,begun=false,held=false;
        Break(disk,cut,fatal,()=>fired=true);
        using (var attempt=new Ledger(In(folder),disk)) {
            try {
                attempt.Take();
                held=true;
                begun=attempt.Begin();
            } catch (Died) { died=true; }
              catch (IOException) when (cut==Cut.Hold) { }
        }
        Check(fired && died==fatal && !begun && held==(cut!=Cut.Hold));
        bool recorded=cut is Cut.Torn or Cut.Written or Cut.Synced;
        if (!recorded) Check(Same(State(folder),before));
        else Check(State(folder).Length>before.Length && Same(State(folder)[..before.Length],before));
        Check(Reopen(folder)==(recorded ? Ledger.Reading.Open : Ledger.Reading.Settled));
        return folder;
    }
    // Interrupted while sealing. Settle() never reports success after any
    // fault. A seal that stands there whole although a later step failed is taken
    // back. Only a death at that point leaves it, and the next supervisor is
    // paused even then.
    static string ClearFault(Cut cut,bool fatal) {
        string folder=Store();
        var disk=new Ledger.Disk();
        bool fired=false,died=false,cleared=true;
        using (var run=new Ledger(In(folder),disk)) {
            run.Take();
            Check(run.Begin());
            Break(disk,cut,fatal,()=>fired=true);
            try { cleared=run.Settle(); }
            catch (Died) { died=true; }
        }
        Check(fired && died==fatal);
        if (!fatal) Check(!cleared);
        bool whole=fatal && cut is Cut.Written or Cut.Synced;
        Check(Reopen(folder)==(whole ? Ledger.Reading.Settled : Ledger.Reading.Open));
        return folder;
    }
    // Every durable step, in order.
    static void Durable() {
        string folder=Store();
        var disk=new Ledger.Disk();
        var log=new List<string>();
        var open=disk.Open;
        var hold=disk.Hold;
        var load=disk.Load;
        var write=disk.Write;
        var sync=disk.Sync;
        byte[]? foreign=null;
        disk.Open=path=>{ log.Add("pin"); return open(path); };
        disk.Hold=path=>{ log.Add("hold"); return hold(path); };
        disk.Load=file=>{ log.Add("load"); return foreign ?? load(file); };
        disk.Write=(file,bytes)=>{ log.Add("write"); write(file,bytes); };
        disk.Sync=file=>{ log.Add("sync"); sync(file); };
        const string line="load write write sync load";
        using (var run=new Ledger(In(folder),disk)) {
            run.Take();
            Check(run.Begin());
            Check(string.Join(" ",log)=="pin hold "+line);
            Check(!run.Begin());
            log.Clear();
            Check(run.Settle());
            Check(string.Join(" ",log)==line);
            Check(!run.Settle());
        }
        Check(Peek(folder)==Ledger.Reading.Settled);
        {
            // A seal is refused once the file is no longer what this run left.
            string taken=Store();
            using var run=new Ledger(In(taken),disk);
            run.Take();
            Check(run.Begin());
            byte[] kept=State(taken);
            foreign=kept.Append((byte)'x').ToArray();
            Check(!run.Settle());
            foreign=null;
            Check(Same(State(taken),kept) && !run.Settle() && run.Look()==Ledger.Reading.Open);
        }
    }
    // Anything but a seal over everything before it refuses the run, although
    // the parent asks to resume, through the shipped Supervise(). It starts no
    // process. The stop that then ends the pause goes on record and blocks as before.
    static async Task Contents(long end) {
        byte[] good=State(Store());
        byte[] flipped=(byte[])good.Clone();
        flipped[^2]^=1;
        byte[] edited=(byte[])good.Clone();
        edited[5]=(byte)(edited[5]=='0' ? '1' : '0'); // one digit of the first run
        var damaged=new List<byte[]> {
            Text("open "+Guid.NewGuid().ToString("N")+"\n"), good[..^9], good[..^1], flipped, edited,
            good.Append((byte)'\n').ToArray(), good.Concat(good).ToArray(), good[10..],
            good.Concat(Text("open 1\n")).ToArray(), new byte[64], Text("\n"), Text("released\n"),
            Text("seal stopped 0 "+new string('0',64)+"\n")
        };
        foreach (byte[] bytes in damaged) {
            string folder=Store(seeded:false);
            File.WriteAllBytes(StateFile(folder),bytes);
            int launched=Launches;
            Check(await Run(new Plan(()=>In(folder),"--rogue-plain",Math.Min(end,now+6000)))==5 && Launches==launched);
            OnRecord(bytes,State(folder),true);
        }
        {
            // A directory where the file should be.
            string folder=Store(seeded:false);
            Directory.CreateDirectory(StateFile(folder));
            int launched=Launches;
            Check(await Run(new Plan(()=>In(folder),"--rogue-plain",Math.Min(end,now+6000)))==5 && Launches==launched);
        }
        {
            // Control: the undamaged bytes, written by hand, let a run begin.
            string folder=Store(seeded:false);
            File.WriteAllBytes(StateFile(folder),good);
            using var control=new Ledger(In(folder),new Ledger.Disk());
            control.Take();
            Check(control.Look()==Ledger.Reading.Settled && control.Begin());
        }
    }
    // Refused before the boundary: dedicated code, no process, no record, and
    // the next start is not blocked.
    static async Task Contended(long end) {
        string folder=Store();
        byte[] before=State(folder);
        int launched=Launches;
        using (var other=new Ledger.Disk().Hold(StateFile(folder)))
            Check(await Run(new Plan(()=>In(folder),"--rogue-plain",Math.Min(end,now+6000)))==8);
        Check(Launches==launched && Same(State(folder),before));
        var homeless=new Plan(()=>throw new IOException(),"--rogue-plain",Math.Min(end,now+6000));
        Check(await Run(homeless)==8 && homeless.Fault is IOException && Launches==launched);
        Check(Same(State(folder),before) && Reopen(folder)==Ledger.Reading.Settled);
    }

    // The shipped no-argument path itself, with its real directory. While
    // this test holds the file it can only refuse, so nothing is started or
    // written. In this process it already refuses because its creator is not
    // the application. The real executable has the right parent and is refused
    // by the lock.
    //
    // The ledger there is made for this case, only where there is none, and held from
    // then on, so that it is one and the same file throughout (Book.cs). It is removed
    // at the end, and only if it is still that file, nothing has come to it since, it
    // holds no alarm and no run. After a failure it stays.
    static async Task ShippedEntry(long end) {
        Check(Book.Take()==null);
        using var book=Book.Real;
        await ShippedOver(end,book);
        Check(book.Note() && book.Drop(0,true)=="removed");
    }
    static async Task ShippedOver(long end,Book book) {
        string home=Ledger.Home(),path=Ledger.Name(home);
        Check(string.Equals(path,book.Place,StringComparison.OrdinalIgnoreCase) && book.Holds([]));
        int launched=Launches;
        using (var other=new Ledger.Disk().Hold(path)) {
            byte[] before=State(home);
            Check(await Panel()==8);
            using var entry=Spawn(true);
            using var budget=new CancellationTokenSource((int)Math.Clamp(Math.Min(end,now+8000)-now,1L,8000L));
            try { await entry.WaitForExitAsync(budget.Token); }
            catch { entry.Kill(true); throw; }
            Check(entry.ExitCode==8);
            Check(Launches==launched && Same(State(home),before));
        }
        {
            // Control: the same parent, and nobody holds the file. Now the same
            // entry waits at its door, so what refused it above was the lock.
            // It is told to leave, and that is the one thing it puts on record.
            byte[] before=State(home);
            using var entry=Spawn(true);
            using var budget=new CancellationTokenSource((int)Math.Clamp(Math.Min(end,now+8000)-now,1L,8000L));
            try {
                Check(GetProcessTimes(entry.SafeHandle,out long born,out _,out _,out _));
                uint id=checked((uint)entry.Id);
                string door=Door.Name("Stop",id,born),word=await Ask(door,"look",id);
                Check(word is "paused" or "blocked");
                Check(word=="paused" && book.Written()); // nothing stands in this ledger, and the entry has it
                Check(await Ask(door,"stop",id)=="accepted/"+StopMs);
                await entry.WaitForExitAsync(budget.Token);
                Check(entry.ExitCode==(word=="paused" ? 0 : 5));
                OnRecord(before,State(home),word=="blocked");
                Check(book.Holds(State(home)) && !book.Written());
            } catch { if (!entry.HasExited) entry.Kill(true); throw; }
        }
    }
    static async Task<Script> Ward(string folder,string host,long until,string flag="run",bool launched=true) {
        var script=await Script.Start("--tree-warden",until);
        try {
            await script.Say(folder+"|"+host+"|"+flag);
            // The door opens a moment later. Connecting waits for it.
            Check(await Tell(script,"resume")=="resumed");
            if (host!="shipped") {
                Check(await script.Hear()=="armed" && Peek(folder)==Ledger.Reading.Open);
                if (flag=="early") Check(await script.Hear()=="running");
                if (launched) Check(await script.Hear()=="launched" && script.Tree.LiveTree(2));
            }
            return script;
        } catch { script.Dispose(); throw; }
    }
    // The test created the warden and runs from the same image.
    static Task<string> Stop(Script warden) => Tell(warden,"stop");
    static async Task Blocked(Script warden,string folder,long end) {
        await Until(()=>warden.Tree.Refused && warden.Tree.TreeEmpty,Math.Min(end,now+3000));
        Check(warden.Tree.Attempts==0 && warden.Tree.Aborts==0);
        Check(Peek(folder)==Ledger.Reading.Open && Reopen(folder)==Ledger.Reading.Open);
    }
    static async Task Cleared(Script warden,string folder,long end) {
        Check(await warden.Hear()=="result/0");
        await Until(()=>warden.Tree.HostSucceeded && warden.Tree.TreeEmpty,Math.Min(end,now+3000));
        Check(warden.Tree.Attempts==0 && warden.Tree.Aborts==0 && Peek(folder)==Ledger.Reading.Settled);
    }
    // While one run holds the directories a second one is turned away before
    // the boundary, whatever host the first one runs.
    static async Task Excluded(string folder,long end) {
        int launched=Launches;
        Check(await Run(new Plan(()=>In(folder),"--rogue-plain",Math.Min(end,now+6000)))==8);
        Check(Launches==launched && Peek(folder)==Ledger.Reading.Open);
    }
    // A real supervisor process killed after its boundary, host still running.
    static async Task Killed(long end) {
        string folder=Store();
        using var warden=await Ward(folder,"--tree-tether",Math.Min(end,now+9000));
        await Excluded(folder,end);
        Check(warden.Tree.CrashOwned());
        await Until(()=>warden.Tree.Crashed && warden.Tree.TreeEmpty,Math.Min(end,now+2400));
        Check(warden.Tree.Attempts==0 && warden.Tree.Aborts==0);
        Check(Peek(folder)==Ledger.Reading.Open && Reopen(folder)==Ledger.Reading.Open);
    }
    // A stop asked by the real parent: exit 0, no block, and the next start runs.
    static async Task StopClean(long end) {
        string folder=Store();
        using (var warden=await Ward(folder,"--tree-halt",Math.Min(end,now+9000))) {
            long asked=now;
            Check(await Stop(warden)=="accepted/"+StopMs);
            await Cleared(warden,folder,end);
            // Nothing waits out a fixed time.
            Check(now-asked<2000);
        }
        int launched=Launches;
        Check(await Run(new Plan(()=>In(folder),"--rogue-plain",Math.Min(end,now+6000)))==0 && Launches==launched+1);
    }
    // A same-image sibling sends a well-formed request. It gets no answer and
    // nothing changes. The real parent can still stop the run afterwards.
    static async Task StopForged(long end) {
        string folder=Store();
        using var warden=await Ward(folder,"--tree-halt",Math.Min(end,now+9000));
        using (var forger=await Script.Start("--tree-forger",Math.Min(end,now+5000))) {
            await forger.Say(Door.Name("Stop",warden.Tree.Id,warden.Tree.Born)+"|stop/"+Guid.NewGuid().ToString("N"));
            Check(await forger.Hear()=="reply/eof");
        }
        await Task.Delay(700);
        Check(warden.Tree.LiveTree(2) && Peek(folder)==Ledger.Reading.Open);
        Check(await Stop(warden)=="accepted/"+StopMs);
        await Cleared(warden,folder,end);
    }
    // The end of a run at one fixed point of its launch, on the launching thread,
    // which goes on only when "act" is over: before the call that creates the host,
    // during it, behind it, and with the host contained and still suspended.
    // Nobody can stop Windows in the middle of that call. So "inside" calls nothing:
    // the end falls between the two moments of a creation that then fails with a
    // number no real one gives. That shows what the supervisor makes of the two
    // facts. It does not show what Windows does, which the watch behind the cases
    // looks for. Before and behind, the creation is real and is to succeed.
    const int Staged=1359, StagedResult=unchecked((int)0x8007054F);
    static readonly string[] points={"before","inside","behind","suspended"};
    static void Break(Plan plan,string point,Action<ContainedProcess> act) {
        if (point=="suspended") { plan.Suspended=act; return; }
        plan.Create=(tree,create)=>{
            if (point=="inside") return tree.Feign(Staged,()=>act(tree));
            if (point!="behind") act(tree);
            bool made=create();
            if (point=="behind") { Check(made); act(tree); }
            return made;
        };
    }
    // What is left then, wherever it was: nothing, and the thread never ran. In
    // front of the created process one termination may not have met it.
    static void Broken(ContainedProcess tree,string point) {
        Check(tree.TreeEmpty && tree.ResumeCalls==0 && tree.Drains==1 && tree.Refusals==0 && tree.Felled);
        Check(tree.Attempts==1 || point is "before" or "behind" && tree.Attempts==2);
        if (point=="inside") Check(tree.Id==0 && !tree.HostExited);
        if (point is "behind" or "suspended") Check(tree.Id!=0 && tree.Ended==ContainedProcess.Forced);
        // Behind a termination that was over, the host was really created: it is
        // there, never ran, and the second termination, the one that met it, ended it.
        // A creation that failed there would be a failure and not this.
        if (point=="before") Check(tree.Id!=0 && tree.Ended==ContainedProcess.Forced && tree.Attempts==2);
        // The two facts as they were written down, and where the first termination
        // stands to the creation by the moments.
        var known=tree.Made;
        var blows=tree.Blows;
        Check(known!=null && !tree.Torn && blows.Length==tree.Attempts && blows.All(blow=>blow.Accepted));
        var made=known.GetValueOrDefault();
        bool inside=point=="inside";
        Check(made.Feigned==inside && made.Done==!inside && made.Error==(inside ? Staged : 0));
        var first=blows[0];
        Check(point switch {
            "before"=>first.Returned.Order<made.Before.Order,
            "inside"=>first.Entered.Order>made.Before.Order && first.Returned.Order<made.After.Order,
            _=>first.Entered.Order>made.After.Order
        });
        Check(tree.Crossed==inside);
    }
    // What the launch is told as, and what is kept of the creation. "Coincided"
    // only where the end fell into it, and then the failure as it was, apart, with
    // its number. Nothing is wrapped into anything.
    static void Kept(Plan plan,string point) {
        bool inside=point=="inside";
        Check((plan.Fault is Coincided)==inside && plan.Fault is {InnerException:null} && (plan.Unmade!=null)==inside);
        if (inside) Check(plan.Unmade is {Error:Staged,Crossed:true,HResult:StagedResult,InnerException:null});
    }
    // The listener fails. A host that deviates in nothing would otherwise end with 0.
    static async Task StopUnheard(long end) {
        foreach (string point in points) {
            string folder=Store();
            int launched=Launches,heard=0;
            bool injected=false,judged=false;
            var lost=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var plan=new Plan(()=>In(folder),"--rogue-plain",Math.Min(end,now+9000)) {
                Listen=async(pipe,token)=>{
                    // Hears the user's request first, which is two connections: one for the
                    // offer, one for the frame made from it. Fails when the launch is there.
                    if (heard++<2) { await pipe.WaitForConnectionAsync(token); return; }
                    await lost.Task.WaitAsync(token);
                    injected=true;
                    throw new IOException("injected");
                },
                Judged=(tree,result)=>{
                    Check(result==5);
                    Broken(tree,point);
                    judged=true;
                    return Task.CompletedTask;
                }
            };
            Break(plan,point,tree=>{
                Check(!tree.Felled && tree.Attempts==0);
                lost.SetResult();
                long limit=now+2000;
                while (!tree.Felled) { Check(now<limit); Thread.Sleep(1); }
            });
            Check(await Run(plan)==5 && plan.Fault is OperationCanceledException && Launches==launched+1);
            Check(injected && judged);
            Kept(plan,point);
            Check(Peek(folder)==Ledger.Reading.Open && Reopen(folder)==Ledger.Reading.Open);
        }
    }
    // A request after the verdict is answered "late" and changes nothing.
    static async Task StopLate(long end) {
        string folder=Store();
        using var warden=await Ward(folder,"--rogue-plain",Math.Min(end,now+9000),"hold");
        Check(await warden.Hear()=="judged/0" && Peek(folder)==Ledger.Reading.Open);
        Check(await Stop(warden)=="late" && await Stop(warden)=="late");
        await warden.Say("go");
        await Cleared(warden,folder,end);
    }
    // The shipped entry with the shipped panel window, in a child process, on
    // test directories. No callback. The stop must end the real window.
    static async Task<Script> Shipping(string folder,long end) {
        var warden=await Ward(folder,"shipped",Math.Min(end,now+12000));
        try {
            await Until(()=>Peek(folder)==Ledger.Reading.Open && warden.Tree.LiveTree(2),Math.Min(end,now+5000));
            return warden;
        } catch { warden.Dispose(); throw; }
    }
    static async Task PanelStop(long end) {
        string folder=Store();
        using (var warden=await Shipping(folder,end)) {
            // Long enough for the window to be on screen.
            await Task.Delay(1500);
            Check(warden.Tree.LiveTree(2) && Peek(folder)==Ledger.Reading.Open);
            long asked=now;
            Check(await Stop(warden)=="accepted/"+StopMs);
            await Cleared(warden,folder,end);
            Check(now-asked<3000);
        }
        int launched=Launches;
        Check(await Run(new Plan(()=>In(folder),"--rogue-plain",Math.Min(end,now+6000)))==0 && Launches==launched+1);
    }
    static async Task PanelKilled(long end) {
        string folder=Store();
        using var warden=await Shipping(folder,end);
        await Excluded(folder,end);
        await Task.Delay(500);
        Check(warden.Tree.LiveTree(2) && Peek(folder)==Ledger.Reading.Open);
        Check(warden.Tree.CrashOwned());
        await Until(()=>warden.Tree.Crashed && warden.Tree.TreeEmpty,Math.Min(end,now+2400));
        Check(warden.Tree.Attempts==0 && warden.Tree.Aborts==0);
        Check(Peek(folder)==Ledger.Reading.Open && Reopen(folder)==Ledger.Reading.Open);
    }
    static async Task Bounds() {
        string good=Guid.NewGuid().ToString("N");
        Check(!await Admit("--panel-host",good,now-1) && !await Admit("--panel-host",good,now+30500));
        Check(!await Admit("--panel-host",good+"0",now+5000));
        Check(started==0 && service==null);
        bool entered=false;
        int status=await Round.Peer(Environment.ProcessId.ToString(),now+2000,(_,_)=>{ entered=true; return Task.CompletedTask; });
        Check(status==3 && !entered && Round.Refused==Refusal.Name);
    }

    // Each condition of the parent check on its own.
    static void Kinship() {
        string image=Environment.ProcessPath!;
        Check(Round.Lineage(7,7,100,100,image,image) && Round.Lineage(7,7,99,100,image.ToUpperInvariant(),image));
        // Created after this process: the PID was given out again.
        Check(!Round.Lineage(7,7,101,100,image,image));
        Check(!Round.Lineage(7,8,100,100,image,image) && !Round.Lineage(0,0,100,100,image,image));
        Check(!Round.Lineage(7,7,100,100,image+"x",image) && !Round.Lineage(7,7,100,100,null,image));
        Check(!Round.Lineage(7,7,100,100,"CrossApp.exe","CrossApp.exe") && !Round.Lineage(7,7,100,100,image,null));
        // This test process was not created by a copy of itself.
        using var patron=Patron.Hold(image);
        Check(patron==null && Round.ParentId()!=0);
    }
    // The directories are refused before anything is read or written.
    static async Task Pinned(long end) {
        async Task Turned(Action<Plan,string> spoil) {
            string folder=Store();
            byte[] before=State(folder);
            var plan=new Plan(()=>In(folder),"--rogue-plain",Math.Min(end,now+6000));
            spoil(plan,folder);
            int launched=Launches;
            Check(await Run(plan)==8 && Launches==launched);
            Check(Same(State(folder),before));
        }
        // The handle leads somewhere other than the path asked for.
        await Turned((plan,_)=>{
            var final=plan.Disk.Final;
            plan.Disk.Final=handle=>final(handle)+"-elsewhere";
        });
        await Turned((plan,_)=>plan.Disk.Open=_=>new SafeFileHandle((nint)(-1),false));
        await Turned((plan,_)=>plan.Disk.Guarded=_=>false);
        // For real: everyone may write to the directory.
        await Turned((_,folder)=>{
            var info=new DirectoryInfo(In(folder));
            var rules=info.GetAccessControl();
            rules.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(WellKnownSidType.WorldSid,null),
                FileSystemRights.Modify,AccessControlType.Allow));
            info.SetAccessControl(rules);
        });
        // Control: untouched, the same store admits.
        Check(Reopen(Store())==Ledger.Reading.Settled);
    }
    // A write that reports success without writing, at each of the two lines of
    // one whole run under the shipped Supervise().
    static async Task Lying(long end) {
        foreach (int stage in new[]{1,2}) {
            string folder=Store();
            byte[] before=State(folder);
            var plan=new Plan(()=>In(folder),"--rogue-plain",Math.Min(end,now+6000));
            bool fired=false,judged=false;
            plan.Judged=(tree,result)=>{
                Check(result==0 && tree.TreeEmpty && tree.Ended==ContainedProcess.Forced && tree.Refusals==0 && !fired);
                judged=true;
                return Task.CompletedTask;
            };
            Break(plan.Disk,Cut.Lied,false,()=>fired=true,stage);
            int launched=Launches;
            int code=await Run(plan);
            // 1: nothing recorded, nothing launched. 2: the run was clean and the seal was not.
            Check(fired && judged==(stage>1) && code==(stage==1 ? 8 : 5) && Launches==launched+(stage>1 ? 1 : 0));
            if (stage==1) Check(Same(State(folder),before));
            Check(Reopen(folder)==(stage==1 ? Ledger.Reading.Settled : Ledger.Reading.Open));
        }
    }
    // What the observer saw as a clean result is checked again afterwards.
    static async Task Rechecked(long end) {
        foreach (bool drain in new[]{true,false}) {
            string folder=Store();
            bool judged=false;
            var plan=new Plan(()=>In(folder),"--rogue-plain",Math.Min(end,now+6000)) {
                Judged=async (tree,result)=>{
                    Check(result==0 && tree.Drains==1 && tree.Attempts==1 && tree.Refusals==0 && tree.Total()==1);
                    // Clean in every respect, so that only what is done here can spoil it.
                    Check(tree.TreeEmpty && tree.Ended==ContainedProcess.Forced);
                    // A second drain of the already empty tree succeeds and leaves no
                    // other trace. A refused termination may come from anywhere.
                    if (drain) Check(await tree.Drain(now+2000) && tree.Drains==2 && tree.Attempts==1 && tree.Refusals==0);
                    else {
                        tree.Denials=9;
                        Check(!tree.Strike() && tree.Refusals==1);
                    }
                    judged=true;
                }
            };
            Check(await Run(plan)==5 && judged);
            Check(Peek(folder)==Ledger.Reading.Open && Reopen(folder)==Ledger.Reading.Open);
        }
    }

    // For tests that then speak for the supervisor, or need a tree of their own.
    static async Task<ContainedProcess> Launch(string mode,long until) {
        var child=new ContainedProcess(until+2500,outer:true);
        try {
            await Connect(child,mode,until);
            await Bind(child,until);
            return child;
        } catch {
            try { await child.Drain(now+2000); } catch { }
            child.Dispose();
            throw;
        }
    }
    static async Task WrongRole(long end) {
        using var wrong=await Script.Start("--tree-bad",Math.Min(end,now+5000));
        Check(await wrong.Offer("--tree-bad",wrong.Tree.JobToken)=="wrong-role");
        await Until(()=>wrong.Tree.Refused && wrong.Tree.TreeEmpty,Math.Min(end,now+5000));
        Check(wrong.Tree.Attempts==0 && wrong.Tree.Aborts==0);
    }
    static async Task ZeroExit(long end) {
        string folder=Store();
        bool inspected=false;
        var plan=new Plan(()=>In(folder),"--tree-zero",Math.Min(end,now+6000)) {
            Judged=(tree,result)=>{
                Check(result==5 && tree.HostSucceeded && tree.TreeEmpty);
                inspected=true;
                return Task.CompletedTask;
            }
        };
        Check(await Run(plan)==5 && inspected && Reopen(folder)==Ledger.Reading.Open);
    }
    static async Task Silent(long end) {
        using var silent=await Launch("--tree-timeout",Math.Min(end,now+6500));
        long start=now;
        await Until(()=>silent.Refused && silent.TreeEmpty,Math.Min(end,start+5000));
        Check(now-start>=LeaseMs-150 && silent.Attempts==0 && silent.Aborts==0);
    }
    static async Task WrongJob(long end) {
        long until=Math.Min(end,now+5000);
        using var unrelated=new ContainedProcess(until,outer:true);
        using var other=await Script.Start("--tree-other",until);
        Check(await other.Offer("--panel-host",unrelated.EmptyToken)=="wrong-job");
        await Refuses(other,Math.Min(end,now+4000));
    }
    static async Task Misreceipt(long end) {
        bool rejected=false;
        try { using var liar=await Launch("--rogue-receipt",Math.Min(end,now+5000)); }
        catch (BadReceipt) { rejected=true; }
        Check(rejected);
    }
    // A descendant the host left behind ends with it. One refused termination,
    // even when the retry empties the job, keeps the block.
    static async Task Leftover(long end) {
        // Two processes ever, by the count of the kernel: the host and its
        // descendant. Both are there before the stop.
        foreach (int denials in new[]{0,1}) {
            bool both=false;
            await Hostile("--rogue-leftover",denials==0 ? 0 : 5,end,(tree,result)=>
                Check(result==0 && tree.TreeEmpty && tree.Total()==2 && tree.Ended==ContainedProcess.Forced &&
                      tree.Attempts==denials+1 && tree.Refusals==denials),denials,
                tree=>{ both=tree.LiveTree(2) && tree.Total()==2; return Task.CompletedTask; });
            Check(both);
        }
    }
}
