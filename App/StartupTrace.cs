using System;
using System.Diagnostics.Tracing;
using System.Threading;
using System.Runtime.ExceptionServices;

namespace Samdive;

internal enum LaunchStep {
    ApplicationXaml=1, ApplicationReady=2, Instance=3, WindowConstruction=4,
    WindowXaml=5, HotDefault=6, NativeWindow=7, Tray=8, Events=9, Hotkey=10,
    Watcher=11, Show=12, ShowReturned=13, ModelDefault=14, InitialRender=15,
    AfterLoaded=16, FirstLayout=17, WindowParsed=18
}

// Opt-in ETW only. No exception text, stack, paths, window contents or identifiers.
[EventSource(Name="Samdive-Startup", Guid="79174622-e1af-4203-93b5-4551813f1030")]
internal sealed class StartupTrace : EventSource {
    internal static readonly StartupTrace Log=new();
    static int current;
    [ThreadStatic] static int observing;
    [ThreadStatic] static int count;
    [ThreadStatic] static bool reporting;

    // Observe only this UI thread during the synchronous XAML load. A handled
    // first-chance exception is a clue, never a verdict about the crash.
    [NonEvent]
    internal static void Load(LaunchStep step,Action initialize) {
        Mark(step);
        if(!Log.IsEnabled()) { initialize(); return; }
        count=0;
        observing=(int)step;
        AppDomain.CurrentDomain.FirstChanceException+=Observe;
        try { initialize(); }
        finally {
            observing=0;
            AppDomain.CurrentDomain.FirstChanceException-=Observe;
        }
    }

    [NonEvent]
    static void Observe(object? sender,FirstChanceExceptionEventArgs args) {
        if(observing==0 || reporting || count>=8) return;
        reporting=true;
        try { Log.First(observing,++count,args.Exception.HResult); }
        finally { reporting=false; }
    }

    [NonEvent]
    internal static void Mark(LaunchStep step) {
        Volatile.Write(ref current,(int)step);
        Log.Stage((int)step);
    }

    [NonEvent]
    internal static void Fault(Exception? error) {
        Log.Failure(Volatile.Read(ref current),error?.HResult ?? 0,error?.InnerException?.HResult ?? 0);
    }

    [NonEvent]
    internal void Shown() {
        // Loaded can be raised synchronously inside Activate.
        Interlocked.CompareExchange(ref current,(int)LaunchStep.ShowReturned,(int)LaunchStep.Show);
        Stage((int)LaunchStep.ShowReturned);
    }

    [Event(1)]
    public void Stage(int step)=>WriteEvent(1,step);
    [Event(2,Level=EventLevel.Error)]
    public void Failure(int step,int hresult,int innerHresult)=>WriteEvent(2,step,hresult,innerHresult);
    [Event(3)]
    public void Loaded()=>WriteEvent(3);
    [Event(4)]
    public void First(int step,int sequence,int hresult)=>WriteEvent(4,step,sequence,hresult);
    [Event(5)]
    public void Dictionary(int controlsPresent)=>WriteEvent(5,controlsPresent);
}
