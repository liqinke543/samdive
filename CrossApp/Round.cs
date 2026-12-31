using System.Buffers.Binary;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.IO.MemoryMappedFiles;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace Samdive.CrossApp;

// The one absolute work cutoff travels with the peer. Reserve the tail of
// the same monotonic budget for forced exit and accounting.
sealed class Channel(PipeStream stream,long cutoff,CancellationToken cancellation) {
    const int Maximum=2048;
    static readonly UTF8Encoding Utf8=new(false,true);
    void Check() {
        cancellation.ThrowIfCancellationRequested();
        if (Environment.TickCount64>=cutoff) throw new TimeoutException();
    }
    internal Channel Renew(long until,CancellationToken token) => new(stream,until,token);
    public async Task Send(string text) {
        Check();
        int length=Utf8.GetByteCount(text);
        if (length is <1 or >Maximum) throw new SendLength(length);
        byte[] frame=new byte[4+length];
        BinaryPrimitives.WriteInt32LittleEndian(frame,length);
        Utf8.GetBytes(text,0,text.Length,frame,4);
        await stream.WriteAsync(frame.AsMemory(),cancellation).ConfigureAwait(false);
        Check();
    }
    internal void CloseFixture() => stream.Dispose();
    internal async Task SendBadHeader() {
        Check();
        // Fixture only: exactly four bytes, no payload and no Send length check.
        byte[] header={1,8,0,0};
        await stream.WriteAsync(header.AsMemory(),cancellation).ConfigureAwait(false);
        Check();
    }
    public async Task<string> Receive() {
        Check();
        byte[] header=new byte[4];
        await stream.ReadExactlyAsync(header.AsMemory(),cancellation).ConfigureAwait(false);
        Check();
        int length=BinaryPrimitives.ReadInt32LittleEndian(header);
        if (length is <1 or >Maximum) throw new FrameLength(length);
        byte[] body=new byte[length];
        await stream.ReadExactlyAsync(body.AsMemory(),cancellation).ConfigureAwait(false);
        Check();
        return Utf8.GetString(body);
    }
}

sealed class SendLength(int length) : IOException { public int Length => length; }
sealed class FrameLength(int length) : IOException { public int Length => length; }
enum Expiry { Stop, Exchange, Exit }
sealed class RoundExpired(Expiry phase) : TimeoutException { public Expiry Phase => phase; }

sealed record CancellationStamp(AbortSource Source,long Tick);

// Producers publish one immutable pair before cancellation can wake any consumer.
// Neither callback delivery order nor a later stop can change the first cause.
sealed class RoundSignals(long cutoff,Func<long> clock) : IDisposable {
    readonly object gate=new();
    readonly CancellationTokenSource budget=new();
    CancellationStamp? first;
    bool closed;
    public CancellationStamp? First => Volatile.Read(ref first);
    public CancellationToken Token => budget.Token;
    public bool Stop() => Publish(AbortSource.Stop);
    public bool Deadline() => Publish(AbortSource.Deadline);
    bool Publish(AbortSource source) {
        lock(gate) {
            if (closed || first!=null) return false;
            long tick=clock();
            if (source==AbortSource.Deadline && tick<cutoff) return false;
            Volatile.Write(ref first,new CancellationStamp(source,tick));
            _=budget.CancelAsync();
            return true;
        }
    }
    public void Dispose() {
        lock(gate) { closed=true; budget.Dispose(); }
    }
}

