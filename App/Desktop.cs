using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.IO;
using System.Windows.Automation;
using System.Speech.Recognition;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Windows.Security.Credentials;

namespace Samdive;
public record Target(nint H,uint Pid,long Birth,string Label,Desktop.Box Bounds,uint Scale) {
    public override string ToString()=>Label;
}
public static class Desktop {
    [StructLayout(LayoutKind.Sequential)]
    public struct Box { public int Left,Top,Right,Bottom; }
    public delegate nint Hook(nint h,uint msg,nint w,nint l,nuint id,nuint data);
    delegate bool Each(nint h,nint arg);
    [DllImport("comctl32")] public static extern bool SetWindowSubclass(nint h,Hook hook,nuint id,nuint data);
    [DllImport("comctl32")] public static extern nint DefSubclassProc(nint h,uint msg,nint w,nint l);
    [DllImport("user32")] public static extern bool RegisterHotKey(nint h,int id,uint modifiers,uint key);
    [DllImport("user32")] public static extern bool UnregisterHotKey(nint h,int id);
    [DllImport("user32")] public static extern nint GetForegroundWindow();
    [DllImport("user32")] public static extern bool SetForegroundWindow(nint h);
    [DllImport("user32")] public static extern bool ShowWindow(nint h,int mode);
    [DllImport("user32")] static extern bool EnumWindows(Each callback,nint arg);
    [DllImport("user32")] static extern bool IsWindowVisible(nint h);
    [DllImport("user32")] static extern bool IsIconic(nint h);
    [DllImport("user32")] static extern bool GetWindowRect(nint h,out Box box);
    [DllImport("user32")] static extern uint GetDpiForWindow(nint h);
    [DllImport("user32")] static extern uint GetWindowThreadProcessId(nint h,out uint pid);
    [DllImport("user32")] static extern nint GetShellWindow();
    [DllImport("user32")] static extern nint GetWindow(nint h,uint cmd);
    [DllImport("user32")] static extern bool GetWindowDisplayAffinity(nint h,out uint flags);
    [DllImport("dwmapi")] static extern int DwmGetWindowAttribute(nint h,int attr,out int value,int size);
    [DllImport("user32",CharSet=CharSet.Unicode)] static extern int GetWindowText(nint h,StringBuilder text,int size);
    static Target? Read(nint h) {
        try {
            if(h==0 || h==GetShellWindow() || !IsWindowVisible(h) || IsIconic(h) || GetWindow(h,4)!=0 ||
                !GetWindowRect(h,out var rect) || !GetWindowDisplayAffinity(h,out uint flags) || flags!=0 ||
                DwmGetWindowAttribute(h,14,out int cloak,4)!=0 || cloak!=0) return null;
            GetWindowThreadProcessId(h,out uint pid);
            if(pid==Environment.ProcessId) return null;
            using var proc=Process.GetProcessById((int)pid);
            var label=new StringBuilder(512);
            if(GetWindowText(h,label,512)==0 || proc.ProcessName is "explorer" or "ShellExperienceHost" or "StartMenuExperienceHost" or "ApplicationFrameHost") return null;
            return new(h,pid,proc.StartTime.ToFileTimeUtc(),label.ToString(),rect,GetDpiForWindow(h));
        } catch { return null; }
    }
    public static List<Target> List() {
        var items=new List<Target>();
        EnumWindows((h,_)=>{if(Read(h) is Target t) items.Add(t);return true;},0);
        return items;
    }
    public static bool Valid(Target? t)=>t!=null && Read(t.H)==t;
    // Read-only inspection on a worker. Never issue Select without a trusted input monitor.
    internal static Task<Snapshot?> Inspect(Target t,nint owner,long epoch,long input,long frame,CancellationToken token) =>
        Task.Run<Snapshot?>(()=>{
            token.ThrowIfCancellationRequested();
            if(!Valid(t) || GetForegroundWindow()!=owner || t.Label!="Samdive Pilot") return null;
            using var proc=Process.GetProcessById((int)t.Pid);
            if(!string.Equals(proc.MainModule?.FileName,Path.Combine(AppContext.BaseDirectory,"Pilot","Pilot.exe"),StringComparison.OrdinalIgnoreCase)) return null;
            var root=AutomationElement.FromHandle(t.H);
            var tabs=root.FindAll(TreeScope.Descendants,new PropertyCondition(AutomationElement.ControlTypeProperty,ControlType.TabItem));
            if(tabs.Count!=2 || tabs[0].Current.Name!="概览" || tabs[1].Current.Name!="趋势" ||
                tabs[1].Current.ProcessId!=t.Pid || !tabs[1].Current.IsEnabled || tabs[1].Current.IsOffscreen ||
                !tabs[1].TryGetCurrentPattern(SelectionItemPattern.Pattern,out var pattern) ||
                ((SelectionItemPattern)pattern).Current.IsSelected) return null;
            string identity=string.Join(".",tabs[1].GetRuntimeId());
            string layout=$"{tabs[0].Current.BoundingRectangle}/{tabs[1].Current.BoundingRectangle}";
            token.ThrowIfCancellationRequested();
            return Valid(t) && identity.Length>0 && GetForegroundWindow()==owner ?
                new Snapshot(epoch,input,t.H,identity,layout,frame,t.Birth) : null;
        },token).WaitAsync(TimeSpan.FromSeconds(2),token);
}
// Windows Credential Locker reference. The secret value exists only inside Add and Reveal and
// is never written to a file, a setting or a log. The owner tag is a random, non-secret marker
// in package-private settings; without package identity ownership cannot be confirmed and
// every credential operation is refused.
public sealed class Locker : IVault {
    const string Slot="CredentialOwner",Pointer="CredentialSlot",Record="CredentialSlots";
    const string Journal="CredentialChangePending";
    static IDictionary<string,object> Settings()=>Windows.Storage.ApplicationData.Current.LocalSettings.Values;
    static string? ReadName(string key,int length) {
        if(!Settings().TryGetValue(key,out var item)) return null;
        return item is string text && text.Length==length ? text : throw new ServiceError(Fault.Login);
    }
    public bool Unresolved {
        get {
            var store=Settings();
            // Pre-journal installations cannot prove whether their last switch finished.
            if(!store.TryGetValue(Journal,out var marker)) return store.ContainsKey(Pointer) || store.ContainsKey(Record);
            return marker is bool flag ? flag : throw new ServiceError(Fault.Login);
        }
        set => Settings()[Journal]=value;
    }
    public string? Owner => ReadName(Slot,32);
    public string? Claim() {
        if(Owner is string known) return known;
        var store=Settings();
        if(store.ContainsKey(Pointer) || store.ContainsKey(Record)) throw new ServiceError(Fault.Login);
        var tag=Guid.NewGuid().ToString("N");
        store[Slot]=tag;
        return Owner==tag ? tag : throw new ServiceError(Fault.Login);
    }
    public string? Active => ReadName(Pointer,65);
    // Only a name derived from the owner tag (tag, dot, 32 hex digits) is ever stored here.
    public void Activate(string? user) {
        var store=Settings();
        if(user==null) { store.Remove(Pointer); return; }
        if(!Keyring.Slot(user,Owner) || !Enlisted.Contains(user)) throw new ServiceError(Fault.Login);
        store[Pointer]=user;
    }
    // Names only, never values. Anything that is not an exact name under the current tag is dropped on read.
    public IReadOnlyList<string> Enlisted {
        get {
            if(!Settings().TryGetValue(Record,out var value)) return Array.Empty<string>();
            if(value is not string text) throw new ServiceError(Fault.Login);
            var owner=Owner ?? throw new ServiceError(Fault.Login);
            return text.Split(';').Where(x=>Keyring.Slot(x,owner)).Distinct().ToList();
        }
    }
    void Write(IDictionary<string,object> store,IEnumerable<string> names) {
        var list=names.ToList();
        // A settings value is small. More than a few names means removals keep failing; refuse to grow.
        if(list.Count>Keyring.Capacity) throw new ServiceError(Fault.Login);
        if(list.Count==0) store.Remove(Record); else store[Record]=string.Join(';',list);
    }
    public void Enlist(string user) {
        var store=Settings();
        if(!Keyring.Slot(user,Owner)) throw new ServiceError(Fault.Login);
        Write(store,Enlisted.Append(user).Distinct());
    }
    public void Delist(string user) {
        var store=Settings();
        Write(store,Enlisted.Where(x=>x!=user));
    }
    // Names only. RetrieveAll does not fail on an empty locker and never loads a password.
    public IReadOnlyList<Secret> List()=>new PasswordVault().RetrieveAll().Where(c=>c.Resource==Keyring.Resource)
        .Select(c=>new Secret(c.Resource,c.UserName)).ToList();
    static PasswordCredential Exact(PasswordVault vault,Secret entry) {
        var credential=vault.Retrieve(entry.Resource,entry.User);
        if(credential.Resource!=entry.Resource || credential.UserName!=entry.User) throw new ServiceError(Fault.Login);
        return credential;
    }
    public string Reveal(Secret entry) {
        var credential=Exact(new PasswordVault(),entry);
        credential.RetrievePassword();
        return credential.Password;
    }
    public void Add(Secret entry,string value)=>new PasswordVault().Add(new PasswordCredential(entry.Resource,entry.User,value));
    public void Remove(Secret entry) {
        var vault=new PasswordVault();
        vault.Remove(Exact(vault,entry));
    }
}
public sealed class Dictation : IDisposable {
    readonly SpeechRecognitionEngine engine;
    readonly StringBuilder text=new();
    readonly TaskCompletionSource<string> result=new(TaskCreationOptions.RunContinuationsAsynchronously);
    public Dictation() {
        var language=SpeechRecognitionEngine.InstalledRecognizers().First(r=>r.Culture.Name=="zh-CN");
        engine=new SpeechRecognitionEngine(language);
        engine.SpeechRecognized+=(_,e)=>text.Append(e.Result.Text);
        engine.RecognizeCompleted+=(_,e)=>{
            if(e.Error!=null || e.Cancelled) result.TrySetException(new InvalidOperationException());
            else result.TrySetResult(text.ToString());
        };
    }
    public Task<string> Start() {
        engine.LoadGrammar(new DictationGrammar());
        engine.SetInputToDefaultAudioDevice();
        engine.RecognizeAsync(RecognizeMode.Multiple);
        return result.Task;
    }
    public void Finish()=>engine.RecognizeAsyncStop();
    public void Dispose() {
        result.TrySetCanceled();
        try { engine.RecognizeAsyncCancel(); } finally { engine.Dispose(); }
    }
}
