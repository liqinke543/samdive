using System.Diagnostics;
using System.Security.Principal;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;

namespace Samdive.CrossApp;

static class Program {
    // Bound every field before serializing the first record.
    internal static string Packet(Exception error) {
        static string Field(string? value,bool type) {
            if (string.IsNullOrEmpty(value) || value.Length>(type ? 44 : 32)) return "Unknown";
            string pattern=type ? @"\A(?:System\.|Microsoft\.|Samdive\.CrossApp\.)[A-Za-z0-9_.+\x60]+\z"
                                : @"\A[A-Za-z0-9_.<>\x60]+\z";
            return System.Text.RegularExpressions.Regex.IsMatch(value,pattern) ? value : "Unknown";
        }
        static string Kind(Exception e) {
            var type=e.GetType();
            if (type.IsGenericType) type=type.GetGenericTypeDefinition();
            return Field(type.FullName,true);
        }
        static string Site(StackFrame? frame) {
            var method=frame?.GetMethod();
            if (method==null) return "Unknown";
            string owner=method.DeclaringType?.Name ?? "Unknown";
            string name=method.Name=="MoveNext" && owner.StartsWith('<') && owner.IndexOf('>')>1
                ? owner[1..owner.IndexOf('>')]+".MoveNext" : owner+"."+method.Name;
            return Field(name.Replace('|','_'),false);
        }
        var stack=new StackTrace(error,false);
        if (error is ExitOrderFailure) {
            // Both type fields have a dedicated wire alias. Keep the original
            // time evidence on stderr even when a compiler emits long names.
            static string Short(StackFrame? frame) {
                string value=Site(frame);
                if (value=="Unknown" || value.Length>16) value=Field(frame?.GetMethod()?.Name,false);
                return value.Length<=16 ? value : "Unknown";
            }
            return $"X8|Order|{error.HResult:X8}|Order|{Short(stack.GetFrame(0))}|{Short(stack.GetFrame(1))}";
        }
        return $"X8|{Kind(error)}|{error.HResult:X8}|{Kind(error.GetBaseException())}|{Site(stack.GetFrame(0))}|{Site(stack.GetFrame(1))}";
    }
    static void ReportLifecycleFault(Exception error) {
        try {
            Console.Error.WriteLine(FixtureFault.PacketFor(error));
            Console.Error.Flush();
        } catch (Exception) { /* Keep the original failure. */ }
    }

