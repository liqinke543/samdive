namespace Samdive;

public sealed record Deployment(string BinaryId,string Version,string Protocol,string Account,
    bool IndependentIdentity,bool EmptyDirectory,bool Tools,bool Workspace,bool Plugins,
    bool Logs,bool ExtraNetwork,bool Hooks,bool Mcp,bool RestrictedRead);

public sealed class Isolation {
    readonly Deployment? approved;
    readonly Func<Deployment?> attest;
    // The app has no trusted Windows attestor yet. Tests inject synthetic evidence.
    public static Isolation Unavailable {get;}=new(null,()=>null);
    internal Isolation(Deployment? approved,Func<Deployment?> attest) {
        this.approved=approved; this.attest=attest;
    }
    public Deployment Verify() {
        var d=attest();
        if(d==null || d!=approved || string.IsNullOrWhiteSpace(d.BinaryId) ||
           string.IsNullOrWhiteSpace(d.Version) || d.Protocol!="v2" || string.IsNullOrWhiteSpace(d.Account) ||
           !d.IndependentIdentity || !d.EmptyDirectory || !d.RestrictedRead || d.Tools || d.Workspace ||
           d.Plugins || d.Logs || d.ExtraNetwork || d.Hooks || d.Mcp)
            throw new ServiceError(Fault.Isolation);
        return d;
    }
}
public sealed class FrameLease(byte[] bytes) : IDisposable {
    public byte[] Bytes=>bytes;
    int released;
    public void Transfer()=>Interlocked.Exchange(ref released,1);
    public void Dispose() {
        if(Interlocked.Exchange(ref released,1)==0) Array.Clear(bytes);
    }
}
