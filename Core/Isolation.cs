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
// Exactly one lease owns a frame buffer from the moment it is filled until the session takes
// it over. Every live lease is registered, so buffers whose continuation never runs (for
// example when the window closes) are still found and cleared by Sweep.
public sealed class FrameLease : IDisposable {
    static readonly HashSet<FrameLease> live=new();
    static bool shut;
    readonly byte[] bytes;
    int released;
    public FrameLease(byte[] bytes) {
        this.bytes=bytes;
        bool late;
        lock(live) { late=shut; if(!late) live.Add(this); }
        // The window is gone: a frame that arrives now has no owner to wait for, so it is
        // cleared at once and this lease holds nothing.
        if(late) { released=1; Array.Clear(bytes); }
    }
    public byte[] Bytes=>bytes;
    public static int Outstanding { get { lock(live) return live.Count; } }
    bool Release() {
        if(Interlocked.Exchange(ref released,1)!=0) return false;
        lock(live) live.Remove(this);
        return true;
    }
    // The session now owns the buffer. False when this lease no longer held it.
    public bool Transfer()=>Release();
    // Hand the buffer to the next owner as a lease, never as a bare array.
    public FrameLease Pass() {
        var next=new FrameLease(bytes);
        if(Release()) return next;
        next.Release();
        throw new ObjectDisposedException(nameof(FrameLease));
    }
    public void Dispose() {
        if(Release()) Array.Clear(bytes);
    }
    // Clear every buffer that is still leased. Returns how many were cleared. A final sweep
    // (the window is closing) also refuses every lease created afterwards.
    public static int Sweep(bool final=false) {
        FrameLease[] pending;
        lock(live) { if(final) shut=true; pending=live.ToArray(); }
        int cleared=0;
        foreach(var lease in pending) if(lease.Release()) { Array.Clear(lease.bytes); cleared++; }
        return cleared;
    }
    internal static void Reopen() { lock(live) shut=false; }
}
