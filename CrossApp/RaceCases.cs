using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;

namespace Samdive.CrossApp;

// Cases R16, R17 and R20, for the one rule of the second rework: whatever ends
// a block, resumes a thread or starts a run is decided again at the step that
// takes effect, where a stop finds it.
static partial class Supervisor {
    [DllImport("user32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
    static extern nint SendMessageW(nint window,uint message,nint first,nint second);
    // Hosts whose main thread takes part in a race. The panel ones name what
    // happens in the window, alone or together: button, Esc twice, shortcut
    // (keys), close.
    internal static bool Raced(string mode) => mode is "--race-here" or "--race-during" or
        "--race-b" or "--race-e" or "--race-k" or "--race-c" or
        "--race-be" or "--race-bk" or "--race-ek" or "--race-bc" or "--race-ec" or "--race-kc";
    // On the main thread, which a window needs.
    internal static int Race(string role,string key,long until) {
        if (!Admit("--panel-host",key,until).GetAwaiter().GetResult()) return Unknown;
        Pulse();
        switch (role) {
            case "--race-here": Inner(); return 0;
            case "--race-during": Meanwhile(until); return 0;
            default: return Arrivals(role["--race-".Length..],key);
        }
    }
    // The real observer, created the way a panel does it. The stop lands behind
    // the last check and before the system call.
    static void Inner() {
        var round=new Round(now+4000);
        int seen=0;
        bool ended=false;
        void Guard() {
            Check(Bound);
            // Created: the first check behind it, then the last one there is.
            if (round.Child is not {Id:>0} || ++seen!=2) return;
            Halt();
            Check(Stopping && Leased);
        }
        try { round.Run<int>("--observe",Guard,_=>Task.FromResult(0)).GetAwaiter().GetResult(); }
        catch (Rejected) { ended=true; }
        Check(ended && seen==2 && round.Cleared && round.Child is {ResumeCalls:0,Id:>0});
    }
    // Waits until the thread stands still, waiting for somebody else.
    static void Queued(Thread thread) {
        long limit=now+2000;
        while ((thread.ThreadState&ThreadState.WaitSleepJoin)==0) { Check(thread.IsAlive && now<limit); Thread.Sleep(0); }
    }
    // The stop arrives while a thread is being resumed. It waits for that single
    // call. The next thread is not resumed any more.
    static void Meanwhile(long until) {
        var stopping=new Thread(Halt) {IsBackground=true};
        var child=new ContainedProcess(until);
        child.Start("--tree-unit",Guid.NewGuid().ToString("N"),until,()=>Check(Bound),release:thaw=>Release(true,()=>{
            Check(!Stopping && Leased);
            stopping.Start();
            Queued(stopping);
            Check(!Stopping && stopping.IsAlive);
            return thaw();
        }));
        Check(child.ResumeCalls==1 && stopping.Join(2000) && Stopping);
        // Afterwards. No check of the caller stands in the way.
        Pulse();
        bool refused=false;
        var late=new ContainedProcess(until);
        try { late.Start("--tree-unit",Guid.NewGuid().ToString("N"),until,()=>Check(Leased)); }
        catch (Rejected) { refused=true; }
        // The lease still holds, so what refuses here is the stop. The second
        // call does not even ask for a lease.
        Check(refused && Leased && late is {ResumeCalls:0,Id:>0});
        Check(!Release(true,()=>throw new InvalidOperationException()) && Leased);
        Check(!Release(false,()=>throw new InvalidOperationException()));
        late.Dispose();
        child.Dispose();
        Check(late.Cleared && child.Cleared);
    }
    // The shipped panel. All events are in its queue before it handles the
    // first. A close goes behind the others, since a closed window hears nothing.
    // Nobody comes back from here: the supervisor ends this process. So what was
    // queued is told before the first is handled, to the test itself and not
    // through the supervisor. When one is missing, none of them may stop anything.
    static string Lane(string key) => "Samdive.Lab.Queue."+key;
    static int Arrivals(string events,string key) => Program.PanelHost(panel=>panel.ContentRendered+=(_,_)=>{
        var handle=new WindowInteropHelper(panel).Handle;
        var source=PresentationSource.FromVisual(panel)!;
        var stop=((StackPanel)panel.Content).Children.OfType<Button>().Single(x=>x.Content is "停止");
        void Escape() => panel.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice,source,0,Key.Escape) {RoutedEvent=Keyboard.PreviewKeyDownEvent});
        void Act(char what) {
            switch (what) {
                case 'b': stop.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent)); break;
                case 'e': Escape(); Escape(); break;
                case 'k': SendMessageW(handle,StopShortcut.Message,StopShortcut.Id,0); break;
                default: panel.Close(); break;
            }
        }
        using var start=new Barrier(events.Length);
        var queue=new DispatcherOperation?[events.Length];
        var all=events.Select((what,at)=>new Thread(()=>{
            start.SignalAndWait();
            queue[at]=panel.Dispatcher.InvokeAsync(()=>Act(what),what=='c' ? DispatcherPriority.Normal : DispatcherPriority.Send);
        })).ToArray();
        foreach (var thread in all) thread.Start();
        foreach (var thread in all) thread.Join();
        // This is the thread that would handle them, so all of them still wait.
        int waiting=queue.Count(x=>x is {Status:DispatcherOperationStatus.Pending});
        if (waiting!=events.Length) Environment.Exit(7);
        using var lane=Semaphore.OpenExisting(Lane(key));
        lane.Release(waiting);
    });

    // R16. A clear that outlasts its offer, on a slow disk: before the seal is
    // written, behind it, and with nothing to write. Then the same for the end of
    // the pause and of the parent. The block stays, and only a new request of the
    // user, on a file that is sound, can end it.
    static async Task SlowClear(long end) {
        foreach (string point in new[]{"before","after","covered","pause","parent"}) {
            string folder=point=="covered" ? Store() : Alarmed();
            byte[] alarm=State(folder);
            long rest=now+(point=="pause" ? 1500 : 7000);
            int launched=Launches,delay=0;
            bool once=false,behind=point is "after" or "pause" or "parent";
            using var helper=point=="parent" ? Spawn("--tree-unit") : null;
            var plan=new Plan(()=>In(folder),"--rogue-plain",Math.Min(end,rest));
            var load=plan.Disk.Load;
            var sync=plan.Disk.Sync;
            void Slow() {
                int wait=delay;
                delay=0;
                if (wait==0) return;
                Thread.Sleep(wait);
                if (helper!=null) { helper.Kill(); helper.WaitForExit(); }
            }
            plan.Disk.Load=file=>{
                if (!behind) Slow();
                if (!once) return load(file);
                once=false;
                return alarm.Concat(Text("open 12")).ToArray();
            };
            plan.Disk.Sync=file=>{ sync(file); if (behind) Slow(); };
            int code=await Scene(plan,async()=>{
                if (point=="covered") {
                    // Read as an alarm once. The file itself is settled all along.
                    once=true;
                    Check(await Ask("look")=="blocked" && !once);
                }
                if (point=="pause") await Task.Delay((int)Math.Max(1L,rest-500-now));
                string frame=await Order("clear");
                if (point is "before" or "after" or "covered") await Task.Delay(1500);
                delay=point=="parent" ? 50 : 700;
                Check(await Show(frame)==point switch { "pause"=>"late", "parent"=>"eof", _=>"void" } && delay==0);
                if (point is "pause" or "parent") return;
                Check(await Ask("look")=="blocked" && await Ask("resume")=="blocked" && await Show(frame)=="void");
                if (point=="after") Check(await Ask("clear")=="blocked" && await Ask("look")=="blocked");
                else {
                    Check(Same(State(folder),alarm));
                    Check(await Ask("clear")=="cleared" && await Ask("look")=="paused");
                }
                Check(await Ask("stop")=="accepted/5000");
            },helper);
            Check(code==(behind ? 5 : 0) && Launches==launched);
            Check(Peek(folder)==(behind ? Ledger.Reading.Open : Ledger.Reading.Settled));
            // A seal that was written is taken back by one whole line.
            // Where a stop ended the pause, that is on record behind it.
            if (behind) Failed(point=="pause" ? State(folder) : Unhalted(State(folder)));
        }
    }
    // The last line is "fail" and 32 hex digits, complete.
    static void Failed(byte[] all) {
        string[] line=System.Text.Encoding.ASCII.GetString(all).Split('\n');
        Check(line.Length>2 && line[^1]=="" && line[^2].Length==37 && line[^2].StartsWith("fail ",StringComparison.Ordinal) &&
              Guid.TryParseExact(line[^2][5..],"N",out _));
    }
    // R17. Threads inside a real bound host, against a stop of its own.
    static async Task InnerStop(long end) {
        foreach (string role in new[]{"--race-here","--race-during"}) {
            long until=Math.Min(end,now+7000);
            using var script=await Honest(until,role);
            await script.Say(script.Plain());
            Check((await script.Hear()).StartsWith("alive/",StringComparison.Ordinal));
            // It says so, and this script does not end it. So it ends by itself.
            Check(await script.Hear()=="stop/"+script.Tree.Key);
            await Until(()=>script.Tree.HostSucceeded && script.Tree.TreeEmpty,until);
            Check(script.Tree.Attempts==0 && script.Tree.Aborts==0);
        }
    }
    // R20. The shipped window, with every two of its four ends at once: one stop,
    // one record.
    static async Task PanelPairs(long end) {
        foreach (string pair in new[]{"be","bk","ek","bc","ec","kc"}) await Ends("--race-"+pair,end,queued:2);
    }
}
