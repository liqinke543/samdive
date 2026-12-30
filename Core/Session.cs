using System.Runtime.InteropServices;
using System.Text.Json;

namespace Samdive;

public enum Service { Codex, DeepSeek, Compatible }
public enum Phase { Ready, Checking, Listening, Capturing, Running, Approval, Paused, Failed, Stopped }
public enum Fault { Login, Forbidden, Rate, Context, Offline, Protocol, Capability, Isolation, Model, Timeout }
public sealed class ServiceError(Fault code,bool rejected=false) : Exception(code.ToString()) {
    public bool Rejected {get;}=rejected;
    public Fault Code { get; } = code;
}
public record Caps(string Model, bool Image, CredentialProof? Version=null,string? Account=null);
public record Request(string Text, byte[]? Image) {
    public Dispatch? Delivery {get;internal set;}
    public Func<Task<bool>>? Validate {get;init;}
    // Set by the transport the moment a definite refusal is received, before any body is read.
    int refused;
    public bool Refused=>Volatile.Read(ref refused)==1;
    internal void Refuse()=>Volatile.Write(ref refused,1);
    public async Task Check(CancellationToken ct) {
        ct.ThrowIfCancellationRequested();
        if(Validate!=null && !await Validate().WaitAsync(ct)) throw new ServiceError(Fault.Capability);
        ct.ThrowIfCancellationRequested();
    }
}
public sealed class Interrupted : OperationCanceledException { }
public interface IProvider {
    Task<Caps> Probe(CancellationToken token);
    Task Run(Caps caps, Request request, Action<string> delta, CancellationToken token);
}
public sealed class Unknown : IProvider {
    public Task<Caps> Probe(CancellationToken token) => throw new ServiceError(Fault.Capability);
    public Task Run(Caps caps, Request request, Action<string> delta, CancellationToken token)
        => throw new ServiceError(Fault.Capability);
}
[StructLayout(LayoutKind.Sequential)]
public struct Ticket {
    public long Epoch, Frame, Window, Control, Issued, Serial;
}
public sealed class Session {
    // Mutations run only on the window dispatcher. Never await inside a state transition.
    public Phase State {get; private set;} = Phase.Ready;
    public Service Target {get; private set;}
    public Caps? Capabilities {get; private set;}
    string draft="";
    // Every draft change gets a new version, so a late result can prove which text it belongs to.
    public string Draft { get=>draft; set { if(draft!=value) { draft=value; Revision++; } } }
    public string Reply = "", Transcript = "";
    public long Revision {get; private set;}
    public long Conversation {get; private set;}
    public long Epoch {get; private set;}
    // Identity of one asynchronous operation: conversation, request round and draft version.
    // Changes whenever the stored key or the service changes. Work issued under one account
    // generation is never current, and never gives text back, under another.
    public long Account {get; private set;}
    public readonly record struct Stamp(long Conversation,long Epoch,long Draft,long Account);
    public readonly record struct Verdict(bool Current,string Note);
    public Stamp Mark()=>new(Conversation,Epoch,Revision,Account);
    public bool Current(Stamp at)=>at.Conversation==Conversation && at.Epoch==Epoch && at.Draft==Revision && at.Account==Account;
    public long Frame {get; private set;}
    public long Window {get; private set;}
    public bool Armed {get; private set;}
    public enum Result { None, Unsent, Unknown, Rejected, Interrupted, Completed }
    readonly Dictionary<long,(Service Service,Result Status)> history=new();
    public long Last {get;private set;}=-1;
    public Result Outcome(long id)=>history.TryGetValue(id,out var r)?r.Status:Result.None;
    public bool RemoteUnknown => Outcome(Last)==Result.Unknown;
    public string Warning => history.OrderByDescending(x=>x.Key).FirstOrDefault(x=>x.Value.Status==Result.Unknown && x.Value.Service==Target && x.Key!=Last) is var old && old.Key>0 ?
        $"此前 {Target} 第 {old.Key} 轮结果未知，请勿重发" : "";
    public void Confirm(long id)=>Settle(id,Result.Interrupted);
    // Text of a handed-off round that was withdrawn while its result was unknown, and the
    // epoch and draft version right after the halt that closed the last round.
    (long Id,string Text,long Revision,long Conversation,long Account,Service Service)? withdrawn;
    (long Id,long Epoch,long Revision,long Account)? closed;
    public void Settle(long id,Result result) {
        if(!history.TryGetValue(id,out var row) || row.Status is not (Result.None or Result.Unknown)) return;
        if(result is Result.None or Result.Unknown or Result.Unsent) return;
        history[id]=(row.Service,result);
        if(withdrawn is {} kept && kept.Id==id) {
            withdrawn=null;
            // A late refusal proves the text was not accepted. It returns only into the same
            // conversation, service and account generation, into a draft nobody touched since,
            // while no operation is running. Nothing is sent again.
            if(result==Result.Rejected && kept.Conversation==Conversation && kept.Account==Account && kept.Service==Target &&
               row.Service==Target && kept.Revision==Revision && draft.Length==0 &&
               (State is Phase.Ready or Phase.Paused or Phase.Failed)) Draft=kept.Text;
        }
    }
    public void Invalidate()=>Capabilities=null;
    // The stored key was saved, replaced or removed: a new account generation. The checked
    // capability and any text withdrawn under the previous key do not carry over.
    public void Rekey() { Account++; Capabilities=null; withdrawn=null; closed=null; }
    long stale;
    static string Describe(Result status)=>status switch {
        Result.Unsent=>"未发送",Result.Unknown=>"结果未知，提交可能已收到，请勿重发",Result.Rejected=>"服务已明确拒绝，未被接受",
        Result.Interrupted=>"远端已确认中断",Result.Completed=>"远端已完成",_=>"进行中"
    };
    // Separate history area. Late results land here and never in the note of a newer operation.
    public string Ledger { get {
        var lines=history.Where(x=>x.Value.Service==Target && x.Value.Status!=Result.None).OrderByDescending(x=>x.Key).Take(4)
            .Select(x=>$"第 {x.Key} 轮　{Describe(x.Value.Status)}").ToList();
        if(stale>0 && Capabilities==null) lines.Insert(0,$"第 {stale} 轮被拒后能力已失效，请重新检查服务");
        return string.Join("\n",lines);
    }}
    // Settle a round by its own identity first. Only the operation that is still current may
    // change the note, the state or the draft; everything else only refreshes the history.
    public Verdict Resolve(Stamp at,Exception? error,Caps? used=null) {
        var was=Outcome(at.Epoch);
        // Quiet: this round was closed by a halt and nothing newer happened since.
        bool quiet=closed is {} last && last.Id==at.Epoch && last.Epoch==Epoch && last.Revision==Revision && last.Account==Account && at.Account==Account && at.Conversation==Conversation;
        switch(error) {
            case null or LateCompletion: Settle(at.Epoch,Result.Completed); break;
            case Interrupted: Settle(at.Epoch,Result.Interrupted); break;
            case ServiceError {Rejected:true}: Settle(at.Epoch,Result.Rejected); break;
        }
        // Withdraw only the capability object that was actually refused, never a newer check.
        if(error is ServiceError {Code:Fault.Login or Fault.Model} && used!=null && ReferenceEquals(used,Capabilities)) {
            Capabilities=null; stale=at.Epoch;
        }
        if(quiet && closed is {} shut) closed=(shut.Id,shut.Epoch,Revision,shut.Account);
        // A late terminal may correct the warning of its own round, and only while that warning
        // is still the newest thing on screen.
        string late=quiet && was==Result.Unknown && Outcome(at.Epoch)!=Result.Unknown ? "上一轮结果已更新。"+Closing(at.Epoch,false) : "";
        if(!Current(at)) return new(false,late);
        return new(true,error switch {
            null=>"",
            LateCompletion=>"远端已完成，不再重试。",
            Interrupted=>"远端已确认中断。",
            ServiceError se=>(se.Code switch {
                Fault.Login=>"请先保存专用密钥并重新检查服务",Fault.Forbidden=>"未授权或余额不足",Fault.Rate=>"限流，请稍后手动重试",
                Fault.Context=>"请缩短上下文",Fault.Isolation=>"没有可信的 Codex 隔离证明，已禁用进程和外发",Fault.Model=>"模型不可用或轮次失败",
                Fault.Offline=>"连接中断",Fault.Timeout=>"等待超时",_=>"协议或能力未确认"})+"。",
            HttpRequestException or IOException=>"连接中断。",
            OperationCanceledException or TimeoutException=>"连接超时。",_=>"连接失败，请检查凭据、协议或网络。"
        });
    }
    // Text for the outcome of the round that a halt just closed.
    public string Closing(long id,bool stopped)=>Outcome(id) switch {
        Result.Unsent=>stopped?"本轮未发送。":"本轮未发送，草稿已保留。",
        Result.Rejected=>stopped?"服务已明确拒绝。":"服务已明确拒绝，草稿已保留。",
        Result.Interrupted=>"远端已确认中断。",Result.Completed=>"远端已完成。",
        _=>"本轮结果未知，请勿重发。"
    };
    Request? active;
    public bool InFlightImage => attached && State==Phase.Running;
    public bool Consumed {get;private set;}
    public bool Trial {get;private set;}
    public void RevokeTrial()=>Trial=false;
    bool entered;
    long sent=-1;
    public Request Bind(Request request,Func<Action,bool> post,Func<bool> valid) {
        if(!ReferenceEquals(request,active) || State!=Phase.Running || request.Delivery!=null)
            throw new InvalidOperationException();
        Dispatch gate=Transport(post,valid);
        request.Delivery=gate;
        return request;
    }
    public Dispatch Transport(Func<Action,bool> post,Func<bool> valid) {
        long id=Epoch; var caps=Capabilities; var service=Target; var body=active;
        return new(post,()=>service==Target && ReferenceEquals(body,active) && ReferenceEquals(caps,Capabilities) && Epoch==id && (State==Phase.Checking || State==Phase.Running && caps!=null) && !entered && valid() && Epoch==id,
            ()=>entered=true);
    }
    public bool Editable => State is Phase.Ready or Phase.Stopped;
    public bool Expired(long now) => State == Phase.Approval && now - pending.Issued >= 30000;
    public CancellationToken Token => cancel.Token;
    CancellationTokenSource cancel = new();
    byte[]? pixels;
    Ticket pending;
    long serial;
    bool attached;
    void Fence(Phase next) {
        Epoch++;
        active=null;
        Trial=entered=Consumed=false;
        State=next;
        pending=default;
        attached=Armed=false;
        Window=0;
        if(pixels!=null) Array.Clear(pixels);
        pixels=null;
        var old=cancel;
        cancel=new();
        _=old.CancelAsync();
    }
    public void Halt(Phase next) {
        bool running=State==Phase.Running;
        long round=Epoch;
        if(running) {
            if(active?.Image!=null) Array.Clear(active.Image);
            // A refusal that was already received counts, even while its body is still being read.
            if(active?.Refused==true) Settle(Epoch,Result.Rejected);
            if(Outcome(Epoch)==Result.None) history[Epoch]=(Target,entered?Result.Unknown:Result.Unsent);
            // Only the text that was handed off is withdrawn. A newer draft version stays.
            if(entered && Outcome(Epoch)!=Result.Rejected && Revision==sent) {
                string text=Draft;
                Draft="";
                withdrawn=Outcome(Epoch)==Result.Unknown ? (Epoch,text,Revision,Conversation,Account,Target) : null;
            }
        }
        Fence(next);
        Reply="";
        if(next==Phase.Stopped) { Draft=Transcript=""; Conversation++; withdrawn=null; }
        if(running) closed=(round,Epoch,Revision,Account);
    }
    public void Switch(Service target) {
        Halt(Phase.Stopped);
        Account++; withdrawn=null; closed=null;
        Capabilities=null; stale=0;
        Target=target; Last=-1;
        State=Phase.Ready;
    }
    public long Begin(Phase operation) {
        if(!Editable || operation is not (Phase.Checking or Phase.Listening or Phase.Capturing))
            throw new InvalidOperationException();
        if(operation==Phase.Checking) Capabilities=null;
        Fence(operation);
        return Epoch;
    }
    public void Checked(long id, Caps caps) {
        if(id==Epoch && State==Phase.Checking) { Capabilities=caps; stale=0; State=Phase.Ready; }
    }
    public void Dictated(long id,string text) {
        if(id==Epoch && State==Phase.Listening) { Draft+=text; State=Phase.Ready; }
    }
    public void Preview(long id,long window,byte[] png) {
        if(id!=Epoch || State!=Phase.Capturing || window==0 || png.Length==0) { Array.Clear(png); return; }
        Frame++;
        Window=window;
        pixels=png;
        State=Phase.Ready;
    }
    public void Grant(long id,long frame) {
        Armed=Editable && id==Epoch && frame==Frame && pixels!=null && Target==Service.Codex && Capabilities?.Image==true;
    }
    public Request? Submit(bool composing,bool valid,bool trial=false) {
        if(!Editable || composing || Capabilities==null || string.IsNullOrWhiteSpace(Draft) || Draft.Length>600) return null;
        if(Window!=0 && !valid) { Halt(Phase.Ready); return null; }
        Epoch++;
        attached=Armed;
        Armed=false;
        State=Phase.Running;
        Last=Epoch;
        history[Last]=(Target,Result.None);
        if(history.Count>32) history.Remove(history.Keys.Min());
        entered=false; Consumed=false; Trial=trial && attached; sent=Revision; withdrawn=null;
        Reply="";
        return active=new(Draft,attached ? pixels?.ToArray() : null);
    }
    public void Append(long id,string text) {
        if(id!=Epoch || State!=Phase.Running) return;
        if(text.Length>65536-Reply.Length) { Halt(Phase.Failed); return; }
        Reply+=text;
    }
    public void Complete(long id,bool eligible,long now) {
        if(id!=Epoch || State!=Phase.Running) return;
        Settle(id,Result.Completed);
        if(Outcome(id)!=Result.Completed) return;
        if(active?.Image!=null) Array.Clear(active.Image);
        string asked=active?.Text ?? Draft;
        active=null;
        Transcript=$"你　{asked}\n助手　{Reply}\n";
        if(Revision==sent) Draft="";
        State=Phase.Ready;
        Consumed=attached;
        if(pixels!=null) Array.Clear(pixels);
        pixels=null;
        if(!attached || !Trial || !eligible || !Proposal(Reply)) { Trial=false; Window=0; return; }
        pending=new(){Epoch=id,Frame=Frame,Window=Window,Issued=now,Control=1,Serial=++serial};
        State=Phase.Approval;
    }
    public static bool Proposal(string output) {
        try {
            using var json=JsonDocument.Parse(output);
            var root=json.RootElement;
            return root.ValueKind==JsonValueKind.Object && root.EnumerateObject().Count()==1 &&
                root.TryGetProperty("action",out var a) && a.ValueKind==JsonValueKind.String && a.GetString()=="pilot.trends";
        } catch(JsonException) { return false; }
    }
    public bool Decide(long id,bool allow,bool valid,long now) {
        if(State!=Phase.Approval || Epoch!=id) return false;
        State=Phase.Ready;
        var current=new Ticket{Epoch=id,Frame=Frame,Window=Window,Control=1,Issued=pending.Issued,Serial=serial};
        var ticket=pending;
        pending=default;
        Window=0;
        bool accepted=allow && valid && Trial;
        Trial=false;
        // The native gate is used only after its file passed the pre-load checks.
        return accepted && Gate.Redeem(ref ticket,in current,now,1)==1;
    }
}