    [STAThread]
    static int Main(string[] args) {
        if (args is ["--test"]) return Regression.Run();
        if (args is ["--test-lifecycle"]) {
            int reported=0;
            void ReportOnce(Exception error) {
                if (System.Threading.Interlocked.Exchange(ref reported,1)==0)
                    ReportLifecycleFault(error);
            }
            AppDomain.CurrentDomain.UnhandledException+=(_,eventArgs)=>{
                if (eventArgs.ExceptionObject is Exception failure) ReportOnce(failure);
            };
            try { return Lifecycle.Run().GetAwaiter().GetResult(); }
            catch (ExitOrderFailure error) {
                ReportOnce(error);
                Console.Error.WriteLine(error.Message);
                return 4;
            }
            catch (Exception error) {
                ReportOnce(error);
                throw;
            }
        }
        if (args is ["--fixture-peer" or "--fixture-parent",var fixturePipe,var fixtureTime] &&
            long.TryParse(fixtureTime,out var fixtureEnd))
        {
            try { return Lifecycle.Peer(fixturePipe,fixtureEnd,args[0]=="--fixture-parent").GetAwaiter().GetResult(); }
            catch (Exception failure) { FixtureFault.Publish(fixturePipe,failure); throw; }
        }
        if (args is ["--test-supervisor"]) return Supervisor.Tests().GetAwaiter().GetResult();
        if (args is ["--tree-unit"]) { Thread.Sleep(6000); return 0; }
        if (args is ["--tree-server" or "--tree-client",var pair,var due] && long.TryParse(due,out var pairEnd))
            return Supervisor.Sibling(args[0],pair,pairEnd).GetAwaiter().GetResult();
        if (args is [var scripted,var scriptKey,var scriptStamp] && Supervisor.Scripted(scripted) &&
            long.TryParse(scriptStamp,out var scriptUntil))
            return Supervisor.Stray(scripted,scriptKey,scriptUntil).GetAwaiter().GetResult();
        if (args is [var honest,var testKey,var testStamp] && Supervisor.Honorable(honest) && long.TryParse(testStamp,out var testUntil))
            return Supervisor.LeaseFixture(honest,testKey,testUntil).GetAwaiter().GetResult();
        if (args is [var raced,var raceKey,var raceStamp] && Supervisor.Raced(raced) && long.TryParse(raceStamp,out var raceUntil))
            return Supervisor.Race(raced,raceKey,raceUntil);
        if (args is ["--tree-host" or "--tree-guardian" or "--tree-child" or "--tree-leaf",var name,var stamp] &&
            long.TryParse(stamp,out var end))
            return Supervisor.Fixture(args[0],name,end).GetAwaiter().GetResult();
        if (new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator))
            return 2;
        if (args is ["--observe",var pipe,var time] && long.TryParse(time,out var until))
            return Task.Run(()=>ObserverHost.Child(pipe,until)).GetAwaiter().GetResult();
        if (args is ["--orders"] or ["--draft"]) {
            bool source=args[0]=="--orders";
            var field=new TextBox {
                Text=source ? $"SD-{Random.Shared.Next(100000,1000000)}" : "",
                IsReadOnly=source, FontSize=24, Margin=new Thickness(16), MaxLength=9
            };
            long control=Random.Shared.NextInt64(1,long.MaxValue);
            AutomationProperties.SetAutomationId(field,$"{(source ? "Orders" : "Draft")}-{control}");
            var sample=new Window {
                Title=source ? "A · 样例订单" : "B · 本地草稿（不会发送）",
                Content=field,Width=330,Height=120,Left=40,Top=source ? 50 : 200
            };
            var cell=new ConditionalTarget(field.Text);
            long birth=Random.Shared.NextInt64(1,long.MaxValue);
            void Publish() => WindowsDesk.Publish(new WindowInteropHelper(sample).Handle,birth,control,cell.Revision);
            field.Loaded+=(_,_)=>Publish();
            field.TextChanged+=(_,_)=>{ cell.Edit(field.Text); if (field.IsLoaded) Publish(); };
            field.Unloaded+=(_,_)=>{
                var handle=new WindowInteropHelper(sample).Handle;
                if (handle!=0) WindowsDesk.Publish(handle,birth,control,-1);
                birth=Random.Shared.NextInt64(1,long.MaxValue);
            };
            return new Application().Run(sample);
        }
        // "--owned": the owner is the main application, in its one place next to the
        // folder of this program. No path is ever taken from a caller.
        if (args is [] or ["--owned"]) {
            int result=(args.Length==0 ? Supervisor.Panel() : Supervisor.Panel(Owner(Environment.ProcessPath))).GetAwaiter().GetResult();
            if (result==5) Console.Error.WriteLine("Supervisor unresolved. The next start is paused, and blocked until the alarm is cleared in the application.");
            if (result==8) Console.Error.WriteLine("Supervisor not started. Nothing was launched and nothing was recorded. It can only be resumed by the application that started it.");
            return result;
        }
        if (args is not ["--panel-host",var grantPipe,var expiry] || !long.TryParse(expiry,out var limit) ||
            !Supervisor.Admit("--panel-host",grantPipe,limit).GetAwaiter().GetResult()) return 2;
        return PanelHost();
    }
    // Empty when there is no such place. Nobody is the owner then.
    internal static string Owner(string? self) =>
        System.IO.Path.GetDirectoryName(System.IO.Path.GetDirectoryName(self)) is {Length:>0} home ? System.IO.Path.Combine(home,"Samdive.exe") : "";
    // The panel of an admitted host, from first to last. "opening" only lets a
    // test reach the window before it is shown.
    internal static int PanelHost(Action<PanelWindow>? opening=null) {
        var pulse=new DispatcherTimer {Interval=TimeSpan.FromMilliseconds(150)};
        pulse.Tick+=(_,_)=>Supervisor.Pulse();
        pulse.Start();
        var panel=new PanelWindow();
        opening?.Invoke(panel);
        new Application().Run(panel);
        pulse.Stop();
        // The window is gone, whatever closed it. That is a full stop too.
        Supervisor.Halt();
        return Supervisor.Await().GetAwaiter().GetResult();
    }
}

