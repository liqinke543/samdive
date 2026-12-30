using System;
using System.Threading;
using Microsoft.UI.Xaml;
namespace Samdive;
public partial class App : Application {
    Mutex? instance;
    EventWaitHandle? wake;
    RegisteredWaitHandle? watcher;
    Desk? panel;
    public App() { InitializeComponent(); }
    protected override void OnLaunched(LaunchActivatedEventArgs args) {
        string name=@"Local\Samdive."+System.Security.Principal.WindowsIdentity.GetCurrent().User!.Value;
        wake=new EventWaitHandle(false,EventResetMode.AutoReset,name+".wake");
        instance=new Mutex(true,name,out bool first);
        if(!first) { wake.Set(); Exit(); return; }
        panel=new Desk();
        watcher=ThreadPool.RegisterWaitForSingleObject(wake,(_,_)=>panel.DispatcherQueue.TryEnqueue(panel.ShowPanel),null,-1,false);
        panel.ShowPanel();
    }
}
