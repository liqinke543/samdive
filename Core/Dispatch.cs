namespace Samdive;

// Post the actual asynchronous transport entry, never a permission to use later.
public sealed class Dispatch(Func<Action,bool> post, Func<bool> current, Action enter) {
    int used;
    Func<bool>? extra;
    internal void Require(Func<bool> verify) {extra=verify;}
    public async Task<T> Start<T>(Func<Task<T>> start,CancellationToken ct) {
        var accepted=new TaskCompletionSource<Task<T>>(TaskCreationOptions.RunContinuationsAsynchronously);
        int ownership=0; // 0 queued, 1 transport owns cleanup, 2 cancelled
        using var registration=ct.Register(()=>{
            if(Interlocked.CompareExchange(ref ownership,2,0)==0) accepted.TrySetCanceled(ct);
        });
        if(!post(()=>{
            try {
                if(Volatile.Read(ref ownership)!=0) return;
                if(extra?.Invoke()==false || !current() || ct.IsCancellationRequested || Interlocked.Exchange(ref used,1)!=0)
                    throw new OperationCanceledException();
                if(Interlocked.CompareExchange(ref ownership,1,0)!=0) return;
                // A synchronous refusal by the transport proves that nothing was handed off,
                // so the round is marked as entered only once the transport returned its task.
                var operation=start();
                enter();
                accepted.TrySetResult(operation);
            } catch(Exception ex) { accepted.TrySetException(ex); }
        })) throw new OperationCanceledException();
        // Once admitted, never abandon the response or dispose its request early.
        var operation=await accepted.Task;
        return await operation;
    }
}

// The interface gives up waiting at its own deadline. Whoever started the transport keeps
// the task and settles the round whenever it really ends, so a transport that ignores
// cancellation cannot pin the interface in a waiting state.
public static class Patience {
    public static async Task<bool> Wait(Task work,CancellationToken deadline) {
        if(work.IsCompleted) return true;
        var gone=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var registration=deadline.Register(()=>gone.TrySetResult());
        await Task.WhenAny(work,gone.Task);
        return work.IsCompleted;
    }
}

// No synchronous wait on the UI thread. A timed-out call is never retried.
public record Snapshot(long Epoch,long Input,long Window,string RuntimeId,string Layout,long Frame=0,long Birth=0);
public sealed class Attempt(Snapshot original,long issued) {
    int consumed;
    int decision;
    public bool Submitted=>Volatile.Read(ref decision)==1;
    public void Revoke()=>Interlocked.CompareExchange(ref decision,2,0);
    public async Task<bool> Execute(Func<Snapshot?> inspect,Func<long> clock,Func<bool> select,
        CancellationToken token,TimeSpan limit) {
        if(Interlocked.Exchange(ref consumed,1)!=0 || original.Epoch<=0 || original.Window==0 ||
           original.Frame<=0 || original.Birth<=0 || original.Input<0 || issued<0 ||
           string.IsNullOrWhiteSpace(original.RuntimeId) || string.IsNullOrWhiteSpace(original.Layout)) return false;
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(limit);
        var ct=timeout.Token;
        using var registration=ct.Register(Revoke);
        try {
            return await Task.Run(()=>{
                if(ct.IsCancellationRequested || inspect()!=original) return false;
                long now=clock();
                if(now<issued || now-issued>=30000 || ct.IsCancellationRequested) return false;
                if(inspect()!=original || ct.IsCancellationRequested) return false;
                now=clock();
                if(now<issued || now-issued>=30000 || Interlocked.CompareExchange(ref decision,1,0)!=0) return false;
                return select();
            },ct).WaitAsync(ct);
        } catch { return false; } finally { Revoke(); }
    }
}
