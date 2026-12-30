using System.Diagnostics;
using System.Security.Principal;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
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
        if (args.Length!=0) return 2;
        return new Application().Run(new PanelWindow());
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
    readonly DispatcherTimer timer=new(){Interval=TimeSpan.FromMilliseconds(50)};
    sealed record Scope(Goal Task,WindowsDesk.Pin A,WindowsDesk.Pin B);
    Scope? bound,grant;
    Mission? mission;
    WindowsDesk? desk;
    bool closed,retired;
    long deadline;
    string? reason;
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
        Bind(null);
        long panelId=Random.Shared.NextInt64(1,long.MaxValue);
        SourceInitialized+=(_,_)=>WindowsDesk.Publish(new WindowInteropHelper(this).Handle,panelId,panelId,1);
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
        stop.Click+=(_,_)=>Cancel("停止 · 授权失效");
        Closing+=(_,_)=>{ closed=true; timer.Stop(); Cancel("停止"); };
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
            else if (desk?.InputChanged()!=false) Cancel("输入或焦点变化");
            else if (!IsVisible || WindowState==WindowState.Minimized) Cancel("面板不可见");
        };
    }
    static async Task<WindowsDesk.Pin> Launch(string flag) {
        var path=Environment.ProcessPath!;
        if (!string.Equals(System.IO.Path.GetFileName(path),"CrossApp.exe",StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException();
        var p=Process.Start(new ProcessStartInfo(path,flag){UseShellExecute=false})!;
        for (int i=0;i<50;i++) {
            await Task.Delay(100);
            p.Refresh();
            if (p.MainWindowHandle==0) continue;
            var pin=WindowsDesk.Pin.Capture(p,p.MainWindowHandle);
            if (pin.Revision>0) return pin;
        }
        throw new TimeoutException();
    }
    void Cancel(string text) {
        mission?.Stop();
        reason=text;
        Clear();
        status.Text=text;
    }
    async Task Start() {
        var scope=grant;
        if (mission!=null || retired || scope==null || scope!=bound || (int)scope.Task!=goal.SelectedIndex ||
            a.IsChecked!=true || b.IsChecked!=true || !IsActive) { Clear(); return; }
        reason=null;
        Clear();
        goal.IsEnabled=a.IsEnabled=b.IsEnabled=false;
        status.Text="模拟模型运行中 · 任意输入停止";
        try {
            var panel=WindowsDesk.Pin.Capture(Process.GetCurrentProcess(),new WindowInteropHelper(this).Handle);
            desk=new WindowsDesk(panel,scope.A,scope.B,()=>Cancel("焦点异常"));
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
