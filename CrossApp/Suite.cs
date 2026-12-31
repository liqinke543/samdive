using System.Diagnostics;
using System.IO;

namespace Samdive.CrossApp;

// Runs every case, also behind one that failed, and prints one line for each.
// A failure shows where the evidence was missing and what the last runs came
// to. Nothing here decides whether a case has passed.
//
// Numbers that are missing belong to cases of the ordered stop, which no longer
// exists. They are kept in Retired and listed in DELIVERY-R5.md.
static partial class Supervisor {
    sealed record Item(string Id,string Name,Func<long,Task> Body);
    sealed record Group(string Name,int Budget,Item[] Items);
    static Item Of(string id,string name,Func<long,Task> body) => new(id,name,body);
    static Item Of(string id,string name,Action body) => new(id,name,_=>{ body(); return Task.CompletedTask; });
    static int consumed;
    // The limits are the ones these groups always had.
    static Group[] Groups() => [
        new("base",30000,[
            Of("1","host-crash",end=>Case(false,false,end)),
            Of("2","host-crash-denied",end=>Case(false,true,end)),
            Of("3","guardian-crash",end=>Case(true,false,end)),
            Of("4","admit-bad-key",async end=>{
                Check(!await Admit("--panel-host",Environment.ProcessId.ToString(),end));
                Check(started==0 && service==null);
            }),
            Of("5","lease-kept",end=>LeaseCase(false,end)),
            Of("6","lease-stalled",end=>LeaseCase(true,end)),
            Of("7","fake-server",FakeServer),
            Of("8","role-test",end=>{ Check(!Accept("--tree-host","--tree-host",end,ref consumed)); return Task.CompletedTask; }),
            Of("9","role-mixed",end=>{ Check(!Accept("--panel-host","--tree-host",end,ref consumed)); return Task.CompletedTask; }),
            Of("10","grant-late",()=>Check(!Accept("--panel-host","--panel-host",now-1,ref consumed))),
            Of("11","grant-once",end=>{
                Check(Accept("--panel-host","--panel-host",end,ref consumed) &&
                      !Accept("--panel-host","--panel-host",end,ref consumed));
                return Task.CompletedTask;
            }),
            Of("12","wrong-role",WrongRole),
            Of("13","zero-exit",ZeroExit),
            Of("14","no-challenge",Silent),
            Of("15","siblings",Siblings),
            Of("16","wrong-job",WrongJob),
            Of("17","wrong-receipt",Misreceipt),
            Of("21","drop-five",end=>Drop(5,end)),
            Of("22","bad-nonce",end=>Invalid("nonce",5,end)),
            Of("23","open-line-died",()=>{ foreach (Cut cut in cuts) if (cut!=Cut.Lied) ArmFault(cut,true); }),
            Of("24","open-line-failed",()=>{ foreach (Cut cut in cuts) ArmFault(cut,false); }),
            Of("25","seal-died",()=>{ foreach (Cut cut in cuts) if (cut is not (Cut.Hold or Cut.Lied)) ClearFault(cut,true); }),
            Of("26","seal-failed",()=>{ foreach (Cut cut in cuts) if (cut!=Cut.Hold) ClearFault(cut,false); }),
            Of("27","ledger-contents",Contents),
            Of("28","ledger-contended",Contended)
        ]),
        new("host",60000,[
            Of("29","shipped-entry",ShippedEntry),
            Of("30","supervisor-killed",Killed),
            // Control first: a host that deviates in nothing, with no callback.
            Of("31","host-plain",end=>Hostile("--rogue-plain",0,end)),
            Of("32","host-receipt",async end=>Check((await Hostile("--rogue-receipt",5,end)).Fault is BadReceipt)),
            Of("33","host-proxy",async end=>Check((await Hostile("--rogue-proxy",5,end)).Fault is WrongPeer)),
            Of("34","host-echo",end=>Hostile("--rogue-echo",5,end,(tree,result)=>
                Check(result==5 && tree.Renewals==1 && tree.Attempts==1))),
            Of("35","host-stop-of-another-run",end=>Hostile("--rogue-stale",5,end,(tree,result)=>
                Check(result==5 && tree.Renewals==2 && tree.Attempts==1))),
            Of("36","host-slow",end=>Hostile("--rogue-slow",5,end,(tree,result)=>
                Check(result==5 && tree.Renewals==1 && tree.Attempts==1))),
            Of("40","host-leftover",Leftover),
            Of("41","job-limits",async end=>{ await Limits(0,5,end); await Limits(0x400,4,end); }),
            Of("42","drop-seven",end=>Drop(7,end)),
            Of("43","drop-late",Late),
            Of("44","challenge-replay",end=>Invalid("replay",2,end)),
            Of("45","challenge-order",end=>Invalid("order",2,end)),
            Of("46","challenge-key",end=>Invalid("key",2,end)),
            Of("47","challenge-bare",end=>Invalid("bare",2,end)),
            Of("48","admit-bounds",_=>Bounds()),
            Of("49","ledger-steps",Durable),
            Of("S15","launch-outlasts-stop",Spent),
            Of("S16","stuck-under-lock",Stuck)
        ]),
        new("stop",75000,[
            Of("50","stop-parent",StopClean),
            Of("52","stop-forged",StopForged),
            Of("60","stop-unheard",StopUnheard),
            Of("61","stop-late",StopLate),
            Of("62","panel-stop",PanelStop),
            Of("63","panel-killed",PanelKilled),
            Of("R1","slow-read",SlowRead),
            Of("R2","stop-before-resume",StopBefore),
            Of("R3","stop-during-resume",StopDuring),
            Of("R4","stop-after-resume",StopAfter),
            Of("R5","door-unopened",Unopened),
            Of("R17","stop-inside-host",InnerStop),
            Of("R20","panel-pairs",PanelPairs),
            Of("S1","ends-by-parent",ByParent),
            Of("S2","ends-by-button",end=>Ends("--race-b",end,queued:1)),
            Of("S3","ends-by-escape",end=>Ends("--race-e",end,queued:1)),
            Of("S4","ends-by-shortcut",end=>Ends("--race-k",end,queued:1)),
            Of("S5","ends-by-close",end=>Ends("--race-c",end,queued:1)),
            Of("S6","ends-by-parent-gone",ByAbsence),
            Of("S7","ends-deaf-hosts",Deaf),
            Of("S8","ends-behind-busy-launch",Busy),
            Of("S12","stop-or-release",Crossing),
            Of("S13","fresh-request",Fresh),
            Of("S19","stop-around-creation",Midway),
            Of("S20","records-fail",Unwritten)
        ]),
        new("state",45000,[
            Of("64","kinship",Kinship),
            Of("65","store-pinned",Pinned),
            Of("66","write-lies",Lying),
            Of("67","verdict-rechecked",Rechecked),
            Of("R8","replay-refused",ReplayRefused),
            Of("R9","replay-restart",ReplayRestart),
            Of("R10","request-mismatched",Mismatched),
            Of("R11","clear-fails",ClearFails),
            Of("R12","misread",Misread),
            Of("R13","parent-by-handle",ParentByHandle),
            Of("R14","numbers",Numbers),
            Of("R15","last-room",LastRoom),
            Of("R16","slow-clear",SlowClear),
            Of("S14","killed-before-record",Unsealed),
            Of("S17","count-unreadable",Unreadable),
            Of("S18","stopped-while-paused",PausedStop)
        ]),
        new("pause",60000,[
            Of("68","paused-first",PausedFirst),
            Of("69","paused-after-cut",PausedAfterCut),
            Of("70","paused-after-crash",PausedAfterCrash),
            Of("71","paused-forged",PausedForged),
            Of("72","resume-once",ResumeOnce),
            Of("73","resume-late",ResumeLate),
            Of("74","clear-proven",ClearProven),
            Of("75","oversize",Oversize),
            Of("76","two-states",Apart),
            Of("77","escape-twice",Presses),
            Of("78","host-interrupted",HostInterrupted),
            Of("79","host-stopped",HostStopped),
            Of("81","parent-gone",Orphaned),
            Of("82","parent-held",ParentHeld),
            Of("83","drain-limit",DrainLimit),
            Of("S9","stop-denied",Denied),
            Of("S10","stop-retried",Retried),
            Of("S11","stop-uncounted",Uncounted)
        ])
    ];
    static void Say(string text) { Console.Out.WriteLine(text); Console.Out.Flush(); }
    // The log of the cloud check is public. So nothing is printed but fixed words,
    // names out of this program, numbers, and the bare name and line of a source
    // file: no message of an exception, no path, no content of a file. What a
    // child left behind is printed only in the one shape Supervise() writes.
    // The second line of a run: its creation and its terminations, in numbers.
    const string calls=@"call=(none|(real|feigned) done=(True|False) error=-?\d{1,10} order=\d{1,9}-\d{1,9} us=\d{1,12}-\d{1,12}) crossed=(True|False) torn=(True|False) "+
        @"blows=\d{1,3}( \d{1,9}-\d{1,9}@\d{1,12}-\d{1,12}[+-]){0,8}";
    static readonly System.Text.RegularExpressions.Regex shape=new(
        @"\A(?:run --[a-z-]{1,24} result=\d{1,3} stopped=(True|False) gone=(True|False) spare=-?\d{1,9} attempts=\d{1,9} refusals=\d{1,9} "+
        @"drains=\d{1,9} resumes=\d{1,9} renewals=\d{1,9} left=(closed|\d{1,10}) lag=\d{1,9} host=(none|alive|\d{1,10}) cleared=(True|False) "+
        @"fault=(none|Evidence@[A-Za-z]{1,32}\.cs:\d{1,5}|[A-Za-z0-9_`]{1,64}@[0-9A-F]{8})"+
        @"|made --[a-z-]{1,24} "+calls+@" kept=(none|LaunchFailure@[0-9A-F]{8}))\z");
    static string Told(string line) => shape.IsMatch(line) ? line : "unknown";
    // A round of the watch, in its one shape or not at all.
    static readonly System.Text.RegularExpressions.Regex roundShape=new(
        @"\AWATCH \d{1,3} gap=\d{1,6} armed=(True|False) entered=(True|False) code=-?\d{1,3} (unjudged|"+
        @"result=\d{1,3} fault=(none|Evidence@[A-Za-z]{1,32}\.cs:\d{1,5}|[A-Za-z0-9_`]{1,64}@[0-9A-F]{8}) "+
        @"kept=(none|LaunchFailure@[0-9A-F]{8}) resumes=\d{1,9} "+calls+@")\z");
    static string Name(string? text) => text==null ? "none" :
        new(text.Take(100).Select(c=>char.IsAsciiLetterOrDigit(c) || c is '_' or '.' or '<' or '>' or '`' or '|' ? c : '_').ToArray());
    static void Blame(Exception error) {
        for (Exception? each=error;each!=null;each=each.InnerException) {
            Say("  error "+Name(each.GetType().Name)+" hr="+each.HResult.ToString("X8")+(each is Evidence missing ? " at "+missing.Site : ""));
            foreach (var frame in new StackTrace(each,false).GetFrames().Take(8)) {
                var method=frame.GetMethod();
                Say("  frame "+Name(method?.DeclaringType?.Name)+"."+Name(method?.Name)+" il="+frame.GetILOffset());
            }
        }
    }
    static void Explain(Exception error) {
        Blame(error);
        foreach (string line in notes) Say("  here "+Told(line));
        foreach (string folder in stores)
            try {
                string file=Path.Combine(folder,"notes.txt");
                if (File.Exists(file)) foreach (string line in File.ReadLines(file).Take(24)) Say("  child "+Told(line));
                Say($"  ledger {State(folder).Length} bytes {Peek(folder)}");
            } catch (Exception lost) { Say("  store unreadable "+Name(lost.GetType().Name)); }
    }
    // The watch has a time of its own, behind the five groups and outside their
    // limits. A round is begun only while a whole one still fits, at its worst:
    // the time to come to the creation, the longest gap, the one end of a run,
    // the closing of the door, the wait for the thread of the round, and a rest.
    // A disk that does not answer is not in this sum. It is what the limit behind
    // it is for.
    const int WatchMs=12000,RoundMs=LaunchMs+16+StopMs+ShutMs+JoinMs+84;
    static async Task<bool> Lookout() {
        long begun=now,end=begun+WatchMs;
        int rounds=0,sure=0,crossed=0,unmade=0,both=0;
        bool closed=false;
        // What the runs had noted when the last whole round was over.
        string[] frozen=[],kept;
        object said=new();
        Exception? error=null;
        Task? work=null;
        notes.Clear();
        try {
            work=Task.Run(async()=>{
                for (int turn=0;turn<2*gaps.Length && now<=end-RoundMs;turn++) {
                    var seen=await Meet(turn,end);
                    // Nothing more is said once the watch has been summed up.
                    lock (said) {
                        if (closed) return;
                        Say(roundShape.IsMatch(seen.Line) ? seen.Line : "WATCH unknown");
                        rounds++;
                        if (seen.Sure) sure++;
                        if (seen.Crossed) crossed++;
                        if (seen.Unmade) unmade++;
                        if (seen.Crossed && seen.Unmade) both++;
                        try { frozen=notes.ToArray(); } catch { }
                    }
                    // Required of a round that was looked at, and of every thread.
                    Check(seen.Held);
                    Check(seen.Joined);
                }
            });
            await work.WaitAsync(TimeSpan.FromMilliseconds(WatchMs));
            Check(now<end);
        } catch (Exception caught) { error=caught; }
        lock (said) {
            closed=true;
            kept=frozen;
            // "sure": rounds in which the listener was made to fail and the launch
            // came to the creation. "both": of those, a creation that failed with
            // an accepted termination around it, by the record.
            Say($"WATCH rounds={rounds} of {2*gaps.Length} sure={sure} crossed={crossed} unmade={unmade} both={both} {(both!=0 ? "observed" : "unobserved")} {now-begun} of {WatchMs} ms");
        }
        if (error!=null) {
            Say("WATCH FAIL");
            // While a round is still under way, its notes and folders change. Then
            // only what was put aside is told, and no folder is looked into.
            if (work is {IsCompleted:true}) Explain(error);
            else {
                Blame(error);
                foreach (string line in kept) Say("  here "+Told(line));
            }
        }
        // Nothing is cleared away under a round that has not ended.
        if (work is {IsCompleted:true}) Sweep();
        return error==null;
    }
    public static async Task<int> Tests() {
        int count=0;
        var failed=new List<string>();
        string hung="";
        AppDomain.CurrentDomain.UnhandledException+=(_,lost)=>{
            Say("CRASH");
            if (lost.ExceptionObject is Exception error) Blame(error);
        };
        long all=now;
        foreach (var group in Groups()) {
            long begun=now,end=begun+group.Budget;
            foreach (var item in group.Items) {
                count++;
                long start=now;
                notes.Clear();
                Exception? error=null;
                // Said first, so that a crash or a hang has a name.
                Say($"BEGIN {item.Id} {item.Name}");
                try {
                    // A case that hangs ends with its group. It has failed.
                    await Task.Run(()=>item.Body(end)).WaitAsync(TimeSpan.FromMilliseconds(Math.Max(1000,end+1000-now)));
                    Check(now<end);
                } catch (Exception caught) { error=caught; }
                Say($"CASE {item.Id} {item.Name} {(error==null ? "PASS" : "FAIL")} {now-start} ms");
                if (error!=null) {
                    failed.Add(item.Id);
                    Explain(error);
                    // Whatever hung is still there, and may be the reason here.
                    if (hung!="") Say("  behind "+hung+" which did not end");
                    if (error is TimeoutException) hung=item.Id;
                }
                Sweep();
            }
            Say($"GROUP {group.Name} {now-begun} of {group.Budget} ms");
        }
        Say($"TOTAL {now-all} ms");
        Say($"LAG drains={ContainedProcess.Emptied} later={ContainedProcess.Later} most={ContainedProcess.Longest} ms");
        bool watched=await Lookout();
        if (failed.Count!=0) {
            Say($"FAIL {failed.Count} of {count} supervisor cases: {string.Join(' ',failed)}");
            return 1;
        }
        // No count behind a watch that broke. The run has failed.
        if (!watched) return 1;
        Say($"PASS {count} supervisor cases");
        return 0;
    }
}
