using Samdive;
using System.Text.Json;
using System.Text;
using System.Net;
static void Assert(bool value) { if(!value) throw new Exception("assertion failed"); }
static async Task Fails(Fault expected,Func<Task> work) {
    try {await work();} catch(ServiceError e) when(e.Code==expected){return;}
    throw new Exception("expected rejection");
}
// Clean child-process modes for the native gate lookup. See build.ps1.
if(args.Length==1 && args[0].StartsWith("--gate-")) Environment.Exit(GateProbe.Run(args[0]));
var s=new Session();
s.Checked(s.Begin(Phase.Checking),new("synthetic",true));
foreach(var invalid in new[]{" ",new string('x',601)}) {
    s.Draft=invalid; Assert(s.Submit(false,true)==null);
}
for(int i=0;i<400;i++) {
    s.Draft="SENSITIVE-TEST-987";
    Assert(s.Submit(true,true)==null);
    Assert(s.Submit(false,true)!=null);
    var old=s.Epoch;
    Assert(s.Submit(false,true)==null);
    s.Halt(i%2==0?Phase.Stopped:Phase.Paused);
    Assert(!s.RemoteUnknown && (s.Draft=="" )==(i%2==0));
    Assert(s.Outcome(old)==Session.Result.Unsent);
    // The former combined assertion mixed queued drafts and handed-off requests.
    var submitted=new Session{Draft="x"};
    submitted.Checked(submitted.Begin(Phase.Checking),new("synthetic",false));
    submitted.Submit(false,true);
    await submitted.Transport(a=>{a();return true;},()=>true).Start(()=>Task.FromResult(true),default);
    submitted.Halt(i%2==0?Phase.Stopped:Phase.Paused);
    Assert(submitted.RemoteUnknown && (s.Draft=="")== (i%2==0));
    Assert(submitted.Draft=="");
    s.Append(old,"late"); s.Complete(old,true,0);
    Assert(s.Reply=="" && s.Transcript=="");
    s.Halt(Phase.Ready);
}
s.Draft="a";
var voice=s.Begin(Phase.Listening);
s.Halt(Phase.Ready); s.Dictated(voice,"late"); Assert(s.Draft=="a");
s.Dictated(s.Begin(Phase.Listening),"b"); Assert(s.Draft=="ab");
byte[] frame=[1,2,3];
s.Preview(s.Begin(Phase.Capturing),42,frame);
s.Grant(s.Epoch,s.Frame); Assert(s.Submit(false,true,trial:true)!.Image!.SequenceEqual(frame));
s.Append(s.Epoch,"{\"action\":\"pilot.trends\"}"); s.Complete(s.Epoch,true,50);
Assert(!s.Expired(30049) && s.Expired(30050));
Assert(!s.Decide(s.Epoch,false,true,100));
s.Draft="again"; Assert(s.Submit(false,true)!.Image==null);
var previous=s.Epoch;
s.Switch(Service.Compatible); s.Append(previous,"late");
Assert(s.Draft+s.Reply+s.Transcript=="" && !s.Armed && frame.All(b=>b==0));
s.Draft="x"; Assert(s.Submit(false,true)==null);
await Fails(Fault.Capability,()=>new Unknown().Probe(default));
s.Switch(Service.Codex);
s.Checked(s.Begin(Phase.Checking),new("test",true));
s.Preview(s.Begin(Phase.Capturing),123,[1]); s.Grant(s.Epoch,s.Frame);
s.Draft="x"; Assert(s.Submit(false,false)==null && !s.Armed && s.Window==0);
foreach(var x in new[]{"email","admin","shell","unknown","pilot.trends\",\"extra\":\"1"})
    Assert(!Session.Proposal("{\"action\":\""+x+"\"}"));
Console.WriteLine("A2 A3 B3 C1 C2 D1 D3 session assertions passed");

s.Draft="x"; Assert(s.Submit(false,true)!=null);
await s.Transport(a=>{a();return true;},()=>true).Start(()=>Task.FromResult(true),default);
var cancelled=s.Epoch; s.Halt(Phase.Paused);
Assert(s.RemoteUnknown); s.Confirm(cancelled-1); Assert(s.RemoteUnknown);
s.Confirm(cancelled); Assert(!s.RemoteUnknown);
var fake=new FakeRpc();
var codex=new Codex(()=>fake);
await Fails(Fault.Model,()=>codex.Probe(default));
fake.List=true;
var caps=await codex.Probe(default); Assert(!caps.Image);
await Fails(Fault.Capability,()=>codex.Run(caps,new("x",[1]),_=>{},default));
await Fails(Fault.Capability,()=>codex.Run(caps,new("x",null){Validate=()=>Task.FromResult(false)},_=>{},default));
Assert(fake.Starts==0);
await Fails(Fault.Model,()=>codex.Run(caps,new("x",null),_=>{},default));
Assert(fake.Starts==1);
Console.WriteLine("B1 Codex contracts passed");

