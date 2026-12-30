using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace Samdive;
public sealed class DeepSeek : IProvider {
    readonly HttpClient http;
    readonly Func<string> secret;
    readonly Dispatch? probe;
    readonly Request? expected;
    readonly Caps? approved;
    readonly bool synthetic;
    internal DeepSeek(Func<string> secret,HttpClient client) {this.secret=secret; http=client; synthetic=true;}
    public DeepSeek(string key,HttpClient client,Dispatch gate,Request? request,Caps? caps) {
        http=client;
        probe=gate ?? throw new ArgumentNullException(nameof(gate));
        expected=request; approved=caps;
        secret=()=>Interlocked.Exchange(ref key,"");
    }
    string Take(CancellationToken token) {
        token.ThrowIfCancellationRequested();
        string value=secret();
        if(string.IsNullOrWhiteSpace(value)) throw new ServiceError(Fault.Login);
        return value;
    }
    const string Root="https://api.deepseek.com/", Model="deepseek-flash";
    async Task<HttpResponseMessage> Send(string key,string path,HttpContent? body,CancellationToken token,Dispatch? dispatch,Action? refuse=null) {
        using var msg=new HttpRequestMessage(body==null ? HttpMethod.Get : HttpMethod.Post,Root+path){Content=body};
        token.ThrowIfCancellationRequested();
        msg.Headers.Authorization=new AuthenticationHeaderValue("Bearer",key);
        Task<HttpResponseMessage> Start()=>http.SendAsync(msg,HttpCompletionOption.ResponseHeadersRead,token);
        HttpResponseMessage result;
        try {
            token.ThrowIfCancellationRequested();
            result=await (dispatch==null?Start():dispatch.Start(Start,token));
        } catch(HttpRequestException) {throw new ServiceError(Fault.Offline);}
        if(result.IsSuccessStatusCode) {
            if(token.IsCancellationRequested) {result.Dispose();token.ThrowIfCancellationRequested();}
            return result;
        }
        using(result) {
            int status=(int)result.StatusCode;
            bool rejected=status is 400 or 401 or 402 or 403 or 413 or 422 or 429;
            // Recorded on the request before the body is touched: a pause or a deadline that
            // lands while the body is slow already sees the refusal and keeps the draft.
            if(rejected) refuse?.Invoke();
            // The status line already decided the rejection. The body only refines the category,
            // so a slow, broken or cancelled body can never turn a refusal into an unknown result.
            bool context=(status is 400 or 422) && (await Peek(result.Content,token)).Contains("context",StringComparison.OrdinalIgnoreCase);
            throw new ServiceError(status switch {
                401=>Fault.Login, 402 or 403=>Fault.Forbidden, 429=>Fault.Rate,
                413=>Fault.Context, 400 or 422=>context ? Fault.Context : Fault.Protocol,
                _=>Fault.Offline
            },rejected:rejected);
        }
    }
    static async Task<string> Peek(HttpContent content,CancellationToken token) {
        try {
            using var limit=CancellationTokenSource.CreateLinkedTokenSource(token);
            limit.CancelAfter(TimeSpan.FromSeconds(2));
            using var stream=await content.ReadAsStreamAsync(limit.Token);
            var buffer=new byte[4096];
            int used=0;
            while(used<buffer.Length) {
                int count=await stream.ReadAsync(buffer.AsMemory(used),limit.Token);
                if(count==0) break;
                used+=count;
            }
            return Encoding.UTF8.GetString(buffer,0,used);
        } catch { return ""; }
    }
    public async Task<Caps> Probe(CancellationToken token) {
        if(expected!=null) throw new ServiceError(Fault.Capability);
        string key=Take(token);
        using var response=await Send(key,"models",null,token,probe);
        using var list=JsonDocument.Parse(await response.Content.ReadAsStringAsync(token));
        if(list.RootElement.GetProperty("data").EnumerateArray().Count(v=>v.TryGetProperty("id",out var id) && id.ValueKind==JsonValueKind.String && id.GetString()==Model)!=1)
            throw new ServiceError(Fault.Model);
        return new(Model,false,new CredentialProof(key));
    }
    public async Task Run(Caps caps,Request request,Action<string> delta,CancellationToken token) {
        if(request.Image!=null || caps.Model!=Model || caps.Image) throw new ServiceError(Fault.Capability);
        await request.Check(token);
        if(!synthetic && (!ReferenceEquals(expected,request) || !ReferenceEquals(approved,caps) ||
            !ReferenceEquals(request.Delivery,probe))) throw new ServiceError(Fault.Capability);
        string key=Take(token);
        if((!synthetic || caps.Version!=null) && caps.Version?.Matches(key)!=true) throw new ServiceError(Fault.Login);
        var payload=new { model=Model, messages=new[]{new{role="user",content=request.Text}}, stream=true };
        using var response=await Send(key,"chat/completions",new StringContent(JsonSerializer.Serialize(payload),Encoding.UTF8,"application/json"),token,request.Delivery,request.Refuse);
        using var reader=new StreamReader(await response.Content.ReadAsStreamAsync(token),new UTF8Encoding(false,true));
        bool stop=false, seen=false;
        while(await reader.ReadLineAsync(token) is string line) {
            token.ThrowIfCancellationRequested();
            if(line.Length==0 || line.StartsWith(':')) continue;
            if(!line.StartsWith("data:",StringComparison.Ordinal)) throw new ServiceError(Fault.Protocol);
            var data=line[5..].Trim();
            if(data=="[DONE]" && stop && seen) return;
            if(data=="[DONE]") break;
            using var json=JsonDocument.Parse(data);
            if(!json.RootElement.TryGetProperty("model",out var served) || served.GetString()!=Model) throw new ServiceError(Fault.Model);
            foreach(var c in json.RootElement.GetProperty("choices").EnumerateArray()) {
                if(stop) throw new ServiceError(Fault.Protocol);
                if(c.GetProperty("delta").TryGetProperty("content",out var content) && content.GetString() is {Length:>0} text) {
                    seen=true;
                    delta(text);
                }
                if(c.TryGetProperty("finish_reason",out var f) && f.GetString() is string reason) {
                    if(reason!="stop") throw new ServiceError(reason=="length"?Fault.Context:Fault.Protocol);
                    stop=true;
                }
            }
        }
        throw new ServiceError(Fault.Offline);
    }
}
