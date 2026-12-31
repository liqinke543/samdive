using System.Diagnostics;
using Samdive.Link;

// The suite, and the processes it puts into cages. Every one of them ends by
// itself in the end, whatever becomes of the suite.
static class Program {
    static int Main(string[] args) {
        switch (args) {
            case ["--test"]: return Cases.Run();
            case ["--exit",var code]: return int.Parse(code);
            case ["--wait"]: Thread.Sleep(40000); return 0;
            // Goes when it is told to, as a supervisor does.
            case ["--until",var name]: return Signal(name).WaitOne(40000) ? 0 : 9;
            // The same, and says first that it lives.
            case ["--until",var ready,var name]: Signal(ready).Set(); return Signal(name).WaitOne(40000) ? 0 : 9;
            case ["--ready",var ready]: Signal(ready).Set(); Thread.Sleep(40000); return 0;
            // Goes at once and leaves a child behind.
            case ["--orphan"]: Again("--wait"); return 0;
            // Fills the cage, waits to be looked at, and tries one more. Then one
            // of them goes, and the same attempt succeeds. Twice in turn: a start
            // that fails for another reason does not follow the free place. The two
            // are told apart by two questions, each with its own limit.
            case ["--many",var full,var go]: {
                var others=new Process[4];
                for (int i=0;i<4;i++) {
                    if (!Lives(out var one)) return 20+i;
                    others[i]=one!;
                }
                Signal(full).Set();
                if (!Signal(go).WaitOne(20000)) return 24;
                for (int i=0;i<2;i++) {
                    int odd=Refused();
                    if (odd!=0) return odd;
                    others[i].Kill();
                    if (!others[i].WaitForExit(10000)) return 26;
                    if (!Lives(out _)) return 27;
                }
                return 3;
            }
            // A cage inside the cage, as the supervisor has one of its own.
            case ["--nest"]: {
                var inner=new Cage();
                Peer.Start(inner,"--exit 0");
                return inner.Ended.Wait(20000) && inner.Ended.Result.Verdict==Verdict.Cleared ? 0 : 7;
            }
            // The owner of a cage that dies without a word, once its child lives.
            case ["--owner",var ready]: {
                Peer.Start(new Cage(),"--ready "+ready);
                if (!Signal(ready).WaitOne(20000)) return 6;
                Process.GetCurrentProcess().Kill();
                return 6;
            }
            // The owner of a cage that is frozen past the last deadline, while its
            // child goes in good order. Zero only if all of that is so.
            case ["--frozen",var ready,var go]: {
                string lives=Guid.NewGuid().ToString("N");
                using var alive=Signal(lives); // there before the child can set it
                var inner=new Cage();
                Peer.Start(inner,"--until "+lives+" "+go);
                if (!alive.WaitOne(20000)) return 30;
                inner.Stop();
                long due=inner.Due;
                Signal(ready).Set();
                if (!inner.Ended.Wait(20000)) return 31;
                if (Environment.TickCount64<due+State.ProofMs || inner.Due!=due) return 32;
                if (!Kernel.Real.Exited(inner.Process!) || Kernel.Real.Code(inner.Process!)!=0) return 33;
                return inner.Ended.Result.Verdict==Verdict.Unproven ? 0 : 34;
            }
            // What cage.ps1 has to refuse.
            case ["--late"]: Console.WriteLine("PASS 1 cage cases"); Thread.Sleep(40000); return 0;
            case ["--leave"]: Again("--brief"); Console.WriteLine("PASS 1 cage cases"); return 0;
            case ["--brief"]: Thread.Sleep(1500); return 0;
            case ["--eight"]: Thread.Sleep(8000); return 0;
            case ["--spill"]: {
                string much=new('x',1000);
                for (int i=0;i<1000;i++) { Console.Out.WriteLine(much); Console.Error.WriteLine(much); }
                return 0;
            }
            // The other suite, and the processes of it (Owned.cs).
            case ["--owned-test"]: return Owned.Run();
            case ["--proxy",var lab]: return Owned.Proxy(lab);
            case ["--fake",var how,var heard]: return Owned.Fake(how,heard);
            case ["--heir",var owner,var other]: return Owned.Inherited(uint.Parse(owner),nint.Parse(other));
            // The third suite, and the processes of it (Pended.cs).
            case ["--pending-test"]: return Pended.Run();
            case ["--pend",..var order]: return Pended.Part(order);
            default: return 8;
        }
    }
    internal static EventWaitHandle Signal(string name) => new(false,EventResetMode.ManualReset,@"Local\LinkTests."+name);
    // Starts one more, and it says that it lives. A slow start has 15 seconds.
    static bool Lives(out Process? made) {
        string ready=Guid.NewGuid().ToString("N");
        using var signal=Signal(ready);
        try { made=Again("--ready "+ready); } catch (System.ComponentModel.Win32Exception) { made=null; return false; }
        var clock=Stopwatch.StartNew();
        while (clock.ElapsedMilliseconds<15000) {
            if (signal.WaitOne(20)) return true;
            if (made.HasExited) return signal.WaitOne(0);
        }
        return false;
    }
    // What Windows says when a job has as many processes as it may have:
    // ERROR_NOT_ENOUGH_QUOTA. Any other number is another failure.
    const int Full=1816;
    // Starts one more in a full cage. It is not made, and for that reason, or it is
    // gone within two seconds and has never said that it lives. Zero then. 25: it was
    // not refused. 10000 and the number: it was not made, and for another reason.
    static int Refused() {
        string ready=Guid.NewGuid().ToString("N");
        using var signal=Signal(ready);
        Process made;
        try { made=Again("--ready "+ready); } catch (System.ComponentModel.Win32Exception error) { return error.NativeErrorCode==Full ? 0 : 10000+error.NativeErrorCode; }
        return made.WaitForExit(2000) && !signal.WaitOne(0) ? 0 : 25;
    }
    static Process Again(string argument) =>
        Process.Start(new ProcessStartInfo(Environment.ProcessPath!,argument) {UseShellExecute=false,CreateNoWindow=true})!;
}

static class Peer {
    static readonly string root=Environment.GetFolderPath(Environment.SpecialFolder.Windows);
    static readonly string runtime=Path.GetFullPath(Path.Combine(System.Runtime.InteropServices.RuntimeEnvironment.GetRuntimeDirectory(),"../../.."));
    internal static void Start(Cage cage,string arguments,string? image=null) =>
        cage.Start(image ?? Environment.ProcessPath!,arguments,AppContext.BaseDirectory,
            ["DOTNET_DISABLE_GUI_ERRORS=1","DOTNET_EnableDiagnostics=0","DOTNET_ROOT_X64="+runtime,"SystemRoot="+root,"windir="+root]);
}
