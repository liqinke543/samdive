using System.Buffers.Binary;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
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
            finally { child.Dispose(); }
            Cleared=child.Cleared;
            if (!Cleared) throw new Rejected(Failure.Unproven);
        }
    }

    public static async Task<int> Peer(string name,long cutoff,Func<Channel,Process,Task> exchange) {
        if (!Guid.TryParseExact(name,"N",out _)) return 3;
        try {
            using var budget=new CancellationTokenSource(Remaining(cutoff));
            using var pipe=new NamedPipeClientStream(".",name,PipeDirection.InOut,
                PipeOptions.Asynchronous|PipeOptions.CurrentUserOnly);
            await pipe.ConnectAsync(Remaining(cutoff),budget.Token).ConfigureAwait(false);
            if (!GetNamedPipeServerProcessId(pipe.SafePipeHandle,out var server)) return 3;
            using var parent=Process.GetProcessById(checked((int)server));
            if (parent.HasExited || !string.Equals(parent.MainModule?.FileName,
                    Environment.ProcessPath,StringComparison.OrdinalIgnoreCase)) return 3;
            await exchange(new Channel(pipe,cutoff,budget.Token),parent).ConfigureAwait(false);
            return 0;
        } catch (ConfirmationEof) { return ConfirmationEof.Code; }
          catch { return 3; }
    }
}