sealed class PanelWindow : Window {
    readonly ComboBox goal=new(){ ItemsSource=new[]{"准备草稿（写入禁用）","只比对"},SelectedIndex=0 };
    readonly CheckBox a=new(), b=new();
    readonly Button open=new(){Content="打开两个样例窗口"};
    readonly Button run=new(){Content="授权本轮并开始 · 30 秒 / 8 步",IsEnabled=false};
    readonly Button pause=new(){Content="暂停并撤权"};
    readonly Button stop=new(){Content="停止"};
    readonly TextBlock status=new(){TextWrapping=TextWrapping.Wrap};
    // Stays on screen. "status" is overwritten by every later message.
    readonly TextBlock notice=new(){TextWrapping=TextWrapping.Wrap};
    readonly DispatcherTimer timer=new(){Interval=TimeSpan.FromMilliseconds(50)};
    sealed record Scope(Goal Task,WindowsDesk.Pin A,WindowsDesk.Pin B);
    Scope? bound,grant;
    Mission? mission;
    WindowsDesk? desk;
    bool closed,retired;
    long deadline;
    string? reason;
    readonly StopKeys keys=new();
    // The window keeps only a weak reference to its hook.
    HwndSourceHook? hook;
    nint claimed;
    // Button, Esc twice, the shortcut, or the closed window. No acting and no
    // reading after this line. The supervisor then ends this whole process and
    // everything it started, without waiting for what is under way.
    void FullStop() {
        Supervisor.Halt();
        Cancel("已完全停止，再次运行须在主应用里提出继续");
    }
    // The user took the mouse or keyboard. Not a stop.
    void Interrupted(string text) {
        Supervisor.Interrupt();
        Cancel(Supervisor.Stopping ? "已完全停止" : text+"。临时打断，等待 3 秒后可继续");
    }
    void OnKey(object sender,KeyEventArgs e) {
        if (e.Key==Key.Escape) {
            if (keys.Escape(Environment.TickCount64,e.IsRepeat)) FullStop();
            return;
        }
        keys.Other();
        if (e.Key==Key.OemPeriod && Keyboard.Modifiers==(ModifierKeys.Control|ModifierKeys.Shift)) FullStop();
    }
    nint OnMessage(nint window,int message,nint first,nint second,ref bool handled) {
        if (message==StopShortcut.Message && first==StopShortcut.Id) { handled=true; FullStop(); }
        return 0;
    }
    void Clear() {
        grant=null;
        a.IsChecked=b.IsChecked=false;
        run.IsEnabled=false;
    }
    void Bind(Scope? next) {
        Clear();
        bound=next;
        a.IsEnabled=b.IsEnabled=next!=null && mission==null && !retired;
        a.Content=next==null ? "未绑定 A" : $"只读 A · PID {next.A.Owner.Id} · HWND {next.A.Handle}";
        b.Content=next==null ? "未绑定 B" : $"只读 B · PID {next.B.Owner.Id} · HWND {next.B.Handle}";
    }
    void Authorize() {
        if (bound==null || mission!=null || retired || (int)bound.Task!=goal.SelectedIndex) { Clear(); return; }
        try { bound.A.Verify(); bound.B.Verify(); }
        catch { Bind(null); return; }
        grant=a.IsChecked==true && b.IsChecked==true ? bound : null;
        run.IsEnabled=grant!=null;
    }
    public PanelWindow() {
        Title="Samdive · 离线跨窗口实验";
        Width=425; Height=470; Left=390; Top=50; Topmost=true;
        var stack=new StackPanel{Margin=new Thickness(16)};
        Content=stack;
        foreach (Control c in new Control[]{open,goal,a,b,run,pause,stop}) {
            c.Margin=new Thickness(2,6,2,6);
            stack.Children.Add(c);
        }
        stack.Children.Add(status);
        stack.Children.Add(notice);
        Bind(null);
        long panelId=Random.Shared.NextInt64(1,long.MaxValue);
        SourceInitialized+=(_,_)=>{
            nint handle=new WindowInteropHelper(this).Handle;
            WindowsDesk.Publish(handle,panelId,panelId,1);
            hook=OnMessage;
            HwndSource.FromHwnd(handle)!.AddHook(hook);
            if (StopShortcut.Claim(handle)) claimed=handle;
            else notice.Text="Ctrl+Shift+句号 已被其他程序占用，只在本窗口内有效。停止按钮和连按两次 Esc 可用。";
        };
        PreviewKeyDown+=OnKey;
        a.Checked+=(_,_)=>Authorize();
        b.Checked+=(_,_)=>Authorize();
        a.Unchecked+=(_,_)=>{ grant=null; run.IsEnabled=false; };
        b.Unchecked+=(_,_)=>{ grant=null; run.IsEnabled=false; };
        goal.SelectionChanged+=(_,_)=>{
            if (mission!=null) Cancel("任务变化");
            Bind(bound!=null && goal.SelectedIndex is 0 or 1 ? bound with {Task=(Goal)goal.SelectedIndex} : null);
        };
        open.Click+=async (_,_)=>{
            Bind(null);
            open.IsEnabled=false;
            try {
                var orders=await Launch("--orders");
                if (closed) return;
                var draft=await Launch("--draft");
                if (closed) return;
                orders.Verify(); draft.Verify();
                Bind(new((Goal)goal.SelectedIndex,orders,draft));
                status.Text="只读实验 · 窗口或数据变化需重新绑定。请保持面板在前台。";
                timer.Start();
            } catch { status.Text="样例启动失败，请手动关闭样例并退出。"; }
        };
        run.Click+=async (_,_)=>await Start();
        pause.Click+=(_,_)=>Cancel("暂停 · 重新授权后从头观察");
        stop.Click+=(_,_)=>FullStop();
        Closing+=(_,_)=>{ Supervisor.Halt(); closed=true; timer.Stop(); if (claimed!=0) StopShortcut.Release(claimed); Cancel("停止"); };
        timer.Tick+=(_,_)=>{
            if (bound!=null) {
                try { bound.A.Verify(); bound.B.Verify(); }
                catch {
                    var previous=bound;
                    Cancel("窗口或数据变化，请重新打开样例");
                    if (mission==null && !retired && previous!=null) {
                        try {
                            var current=WindowsDesk.Pin.Capture(previous.B.Owner,previous.B.Handle);
                            previous.A.Verify();
                            current.Verify();
                            if (current.Revision>previous.B.Revision &&
                                current==(previous.B with {Revision=current.Revision})) {
                                Bind(previous with {B=current});
                                status.Text="B 内容已变化，请重新授权。";
                                return;
                            }
                        } catch { /* Lost identity. Discard both pins. */ }
                    }
                    Bind(null);
                    open.IsEnabled=mission==null && !retired;
                    return;
                }
            }
            if (mission==null) return;
            if (Environment.TickCount64>=deadline) Cancel("授权已过期");
            else if (desk?.InputChanged()!=false) Interrupted("输入或焦点变化");
            else if (!IsVisible || WindowState==WindowState.Minimized) Cancel("面板不可见");
        };
    }
    // Held for as long as this process lives. A job closes with its last handle
    // and takes the sample window with it.
    static readonly List<ContainedProcess> samples=new();
    static async Task<WindowsDesk.Pin> Launch(string flag) {
        long limit=Environment.TickCount64+5000;
        void Guard() {
            if (!Supervisor.Bound || Environment.TickCount64>=limit) throw new Rejected(Failure.Unproven);
        }
        var child=new ContainedProcess(limit+750);
        try {
            child.Start(flag,Guid.NewGuid().ToString("N"),limit,Guard);
            var p=child.SampleOwner();
            for (int i=0;i<50;i++) {
                await Task.Delay(100);
                Guard();
                p.Refresh();
                if (p.MainWindowHandle==0) continue;
                var pin=WindowsDesk.Pin.Capture(p,p.MainWindowHandle);
                if (pin.Revision>0) {
                    pin.Verify();
                    samples.Add(child);
                    return pin;
                }
            }
            throw new TimeoutException();
        } catch {
            Supervisor.Invalidate();
            child.Dispose();
            throw;
        }
    }
    void Cancel(string text) {
        mission?.Stop();
        reason=text;
        Clear();
        status.Text=text;
    }
    async Task Start() {
        var scope=grant;
        if (Supervisor.Bound && !Supervisor.Ready) { status.Text="刚被键鼠操作打断，等待 3 秒后再继续"; return; }
        if (!Supervisor.Ready || mission!=null || retired || scope==null || scope!=bound || (int)scope.Task!=goal.SelectedIndex ||
            a.IsChecked!=true || b.IsChecked!=true || !IsActive) { Clear(); return; }
        reason=null;
        Clear();
        goal.IsEnabled=a.IsEnabled=b.IsEnabled=false;
        status.Text="模拟模型运行中 · 任意输入停止";
        try {
            var panel=WindowsDesk.Pin.Capture(Process.GetCurrentProcess(),new WindowInteropHelper(this).Handle);
            desk=new WindowsDesk(panel,scope.A,scope.B,()=>Interrupted("焦点异常"));
            deadline=Environment.TickCount64+30000;
            var active=new Mission(desk,scope.Task,
                new StructuredPlanner(_=>(new Synthetic(),new Caps("offline",false))),
                _=>{},()=>Environment.TickCount64);
            mission=active;
            bool ok=await active.Run();
            if (active.Reason==Failure.Unknown) {
                retired=true;
                status.Text="提交结果未知，禁止再次提交，请人工核查。";
            } else if (!active.Quiescent) {
                retired=true;
                status.Text="已撤权，后台调用未返回。请关闭本面板，不能重复提交。";
            } else if (reason==null) status.Text=ok ? "已回读核对一致 · 未发送" :
                active.Reason==Failure.Unproven ? "无法证明跨进程原子写入，已拒绝。" :
                $"已停止 · {active.Reason}，未自动重试。";
        } catch { status.Text="安全检查失败，已拒绝。"; }
        finally {
            mission?.Stop();
            desk?.Detach();
            mission=null;
            desk=null;
            goal.IsEnabled=!retired;
            Bind(bound);
            open.IsEnabled=bound==null && !retired;
        }
    }
}
