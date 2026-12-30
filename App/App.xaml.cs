using System;
using System.Threading;
using Microsoft.UI.Xaml;
namespace Samdive;
public partial class App : Application {
    Mutex? instance;
    EventWaitHandle? wake;
    RegisteredWaitHandle? watcher;
    Desk? panel;
    public App() {
        UnhandledException+=(_,e)=>StartupTrace.Fault(e.Exception);
        AppDomain.CurrentDomain.UnhandledException+=(_,e)=>StartupTrace.Fault(e.ExceptionObject as Exception);
        try { StartupTrace.Load(LaunchStep.ApplicationXaml,InitializeComponent); }
        catch(Exception error) { StartupTrace.Fault(error); throw; }
        StartupTrace.Mark(LaunchStep.ApplicationReady);
        if(StartupTrace.Log.IsEnabled()) {
            var merged=Resources?.MergedDictionaries;
            StartupTrace.Log.Dictionary(merged is { Count:1 } && merged[0] is Microsoft.UI.Xaml.Controls.XamlControlsResources ? 1 : 0);
        }
    }
    protected override void OnLaunched(LaunchActivatedEventArgs args) {
        try { Launch(); }
        catch(Exception error) { StartupTrace.Fault(error); throw; }
    }
    void Launch() {
        StartupTrace.Mark(LaunchStep.Instance);
        string name=@"Local\Samdive."+System.Security.Principal.WindowsIdentity.GetCurrent().User!.Value;
        wake=new EventWaitHandle(false,EventResetMode.AutoReset,name+".wake");
        instance=new Mutex(true,name,out bool first);
        if(!first) { wake.Set(); Exit(); return; }
        StartupTrace.Mark(LaunchStep.WindowConstruction);
        panel=new Desk();
        StartupTrace.Mark(LaunchStep.Watcher);
        watcher=ThreadPool.RegisterWaitForSingleObject(wake,(_,_)=>panel.DispatcherQueue.TryEnqueue(panel.ShowPanel),null,-1,false);
        StartupTrace.Mark(LaunchStep.Show);
        panel.ShowPanel();
        StartupTrace.Log.Shown();
    }
}
