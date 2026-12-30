using System;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.System;
using Windows.Storage.Streams;
using Forms=System.Windows.Forms;
using static Samdive.Desktop;
namespace Samdive;
public sealed partial class Desk : Window {
    readonly Session s=new();
    readonly nint h;
    readonly Hook hook;
    readonly Forms.NotifyIcon tray=new();
    readonly DispatcherTimer timer=new(){Interval=TimeSpan.FromMilliseconds(100)};
    readonly HttpClient http=new(new HttpClientHandler{AllowAutoRedirect=false,UseCookies=false});
    readonly Keyring keys=new(new Locker());
    string keyNote="";
    Dictation? mic;
    Target? target;
    bool changing, composing, exiting, registered;
    ContentDialog? dialog;
    long Now=>Environment.TickCount64;
    public Desk() {
        StartupTrace.Load(LaunchStep.WindowXaml,InitializeComponent);
        StartupTrace.Mark(LaunchStep.WindowParsed);
        Root.Loaded+=OnRootLoaded;
        StartupTrace.Mark(LaunchStep.NativeWindow);
        h=WinRT.Interop.WindowNative.GetWindowHandle(this);
        hook=Message;
        if(!SetWindowSubclass(h,hook,1,0)) throw new InvalidOperationException();
        AppWindow.Resize(new Windows.Graphics.SizeInt32(1060,810));
        StartupTrace.Mark(LaunchStep.Tray);
        tray.Icon=System.Drawing.SystemIcons.Application;
        tray.Text="Samdive";
        var menu=new Forms.ContextMenuStrip();
        menu.Items.Add("唤起",null,(_,_)=>ShowPanel());
        menu.Items.Add("紧急停止",null,(_,_)=>Clear());
        menu.Items.Add("退出",null,(_,_)=>Leave());
        tray.ContextMenuStrip=menu;
        tray.DoubleClick+=(_,_)=>ShowPanel();
        tray.Visible=true;
        StartupTrace.Mark(LaunchStep.Events);
        Model.SelectionChanged+=Switch;
        WindowsList.SelectionChanged+=(_,_)=>{if(target!=null && WindowsList.SelectedItem!=target) Reset(Phase.Ready,"已撤销旧窗口");};
        Draft.PreviewKeyDown+=Keys;
        Root.AddHandler(UIElement.PointerPressedEvent,new PointerEventHandler((_,ev)=>{
            if(s.State is not (Phase.Checking or Phase.Running or Phase.Approval)) return;
            // Keep explicit controls (especially Stop) reachable.
            var source=ev.OriginalSource as DependencyObject;
            while(source!=null && source!=Root) {
                if(source is Button or ComboBox) return;
                source=Microsoft.UI.Xaml.Media.VisualTreeHelper.GetParent(source);
            }
            Reset(Phase.Paused,"指针接管，已撤权");
        }),true);
        Trial.Unchecked+=(_,_)=>{s.RevokeTrial(); if(s.State==Phase.Approval) Reset(Phase.Ready,"动作试点已关闭");};
        timer.Tick+=(_,_)=>{
            if(target!=null && (!Valid(target) || GetForegroundWindow()!=h)) Reset(Phase.Paused,"窗口变化或用户接管，已释放");
            else if(s.Expired(Now)) Reset(Phase.Ready,"审批超时，已撤销");
        };
        timer.Start();
        Microsoft.Win32.SystemEvents.SessionSwitch+=Lock;
        Closed+=(_,_)=>Microsoft.Win32.SystemEvents.SessionSwitch-=Lock;
        StartupTrace.Mark(LaunchStep.Hotkey);
        RegisterKey(true);
    }
    void OnRootLoaded(object sender,RoutedEventArgs e) {
        Root.Loaded-=OnRootLoaded;
        StartupTrace.Log.Loaded();
        StartupTrace.Mark(LaunchStep.AfterLoaded);
        Root.LayoutUpdated+=OnFirstLayout;
    }
    void OnFirstLayout(object? sender,object e) {
        Root.LayoutUpdated-=OnFirstLayout;
        StartupTrace.Mark(LaunchStep.FirstLayout);
    }
    void Lock(object sender,Microsoft.Win32.SessionSwitchEventArgs e) {
        if(e.Reason is Microsoft.Win32.SessionSwitchReason.SessionLock or Microsoft.Win32.SessionSwitchReason.ConsoleDisconnect or Microsoft.Win32.SessionSwitchReason.RemoteDisconnect)
            DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.High,()=>Reset(Phase.Paused,"会话已锁定或断开"));
    }
    public void ShowPanel() { ShowWindow(h,9); Activate(); SetForegroundWindow(h); Draft.Focus(FocusState.Programmatic); }
    void ChangeKey(object sender,RoutedEventArgs e)=>RegisterKey();
    void RegisterKey(bool initial=false) {
        UnregisterHotKey(h,1);
        registered=RegisterHotKey(h,1,0x4001,new uint[]{83,74,119}[Hot.SelectedIndex]);
        if(initial) StartupTrace.Mark(LaunchStep.InitialRender);
        Render(registered?"快捷键已注册":"快捷键冲突，请改键或使用托盘");
    }
    nint Message(nint hwnd,uint msg,nint w,nint l,nuint id,nuint data) {
        if(msg==0x312){ShowPanel();return 0;}
        if(msg==0x10 && !exiting){HidePanel();return 0;}
        if(msg==0x10D) composing=true;
        if(msg==0x10E) composing=false;
        if(!exiting && ((msg==5 && w==1) || (msg==0x218 && w==4) || (msg==0x1c && w==0 && (mic!=null || target!=null || s.State is Phase.Running or Phase.Checking))))
            Reset(Phase.Paused,"已暂停并释放设备");
        return DefSubclassProc(hwnd,msg,w,l);
    }
    void Render(string? note=null) {
        if(note!=null) Note.Text=note;
        var phase=s.State switch {Phase.Ready=>"就绪",Phase.Checking=>"检查中",Phase.Listening=>"听写中",Phase.Capturing=>"捕获中",Phase.Running=>"等待回复",Phase.Approval=>"等待审批",Phase.Paused=>"已暂停",Phase.Failed=>"连接失败",_=>"已停止"};
        Status.Text=$"{s.Target}　{phase}　麦克风{(mic==null?"关":"开")}　系统声音关　{(s.InFlightImage?"本轮提交单帧":s.Consumed?"帧已消费":s.Window==0?"无共享":s.Armed?$"待发帧 #{s.Frame}":"本地预览")}"+s.Warning+(s.RemoteUnknown?"　本地已停止，远端未知，提交可能已收到":"");
        // Late results of earlier rounds are shown here and never replace the current note.
        History.Text=s.Ledger;
        Ability.Text=s.Capabilities is Caps c ? c.Model+(c.Image?" · 文字及单帧":" · 仅文字") : "能力未确认，仅本地起草";
        Feed.Text=s.State==Phase.Running?s.Reply:s.Transcript;
        if(Draft.Text!=s.Draft) Draft.Text=s.Draft;
        Draft.IsReadOnly=!s.Editable;
        Voice.Content=mic==null?"本地听写":"结束听写";
        Voice.IsEnabled=s.Editable || mic!=null;
        Refresh.IsEnabled=Capture.IsEnabled=WindowsList.IsEnabled=s.Editable;
        CheckServiceButton.IsEnabled=s.Editable && s.Target!=Service.Compatible;
        // A typed key that is neither saved nor discarded blocks checking and sending.
        if(Unsaved) CheckServiceButton.IsEnabled=false;
        Abandon.IsEnabled=s.Editable && keys.Pending;
        Policy.Visibility=Vault.Visibility=s.Target==Service.DeepSeek?Visibility.Visible:Visibility.Collapsed;
        Key.IsEnabled=Save.IsEnabled=Forget.IsEnabled=s.Editable;
        KeyState.Text=keys.Pending?UnsavedNote:keyNote;
        Grant.IsEnabled=s.Editable && s.Window!=0 && s.Capabilities?.Image==true && !s.Armed;
        Scope.Text=s.InFlightImage?"本轮提交中，可能已送达":s.Consumed?"帧已消费并释放":s.Window==0?"未共享":$"{target?.Label} · #{s.Frame} · "+(s.Armed?"将随发送附上":"仅本地");
        Release.IsEnabled=target!=null;
        Card.Visibility=s.State==Phase.Approval?Visibility.Visible:Visibility.Collapsed;
        Pause.Content=s.State is Phase.Paused or Phase.Failed?"恢复编辑":"暂停";
        UpdateSend();
    }
    void UpdateSend()=>Send.IsEnabled=s.Editable && s.Capabilities!=null && !string.IsNullOrWhiteSpace(s.Draft) && s.Draft.Length<=600 && !Unsaved;
    // The sending identity is the saved key that was checked. A key sitting in the input box is
    // not that identity, so nothing is checked or sent until it is saved or explicitly discarded.
    bool Unsaved=>s.Target==Service.DeepSeek && keys.Pending;
    const string UnsavedNote="有新密钥输入过但尚未保存。检查和发送已停用，不会改用已保存的旧密钥。请重新输入并保存，或点“放弃未保存的输入”。";
    void KeyEdited(object sender,RoutedEventArgs e) {
        // Only the length is looked at here. The value is read in TakeKey alone.
        if(sender is PasswordBox box && box.Password.Length>0 && !keys.Pending) { keys.Typed(); Render(UnsavedNote); }
    }
    void DiscardKey(object sender,RoutedEventArgs e) {
        if(!s.Editable || !keys.Pending) return;
        Reset(Phase.Ready,"");
        keys.Discard();
        var state=Keyed();
        Render(state==Keyring.State.Stored && s.Capabilities!=null?"已放弃未保存的输入，继续使用已核对的密钥":
            "已放弃未保存的输入。请核对 DeepSeek 密钥状态并重新检查服务");
    }
    void Example(object sender,RoutedEventArgs e) {
        if(s.Editable && s.Draft.Length==0) Draft.Text="整理评审会议三项待办";
    }
    void Edited(object sender,TextChangedEventArgs e) {
        if(!s.Editable) return;
        s.Draft=Draft.Text;
        if(Send!=null) UpdateSend();
        if(Note!=null && s.Draft.Length>600) Note.Text="超过 600 字符，请缩短再发送";
    }
    void Reset(Phase state,string note) {
        bool running=s.State==Phase.Running;
        long round=s.Epoch;
        s.Halt(state);
        if(running) note+=" "+s.Closing(round,state==Phase.Stopped);
        Trial.IsChecked=false;
        target=null;
        Picture.Source=null;
        WindowsList.ItemsSource=null;
        var old=mic; mic=null;
        try {old?.Dispose();} catch {note+=" · 请检查麦克风状态";}
        Key.Password="";
        dialog?.Hide();
        Render(note);
    }
    void Clear()=>Reset(Phase.Stopped,"本轮已清空。已完成的操作无法回滚。");
    void Stop(object sender,RoutedEventArgs e)=>Clear();
    void Fold(object sender,RoutedEventArgs e)=>HidePanel();
    void HidePanel() { Reset(Phase.Paused,"收起已暂停"); ShowWindow(h,0); }
    void Toggle(object sender,RoutedEventArgs e) {
        if(s.State is Phase.Paused or Phase.Failed) Reset(Phase.Ready,"已恢复编辑，已提交或结果未知的任务请勿重发");
        else Reset(Phase.Paused,"已撤销全部许可");
    }
    void Leave() {
        exiting=true;
        // Frames whose continuation will never run are cleared first and whatever else fails,
        // and a capture that is still in flight can no longer hand a frame to anyone.
        try { timer.Stop(); Clear(); }
        finally { FrameLease.Sweep(true); }
        try { tray.Dispose(); http.Dispose(); } catch { }
        if(registered) UnregisterHotKey(h,1);
        Close();
    }
    void Quit(object sender,RoutedEventArgs e)=>Leave();
    void Keys(object sender,KeyRoutedEventArgs e) {
        if(e.Handled) return;
        if(e.Key==VirtualKey.Escape){e.Handled=true;Clear();}
        if(e.Key==VirtualKey.Enter && Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Control)
            .HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down)) { e.Handled=true; if(!composing) Submit(sender,e); }
    }
    async void Switch(object sender,SelectionChangedEventArgs e) {
        if(changing || Model.SelectedIndex<0) return;
        var choice=(Service)Model.SelectedIndex;
        changing=true; Model.SelectedIndex=(int)s.Target;
        try {
            dialog=new ContentDialog{XamlRoot=Root.XamlRoot,Title="清空会话并切换到 "+choice+"？",Content="草稿、画面、待批操作及历史均会清空。",PrimaryButtonText="清空并切换",CloseButtonText="取消",DefaultButton=ContentDialogButton.Close};
            var at=s.Mark();
            if(await dialog.ShowAsync()==ContentDialogResult.Primary && s.Current(at)) {
                s.Switch(choice); if(choice==Service.DeepSeek) Keyed(); Reset(Phase.Ready,"已隔离旧会话，请重新检查服务"); Model.SelectedIndex=(int)choice;
            }
        } finally { dialog=null; changing=false; }
    }
    // Every asynchronous continuation reports through its own stamp. Only the operation that is
    // still current (same conversation, round and draft version) may write the note.
    void Tell(Session.Stamp at,string note) { if(s.Current(at)) Render(note); else Render(); }
    async void Startup(object sender,RoutedEventArgs e) {
        var at=s.Mark();
        try {
            var task=await Windows.ApplicationModel.StartupTask.GetAsync("SamdiveStartup");
            if(task.State==Windows.ApplicationModel.StartupTaskState.Enabled) task.Disable();
            else if(task.State==Windows.ApplicationModel.StartupTaskState.Disabled) await task.RequestEnableAsync();
            Tell(at,"开机启动状态 · "+task.State);
        } catch { Tell(at,"请在安装 MSIX 后通过 Windows 启动应用设置管理"); }
    }
    void LaunchPilot(object sender,RoutedEventArgs e) {
        if(!s.Editable) return;
        Reset(Phase.Ready,"打开后返回工作台并重新选窗");
        try {
            using var child=System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(
                System.IO.Path.Combine(AppContext.BaseDirectory,"Pilot","Pilot.exe")) {UseShellExecute=false});
        } catch {Render("无法启动 Pilot，请核对安装");}
    }
    void Takeover(object sender,KeyRoutedEventArgs e) {
        if(e.Key==VirtualKey.Escape) {e.Handled=true; Clear();return;}
        if(s.State is (Phase.Approval or Phase.Running or Phase.Checking) && e.Key is not (VirtualKey.Tab or VirtualKey.Shift or VirtualKey.Enter or VirtualKey.Space)) {
            e.Handled=true;
            Reset(Phase.Paused,"已接管，待批已撤销");
        }
    }
    string TakeKey() {
        var value=Key.Password;
        Key.Password="";
        return value;
    }
    Keyring.State Keyed() {
        var state=keys.Status();
        keyNote=(state switch {
            Keyring.State.Stored=>"已保存专用密钥，仅存于 Windows 凭据库",
            Keyring.State.Missing=>"尚未保存专用密钥",
            Keyring.State.Ambiguous=>"无法确认哪一个已保存条目在用，已拒绝读取，请移除后重新保存",
            _=>"系统凭据库不可用或无法确认归属，已拒绝使用"
        })+(keys.Foreign>0?$"。另有 {keys.Foreign} 个无法确认归属的同名条目，未读取，也不会删除":"");
        return state;
    }
    void SaveKey(object sender,RoutedEventArgs e) {
        if(!s.Editable || s.Target!=Service.DeepSeek) return;
        var value=TakeKey();
        Reset(Phase.Ready,"");
        // A new account generation, whatever the outcome: nothing issued before may complete
        // against the key that is stored afterwards.
        s.Rekey();
        string note;
        try { keys.Save(value);
            note=keys.Status()==Keyring.State.Stored?"已保存到 Windows 凭据库，请重新检查服务":"已写入，但无法确认当前条目，请移除后重新保存";
            if(keys.Leftover) note+="。旧条目未能清除，已不再读取"; }
        catch(ArgumentException) { note="未保存。密钥应为 8 至 512 个可见 ASCII 字符。使用前须重新检查 DeepSeek 服务"; }
        catch { note=keys.Doubt?"保存结果无法确认，已停止读取本应用的密钥。请点“移除已保存密钥”后重新保存并检查 DeepSeek 服务":"未保存。请核对凭据库，若登记已满请先移除本应用密钥再保存。使用前须重新检查 DeepSeek 服务"; }
        value="";
        Keyed(); Render(note);
    }
    void ForgetKey(object sender,RoutedEventArgs e) {
        if(!s.Editable || s.Target!=Service.DeepSeek) return;
        Reset(Phase.Ready,"");
        s.Rekey();
        string note;
        try { note=keys.Remove()>0?"已移除本应用保存的密钥，请重新检查服务":"没有本应用保存的密钥"; }
        catch { note="移除未完成，已停止读取。请再次移除并确认，保存后重新检查 DeepSeek 服务"; }
        Keyed(); Render(note);
    }
    IProvider Provider(string key,Request? request=null) {
        var queue=DispatcherQueue;
        long version=keys.Revision;
        return s.Target switch {
            Service.Codex=>new Codex(()=>new Stdio(),Isolation.Unavailable),
            Service.DeepSeek=>new DeepSeek(key,http,request?.Delivery ??
                s.Transport(a=>queue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low,()=>a()),
                    ()=>!exiting && keys.Revision==version && keys.CanDeliver() && GetForegroundWindow()==h),request,s.Capabilities),
            _=>new Unknown()
        };
    }
    // Single exit for every asynchronous result. The round is settled by its own identity; the
    // note, the state and the draft change only when that operation is still the current one.
    void Finish(Session.Stamp at,Exception? error,Caps? used=null) {
        var verdict=s.Resolve(at,error,used);
        if(verdict.Current && error!=null) Reset(Phase.Failed,verdict.Note);
        // A late terminal of the round that was just closed may correct its own warning,
        // provided nothing newer has happened. Otherwise only the history is refreshed.
        else if(!verdict.Current && verdict.Note.Length>0) Render(verdict.Note);
        else Render();
    }
    async void Probe(object sender,RoutedEventArgs e) {
        if(!s.Editable) return;
        if(Unsaved) { Render(UnsavedNote); return; }
        Reset(Phase.Ready,""); var id=s.Begin(Phase.Checking); var at=s.Mark(); Render();
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(s.Token);
        try {
            // The stored key is read here, on the dispatcher and inside this operation. No later read exists.
            if(s.Target==Service.DeepSeek) Keyed();
            var p=Provider(s.Target==Service.DeepSeek?keys.Take():"");
            timeout.CancelAfter(TimeSpan.FromSeconds(20));
            var work=Task.Run(()=>p.Probe(timeout.Token));
            // The interface stops waiting at the deadline; the owner still receives the late result.
            if(!await Patience.Wait(work,timeout.Token) && s.Current(at)) Finish(at,new TimeoutException());
            var caps=await work;
            if(s.Current(at)){s.Checked(id,caps); Render("已核对能力。更换或移除密钥后须重新检查");}
            else Render();
        } catch(Exception err){Finish(at,err);}
    }
    async void Submit(object sender,RoutedEventArgs e) {
        // Covers the button and Ctrl + Enter alike.
        if(Unsaved) { if(s.Editable) Render(UnsavedNote); return; }
        if(s.Editable && s.Target==Service.DeepSeek && s.Capabilities!=null && Keyed()!=Keyring.State.Stored) {
            Render("请先保存专用密钥并重新检查服务"); return;
        }
        var request=s.Submit(composing,target==null || Valid(target) && GetForegroundWindow()==h,Trial.IsChecked==true);
        if(request==null){if(target!=null && (s.Window==0 || !Valid(target))) Reset(Phase.Ready,"目标失效");return;}
        var id=s.Epoch; var caps=s.Capabilities!; var at=s.Mark();
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(s.Token);
        try {
            Trial.IsEnabled=false;
            var queue=DispatcherQueue;
            long version=keys.Revision;
            request=s.Bind(request,a=>queue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low,()=>a()),()=>
                !exiting && keys.Revision==version && (s.Target!=Service.DeepSeek || keys.CanDeliver()) && GetForegroundWindow()==h && (request.Image==null || (Valid(target) && GetForegroundWindow()==h && s.Window==target!.H)));
            // The stored key is read here, on the dispatcher and inside the submitted round. No later read exists.
            var provider=Provider(s.Target==Service.DeepSeek?keys.Take():"",request);
            Render(request.Image==null?"只发送文字":"已消费一帧授权");
            timeout.CancelAfter(TimeSpan.FromMinutes(2));
            // Final authorization must use the entire response, regardless of UI queue ordering.
            var full=new System.Text.StringBuilder();
            var work=Task.Run(()=>provider.Run(caps,request,part=>{
                if(part.Length>65536-full.Length) throw new ServiceError(Fault.Context);
                full.Append(part);
                if(!queue.TryEnqueue(()=>{
                    if(!s.Current(at) || s.State!=Phase.Running) return;
                    s.Append(id,part);
                    Feed.Text=s.Reply;
                })) throw new OperationCanceledException();
            },timeout.Token));
            // The interface stops waiting at the deadline. The transport owner keeps the task
            // and the round is still settled whenever the transport really ends.
            if(!await Patience.Wait(work,timeout.Token) && s.Current(at)) Finish(at,new TimeoutException(),caps);
            await work;
            // Remote settlement first, independent of any local deadline or display failure.
            if(!s.Current(at)) { Finish(at,null,caps); return; }
            s.Resolve(at,null,caps);
            if(full.Length==0) throw new ServiceError(Fault.Protocol);
            s.Reply=full.ToString();
            s.Complete(id,false,Now);
            Picture.Source=null; target=null; Trial.IsChecked=false; WindowsList.ItemsSource=null;
            Render(s.State==Phase.Approval?"请核对后决定":"本轮结束，未执行桌面动作。可手动切页。");
            if(s.State==Phase.Approval) Deny.Focus(FocusState.Programmatic);
        } catch(Exception err){Finish(at,err,caps);}
        finally {if(request.Image!=null) Array.Clear(request.Image);}
    }
    async void Talk(object sender,RoutedEventArgs e) {
        if(mic!=null) {
            try {mic.Finish(); Voice.IsEnabled=false;} catch {Reset(Phase.Ready,"听写中断，请键入");}
            return;
        }
        if(!s.Editable) return;
        Reset(Phase.Ready,""); var id=s.Begin(Phase.Listening); var at=s.Mark();
        try {
            mic=new Dictation(); Render("再次点击结束，转写仅填入草稿");
            var text=await mic.Start().WaitAsync(TimeSpan.FromMinutes(2),s.Token);
            if(!s.Current(at)) return;
            s.Dictated(id,text); Reset(Phase.Ready,"请核对转写再发送");
        } catch { if(s.Current(at)) Reset(Phase.Ready,"请检查麦克风权限和中文离线识别包，或直接键入"); }
    }
    void Enumerate(object sender,RoutedEventArgs e) {
        if(!s.Editable) return;
        Reset(Phase.Ready,"选窗后点击捕获，预览不会上传");
        WindowsList.ItemsSource=Desktop.List();
    }
    async void Preview(object sender,RoutedEventArgs e) {
        if(!s.Editable || WindowsList.SelectedItem is not Target selected) return;
        Picture.Source=null; target=selected;
        var id=s.Begin(Phase.Capturing); var at=s.Mark(); Render("仅捕获所选窗口");
        try {
            var token=s.Token;
            // One owner throughout: the capture hands over its lease, never a bare array.
            using var owned=await Freeze.One(selected,token);
            var png=owned.Bytes;
            if(!s.Current(at)) return;
            using var stream=new InMemoryRandomAccessStream();
            using var writer=new DataWriter(stream);
            writer.WriteBytes(png); await writer.StoreAsync().AsTask(token); writer.DetachStream(); stream.Seek(0);
            var image=new BitmapImage(); await image.SetSourceAsync(stream).AsTask(token);
            if(!s.Current(at)) return;
            if(!Valid(selected)) throw new InvalidOperationException();
            // The session takes the frame only from a lease that still really holds it.
            if(!owned.Transfer()) throw new InvalidOperationException();
            s.Preview(id,selected.H,png); Picture.Source=image;
            Render("仅在本机预览，当前未开放图像外发");
        } catch {if(s.Current(at)) Reset(Phase.Ready,"无法安全捕获，请重新选择或仅发文字");}
    }
    void Arm(object sender,RoutedEventArgs e) {
        if(!s.Editable || target==null) return;
        if(!Valid(target)){Reset(Phase.Ready,"目标已失效");return;}
        s.Grant(s.Epoch,s.Frame); Render("点击停止共享可撤销");
    }
    void Unshare(object sender,RoutedEventArgs e) { if(target!=null) Reset(Phase.Ready,"已撤销，已发内容无法收回"); }
    void Reject(object sender,RoutedEventArgs e) { if(s.State==Phase.Approval) Reset(Phase.Ready,"已拒绝，未操作"); }
    void Approve(object sender,RoutedEventArgs e) {
        if(s.State==Phase.Approval) Reset(Phase.Ready,"动作执行未开放，请手动切页");
    }
}