var handler=new FakeHttp();
var ds=new DeepSeek(()=>"SENSITIVE-TEST-987",new HttpClient(handler));
var textCaps=await ds.Probe(default);
string output="";
Task Run()=>ds.Run(textCaps,new("x",null),x=>output+=x,default);
await Run(); Assert(output=="中文");
await Fails(Fault.Capability,()=>ds.Run(textCaps,new("x",[1]),_=>{},default));
handler.Broken=true; await Fails(Fault.Offline,Run);
foreach(var pair in new[]{(401,Fault.Login),(403,Fault.Forbidden),(429,Fault.Rate),(400,Fault.Context)}) {
    handler.Code=pair.Item1; await Fails(pair.Item2,Run);
}
Assert(handler.Requests==7);
Console.WriteLine("B2 split UTF-8, EOF, HTTP errors passed");
handler.Code=200;
handler.WrongModel=true;
await Fails(Fault.Model,()=>ds.Probe(default));
await Fails(Fault.Capability,()=>ds.Run(new("DeepSeek-Flash",false),new("x",null),_=>{},default));
await Fails(Fault.Login,()=>new DeepSeek(()=>"",new HttpClient(handler)).Probe(default));
Assert(handler.Requests==8);
handler.Throw=true; await Fails(Fault.Offline,Run); Assert(handler.Requests==9);
await SecondReview.Run();
await Regression.Run(args);
await ThirdReview.Run(args);
await FourthReview.Run();
await FifthReview.Run();
await SixthReview.Run();
class ByteStream(byte[] bytes):MemoryStream(bytes) {
    public override ValueTask<int> ReadAsync(Memory<byte> buffer,CancellationToken token=default)
        =>base.ReadAsync(buffer[..Math.Min(buffer.Length,1)],token);
}
class FakeHttp:HttpMessageHandler {
    public int Code=200,Requests;
    public bool Broken,WrongModel,Throw;
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage req,CancellationToken ct) {
        Requests++;
        if(Throw) throw new HttpRequestException();
        if(req.Headers.Authorization?.Scheme!="Bearer" || req.Headers.Authorization.Parameter!="SENSITIVE-TEST-987" ||
           req.RequestUri?.AbsoluteUri!="https://api.deepseek.com/"+(req.Method==HttpMethod.Get?"models":"chat/completions")) throw new Exception();
        if(req.Content!=null) {
            var obj=JsonSerializer.Deserialize<JsonElement>(await req.Content.ReadAsStringAsync(ct));
            if(obj.EnumerateObject().Count()!=3 || obj.GetProperty("messages")[0].EnumerateObject().Count()!=2 ||
               obj.GetProperty("messages")[0].GetProperty("role").GetString()!="user" || obj.GetProperty("model").GetString()!="deepseek-flash" || !obj.GetProperty("stream").GetBoolean() ||
               obj.GetProperty("messages").GetArrayLength()!=1 || obj.GetProperty("messages")[0].GetProperty("content").GetString()!="x") throw new Exception();
        }
        if(req.Content!=null && (await req.Content.ReadAsStringAsync(ct)).Contains("image")) throw new Exception();
        string body=Code!=200?"context length":req.Method==HttpMethod.Get?
            WrongModel?"""{"data":[{"id":"deepseek-flash-extra"}]}""":"""{"data":[{"id":"deepseek-flash"}]}""":
            "data: {\"model\":\"deepseek-flash\",\"choices\":[{\"delta\":{\"content\":\"中文\"},\"finish_reason\":\"stop\"}]}\n\n"+(Broken?"":"data: [DONE]\n\n");
        return new((HttpStatusCode)Code){Content=new StreamContent(new ByteStream(Encoding.UTF8.GetBytes(body)))};
    }
}
class FakeRpc:IRpc {
    public bool List;
    public int Starts;
    public Task<JsonElement> Call(string method,object args,CancellationToken ct) {
        if(method=="turn/start") Starts++;
        return Task.FromResult(JsonSerializer.Deserialize<JsonElement>(method switch {
            "account/read"=>"""{"account":{}}""",
            "windowsSandbox/readiness"=>"""{"status":"ready"}""",
            "model/list"=>List?"""{"data":[{"model":"test","inputModalities":["text"]}]}""":"""{"data":[]}""",
            "thread/start"=>"""{"model":"test","approvalPolicy":"never","sandbox":{"type":"readOnly"},"thread":{"id":"t"}}""",
            "turn/start"=>"""{"turn":{"id":"a"}}""",
            _=>"{}"
        }));
    }
    public Task<JsonElement> Next(CancellationToken ct)=>Task.FromResult(JsonSerializer.Deserialize<JsonElement>(
        """{"method":"turn/completed","params":{"threadId":"t","turn":{"id":"a","status":"failed"}}}"""));
    public Task Notify(string method,object args,CancellationToken ct)=>Task.CompletedTask;
    public void Dispose(){}
}
