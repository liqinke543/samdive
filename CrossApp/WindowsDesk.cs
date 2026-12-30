using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Automation;

namespace Samdive.CrossApp;

sealed class WindowsDesk : IDesk {
    [StructLayout(LayoutKind.Sequential)]
    struct LastInput { public uint Size, Tick; }
    [DllImport("user32.dll")] static extern bool GetLastInputInfo(ref LastInput info);
    [DllImport("user32.dll")] static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(nint hwnd,out uint pid);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(nint hwnd);
    [DllImport("user32.dll")] static extern bool IsIconic(nint hwnd);
    [DllImport("user32.dll")] static extern bool IsWindowEnabled(nint hwnd);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern nint GetProp(nint hwnd,string key);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern bool SetProp(nint hwnd,string key,nint value);
    delegate void Changed(nint hook,uint evt,nint hwnd,int obj,int child,uint thread,uint time);
    [DllImport("user32.dll")] static extern nint SetWinEventHook(uint start,uint end,nint module,
        Changed callback,uint pid,uint thread,uint flags);
    [DllImport("user32.dll")] static extern bool UnhookWinEvent(nint hook);

    const string Birth="Samdive.Sample.Birth", Control="Samdive.Sample.Control", Version="Samdive.Sample.Version";
    public static void Publish(nint hwnd,long birth,long control,long version) {
        if (!SetProp(hwnd,Birth,(nint)birth) || !SetProp(hwnd,Control,(nint)control) ||
            !SetProp(hwnd,Version,(nint)version)) throw new InvalidOperationException();
    }
    internal sealed record Pin(Process Owner,nint Handle,long Born,long WindowId,long ControlId,long Revision) {
        public static Pin Capture(Process p,nint hwnd) =>
            new(p,hwnd,p.StartTime.ToFileTimeUtc(),GetProp(hwnd,Birth),GetProp(hwnd,Control),GetProp(hwnd,Version));
        public FieldVersion Stamp=>new($"{Owner.Id}/{Born}/{Handle}/{WindowId}/{ControlId}",Revision);
        public void Verify() {
            if (Handle==0 || Owner.HasExited || Owner.StartTime.ToFileTimeUtc()!=Born ||
                WindowId<=0 || ControlId<=0 || Revision<=0 ||
                GetWindowThreadProcessId(Handle,out var id)==0 || id!=Owner.Id ||
                !IsWindowVisible(Handle) || IsIconic(Handle) || !IsWindowEnabled(Handle) ||
                GetProp(Handle,Birth)!=WindowId || GetProp(Handle,Control)!=ControlId ||
                GetProp(Handle,Version)!=Revision)
                throw new Rejected(Failure.Changed);
        }
    }
    static uint Input() {
        LastInput state=new(){Size=(uint)Marshal.SizeOf<LastInput>()};
        if (!GetLastInputInfo(ref state)) throw new InvalidOperationException();
        return state.Tick;
    }

    readonly Dictionary<Role,Pin> windows;
    readonly Dictionary<Role,int[]> ids=new();
    readonly uint baseline;
    readonly Changed watch;
    readonly nint hook,focusHook;
    long generation;
    Role selected=Role.Panel;

    public WindowsDesk(Pin panel, Pin orders, Pin draft, Action revoke) {
        windows=new(){[Role.Panel]=panel,[Role.Orders]=orders,[Role.Draft]=draft};
        if (windows.Values.Select(p=>p.Owner.Id).Distinct().Count()!=3)
            throw new InvalidOperationException();
        watch=(_,_,_,_,_,_,_)=>{
            Interlocked.Increment(ref generation);
            revoke();
        };
        hook=SetWinEventHook(3,3,0,watch,0,0,0);
        if (hook==0) throw new InvalidOperationException();
        focusHook=SetWinEventHook(0x8005,0x8005,0,watch,0,0,0);
        try {
            if (focusHook==0) throw new InvalidOperationException();
            baseline=Input();
            Snapshot(Role.Panel);
        } catch { Detach(); throw; }
    }
    public void Detach() {
        bool ok=UnhookWinEvent(hook);
        if (focusHook!=0) ok &= UnhookWinEvent(focusHook);
        if (!ok) Environment.FailFast("Cannot detach foreground monitor");
        GC.KeepAlive(watch);
    }
    public bool InputChanged() {
        try { return Input()!=baseline || Volatile.Read(ref generation)!=0 ||
                     GetForegroundWindow()!=windows[Role.Panel].Handle; }
        catch { return true; }
    }
    public SnapshotPair Snapshot(Role expected) {
        foreach (var pin in windows.Values) pin.Verify();
        if (InputChanged() || expected!=selected) throw new Rejected(Failure.Changed);
        return new(windows[Role.Orders].Stamp,windows[Role.Draft].Stamp,baseline,0);
    }
    public void Select(Role from,Role to) {
        Snapshot(from);
        selected=to;
        Snapshot(to);
    }
    public Reading Read(Role role) {
        Snapshot(selected);
        var pin=windows[role];
        var root=AutomationElement.FromHandle(pin.Handle);
        if (root.Current.ProcessId!=pin.Owner.Id || root.Current.NativeWindowHandle!=pin.Handle.ToInt64())
            throw new InvalidOperationException();
        var fields=root.FindAll(TreeScope.Descendants,
            new PropertyCondition(AutomationElement.AutomationIdProperty,$"{role}-{pin.ControlId}"));
        if (fields.Count!=1) throw new InvalidOperationException();
        var edit=fields[0];
        var info=edit.Current;
        if (info.ProcessId!=pin.Owner.Id || info.ControlType!=ControlType.Edit ||
            !info.IsEnabled || info.IsOffscreen ||
            edit.GetCurrentPropertyValue(AutomationElement.IsPasswordProperty,true) is not false)
            throw new InvalidOperationException();
        var id=edit.GetRuntimeId();
        if (id.Length==0 || (ids.TryGetValue(role,out var prior) && !prior.SequenceEqual(id)))
            throw new InvalidOperationException();
        ids[role]=id;
        var pattern=(ValuePattern)edit.GetCurrentPattern(ValuePattern.Pattern);
        if (pattern.Current.IsReadOnly!=(role==Role.Orders)) throw new InvalidOperationException();
        Snapshot(selected);
        string value=pattern.Current.Value;
        Snapshot(selected);
        return new(pin.Stamp,value);
    }
    public void Fill(WriteIntent intent,Action submit) {
        // No trusted atomic transaction spans these two UIA providers, foreground
        // delivery and user input. A fresh snapshot alone is insufficient.
        throw new Rejected(Failure.Unproven);
    }
}