sealed class Round {
    [DllImport("kernel32.dll")] static extern bool GetNamedPipeClientProcessId(SafePipeHandle pipe,out uint id);
    [DllImport("kernel32.dll")] static extern bool GetNamedPipeServerProcessId(SafePipeHandle pipe,out uint id);
    readonly long end,cutoff;
    int started;
    readonly RoundSignals signals;
    public void Stop() => signals.Stop();
    public CancellationStamp? First => signals.First;
    public bool Cleared {get;private set;}
    public uint Id {get;private set;}
    public ContainedProcess Child {get;private set;}=null!;
    public long Cutoff => cutoff;
    public Round(long missionEnd,int milliseconds=4000) {
        end=Math.Min(missionEnd,Environment.TickCount64+milliseconds);
        cutoff=end-750;
        signals=new RoundSignals(cutoff,()=>Environment.TickCount64);
    }
    static int Remaining(long until) {
        long remaining=until-Environment.TickCount64;
        if (remaining is <=0 or >30000) throw new TimeoutException();
        return (int)remaining;
    }
    public async Task<T> Run<T>(string mode,Action check,
                                Func<Channel,Task<T>> exchange,bool failStart=false,bool failMembership=false,Action<uint>? onSuspended=null,MembershipProbe probe=MembershipProbe.None,
                                Action? beforeAbort=null) {
        if (beforeAbort!=null && mode!="--fixture-peer") throw new Rejected(Failure.Unproven);
        if (Interlocked.Exchange(ref started,1)!=0) throw new Rejected(Failure.Replay);
        var name=Guid.NewGuid().ToString("N");
        using var fault=mode=="--observe" ? null : new FixtureFault(name);
        using var lifetime=signals;
        // Recheck the monotonic clock on every wake. Never expire on an early timer tick.
        using var clockStop=new CancellationTokenSource();
        async Task Deadline() {
            try {
                while (Environment.TickCount64<cutoff)
                    await Task.Delay((int)Math.Max(1L,cutoff-Environment.TickCount64),clockStop.Token).ConfigureAwait(false);
                if (!clockStop.IsCancellationRequested) signals.Deadline();
            } catch (OperationCanceledException) when (clockStop.IsCancellationRequested) { }
        }
        var token=signals.Token;
        void Live() {
            check();
            token.ThrowIfCancellationRequested();
            Remaining(cutoff);
        }
        using var pipe=new NamedPipeServerStream(name,PipeDirection.InOut,1,PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous|PipeOptions.CurrentUserOnly,4096,4096);
        bool exchanged=false;
        var child=Child=new ContainedProcess(end,mode=="--fixture-parent");
        void Trigger() {
            var cause=signals.First ?? throw new Rejected(Failure.Unproven);
            beforeAbort?.Invoke();
            child.Abort(cause.Source,cutoff,cause.Tick);
        }
        var timer=Deadline();
        try {
            child.Start(mode,name,cutoff,Live,failStart,failMembership,onSuspended,probe);
            Id=child.Id;
            using var kill=token.Register(Trigger);
            await pipe.WaitForConnectionAsync(token).ConfigureAwait(false);
            Live();
            if (!GetNamedPipeClientProcessId(pipe.SafePipeHandle,out var peer) || peer!=child.Id)
                throw new Rejected(Failure.Unproven);
            var result=await exchange(new Channel(pipe,cutoff,token)).ConfigureAwait(false);
            exchanged=true;
            Live();
            child.VerifyExit(cutoff,token);
            Live();
            return result;
        } catch (Exception first) when (fault?.Remember(first)==true) {
            throw; // The filter only records. Normal handlers below still decide.
        } catch (Exception error) when (error is TimeoutException ||
                   (token.IsCancellationRequested && error is IOException or OperationCanceledException or PeerFailure)) {
            if (signals.First==null && !signals.Deadline() && signals.First==null) throw;
            Trigger();
            if (child.Trigger is not {Live:true,Accepted:true} proof ||
                proof.Source is AbortSource.Cleanup or AbortSource.Early ||
                signals.First!=new CancellationStamp(proof.Source,proof.Registered) ||
                proof.Invoked<proof.Registered || proof.Returned<proof.Invoked || proof.Returned>=end ||
                (proof.Source==AbortSource.Stop && (proof.Registered>=cutoff || proof.Invoked>=cutoff || proof.Returned>=cutoff)) ||
                (proof.Source==AbortSource.Deadline && (proof.Registered<cutoff || proof.Invoked<cutoff)))
                throw new Rejected(Failure.Unproven);
            throw new RoundExpired(proof.Source==AbortSource.Stop ? Expiry.Stop :
                                   exchanged ? Expiry.Exit : Expiry.Exchange);
        } finally {
            clockStop.Cancel();
            try { await timer.ConfigureAwait(false); }
            finally {
                try { child.Dispose(); }
                finally { fault?.Collect(); }
            }
            Cleared=child.Cleared;
            if (!Cleared) throw new Rejected(Failure.Unproven);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    struct BasicInfo { public nint Status,Peb,Affinity,Priority,Id,Parent; }
    [DllImport("ntdll.dll")] static extern int NtQueryInformationProcess(nint process,int kind,
        out BasicInfo info,int size,out int used);
    internal static bool TrueParent(Process parent) => TrueParent(parent,Environment.ProcessPath);
    internal static bool TrueParent(Process parent,string? expectedPath) {
        using var self=Process.GetCurrentProcess();
        return Lineage(ParentId(),checked((uint)parent.Id),parent.StartTime.ToFileTimeUtc(),self.StartTime.ToFileTimeUtc(),
            parent.MainModule?.FileName,expectedPath) && !parent.HasExited;
    }
    // The PID the kernel recorded as this process's creator. Zero when unknown.
    internal static uint ParentId() {
        int size=Marshal.SizeOf<BasicInfo>();
        using var self=Process.GetCurrentProcess();
        return IntPtr.Size==8 && NtQueryInformationProcess(self.Handle,0,out var info,size,out var used)==0 &&
            used==size && info.Parent>0 && info.Parent<=uint.MaxValue ? (uint)info.Parent : 0;
    }
    // Every input is passed in, so each condition can be exercised on its own.
    // A PID alone proves nothing: a process created after this one cannot have
    // created it, whatever PID it now carries.
    internal static bool Lineage(uint recorded,uint candidate,long candidateBorn,long selfBorn,string? image,string? expectedPath) =>
        !string.IsNullOrWhiteSpace(expectedPath) && Path.IsPathFullyQualified(expectedPath) &&
        recorded!=0 && recorded==candidate && candidateBorn<=selfBorn &&
        string.Equals(image,expectedPath,StringComparison.OrdinalIgnoreCase);
    static bool VerifiedSibling(Process server) {
        using var self=Process.GetCurrentProcess();
        int size=Marshal.SizeOf<BasicInfo>();
        return server.Id!=self.Id && !server.HasExited &&
            NtQueryInformationProcess(self.Handle,0,out var local,size,out var first)==0 && first==size &&
            NtQueryInformationProcess(server.Handle,0,out var remote,size,out var second)==0 && second==size &&
            local.Id==self.Id && remote.Id==server.Id && local.Parent!=0 &&
            local.Parent==remote.Parent && local.Parent!=remote.Id &&
            string.Equals(server.MainModule?.FileName,Environment.ProcessPath,StringComparison.OrdinalIgnoreCase);
    }
    // Diagnostic only. Recorded on every refusal, never consulted by Peer.
    internal static Refusal Refused {get;private set;}
    static Refusal Kin(Process server) {
        try { return VerifiedSibling(server) ? Refusal.Sibling : Refusal.Stranger; }
        catch { return Refusal.Stranger; }
    }
    public static async Task<int> Peer(string name,long cutoff,Func<Channel,Process,Task> exchange,bool fixture=false) {
        Refused=Refusal.None;
        if (!Guid.TryParseExact(name,"N",out _)) { Refused=Refusal.Name; return 3; }
        try {
            using var budget=new CancellationTokenSource(Remaining(cutoff));
            using var pipe=new NamedPipeClientStream(".",name,PipeDirection.InOut,
                PipeOptions.Asynchronous|PipeOptions.CurrentUserOnly);
            await pipe.ConnectAsync(Remaining(cutoff),budget.Token).ConfigureAwait(false);
            if (!GetNamedPipeServerProcessId(pipe.SafePipeHandle,out var server)) { Refused=Refusal.Server; return 3; }
            using var parent=Process.GetProcessById(checked((int)server));
            // Only the kernel parent may serve this process. There is no other admission path.
            if (!TrueParent(parent)) { Refused=Kin(parent); return 3; }
            try {
                await exchange(new Channel(pipe,cutoff,budget.Token),parent).ConfigureAwait(false);
            } catch (ConfirmationEof) { throw; }
              catch (Exception error) when (fixture) {
                // Commit the record before pipe disposal exposes EOF to the parent.
                FixtureFault.Publish(name,error);
                return 3;
            }
            return 0;
        } catch (ConfirmationEof) { return ConfirmationEof.Code; }
          catch (Exception failure) {
              if (fixture) FixtureFault.Publish(name,failure);
              if (Refused==Refusal.None) Refused=Refusal.Exchange;
              return 3;
          }
    }
}

// Lifecycle fixtures are sequential, one peer per process. This mapping never
// carries protocol replies or changes the outcome of any case.
sealed class FixtureFault : IDisposable {
    const int Capacity=256;
    static Exception? first;
    static string? remote;
    static string? mapError;
    static void Record(string stage,Exception? error=null) {
        mapError??=$"{stage}|{error?.HResult ?? 0:X8}";
    }
    // Failure-only side record. The primary stderr budget remains independent.
    internal static void ReportProbe(string scenario,string packet) {
        try {
            var fields=packet.Split('\r')[0].Split('|');
            Console.Out.WriteLine($"FP|{scenario}|{mapError ?? "Mapped|00000000"}|{fields[4]}|{fields[5]}");
            Console.Out.Flush();
        } catch (Exception) { }
    }
    readonly MemoryMappedFile? map;
    static string Key(string id)=>@"Local\Samdive.Lab."+id;
    internal FixtureFault(string name) {
        Reset();
        try { map=MemoryMappedFile.CreateNew(Key(name),Capacity); }
        catch (Exception error) { Record("Create",error); }
    }
    internal static void Reset() { first=null; remote=null; mapError=null; }
    internal bool Remember(Exception error) {
        first??=error;
        return false;
    }
    internal static string Label(string? type) {
        if (type==null) return "None";
        string name=type[(type.LastIndexOf('.')+1)..];
        return System.Text.RegularExpressions.Regex.IsMatch(name,@"\A[A-Za-z0-9_]{1,28}\z") ? name : "Unknown";
    }
    internal static string PacketFor(Exception failure) {
        string primary=Program.Packet(failure);
        string earlier=Label(ReferenceEquals(first,failure) ? null : first?.GetType().Name);
        string fixture=Label(remote?.Split('|')[1]);
        return primary+"\r\nP|"+earlier+"|"+fixture;
    }
    internal static void Publish(string name,Exception failure) {
        if (!Guid.TryParseExact(name,"N",out _)) { Record("BadId"); return; }
        string stage="Encode";
        try {
            byte[] bytes=Encoding.ASCII.GetBytes(Program.Packet(failure));
            if (bytes.Length>250) { Record("Oversize"); return; }
            stage="Open";
            using var target=MemoryMappedFile.OpenExisting(Key(name),MemoryMappedFileRights.Write);
            stage="WriteView";
            using var view=target.CreateViewAccessor(0,Capacity,MemoryMappedFileAccess.Write);
            stage="Write";
            view.WriteArray(4,bytes,0,bytes.Length);
            view.Write(0,bytes.Length);
        } catch (Exception error) { Record(stage,error); }
    }
    internal void Collect() {
        if (map==null) { Record("NoMap"); return; }
        string stage="ReadView";
        try {
            using var view=map.CreateViewAccessor(0,Capacity,MemoryMappedFileAccess.Read);
            stage="Read";
            int n=view.ReadInt32(0);
            if (n is <1 or >250) { Record(n==0 ? "NoRecord" : "BadLength"); return; }
            byte[] bytes=new byte[n];
            if (view.ReadArray(4,bytes,0,n)!=n) { Record("ShortRead"); return; }
            string packet=Encoding.ASCII.GetString(bytes);
            if (System.Text.RegularExpressions.Regex.IsMatch(packet,
                @"\AX8\|[A-Za-z0-9_.+\x60]{1,58}\|[0-9A-F]{8}\|[A-Za-z0-9_.+\x60]{1,58}(\|[A-Za-z0-9_.<>\x60]{1,54}){2}\z"))
                remote=packet;
            else Record("BadRecord");
        } catch (Exception error) { Record(stage,error); }
    }
    public void Dispose() { try { map?.Dispose(); } catch (Exception) { } }
}

enum Refusal { None, Name, Server, Sibling, Stranger, Exchange }
