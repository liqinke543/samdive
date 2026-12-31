using System.Buffers.Binary;
using System.ComponentModel;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace Samdive.Link;

// What came of one request.
// Unknown:  it may have been sent, received or carried out, or not. Nobody knows.
// Unsent:   it was not even tried, and nothing has changed.
// Dropped:  a look that was given up for a stop. It asked for nothing.
// Accepted: the supervisor has taken up the stop. It does not say that anything
//           has stopped. That is said by Cage.Ended alone. It takes the place of
//           nothing: the cage is still told first, its watch runs on, and whatever
//           was unknown stays unknown.
// All others are what the supervisor said, in its own words (CrossApp/Halt.cs).
public enum Word { Unknown, Unsent, Dropped, Paused, Blocked, Running, Stopping, Late, Offered, Void, Cleared, Resumed, Accepted }
public enum Act { Clear, Resume }
// "Offer" is there with Offered only.
public sealed record Reply(Word Word,Offer? Offer=null);
// What the supervisor made for one action and one task. It is good for one frame
// and a short time, and the supervisor alone judges that.
public sealed class Offer {
    internal readonly string Task,Challenge,Mark;
    public Act Act { get; }
    // Whether an alarm stood in the way when the offer was made.
    public bool Blocked { get; }
    internal Offer(Act act,string task,bool blocked,string challenge,string mark) {
        Act=act; Task=task; Blocked=blocked; Challenge=challenge; Mark=mark;
    }
}

// The system calls of a knock. Tests override them.
internal class Wire {
    const string Library="kernel32.dll";
    [DllImport(Library,SetLastError=true)] static extern uint GetProcessId(SafeProcessHandle process);
    [DllImport(Library,SetLastError=true)] static extern bool GetProcessTimes(SafeProcessHandle process,out long created,out long exited,out long kernel,out long user);
    [DllImport(Library)] static extern uint WaitForSingleObject(SafeProcessHandle process,uint milliseconds);
    [DllImport(Library)] static extern bool GetNamedPipeServerProcessId(SafePipeHandle pipe,out uint id);

    internal static uint Id(SafeProcessHandle process) => GetProcessId(process) is var id and not 0 ? id : throw new Win32Exception();
    // The same as Door.Name("Stop",...) of the supervisor.
    internal static string Name(SafeProcessHandle process) =>
        GetProcessTimes(process,out long born,out _,out _,out _) ? "Samdive.Stop."+Id(process)+"."+born : throw new Win32Exception();
    // A handle that is closed, or cannot be asked, belongs to nobody who lives.
    internal virtual bool Alive(SafeProcessHandle process) {
        try { return WaitForSingleObject(process,0)==258; } catch (ObjectDisposedException) { return false; }
    }
    // Waits for the door until the token ends it. Whoever serves the pipe learns
    // who we are and cannot act as us.
    internal virtual async Task<(Stream Stream,uint Server)> Open(string name,CancellationToken token) {
        var pipe=new NamedPipeClientStream(".",name,PipeDirection.InOut,PipeOptions.Asynchronous|PipeOptions.CurrentUserOnly,TokenImpersonationLevel.Identification);
        try {
            await pipe.ConnectAsync(token).ConfigureAwait(false);
            return GetNamedPipeServerProcessId(pipe.SafePipeHandle,out uint server) ? (pipe,server) : throw new IOException();
        } catch { pipe.Dispose(); throw; }
    }
    // Nothing happens at these two places. A test can stand in them: behind a wait
    // that ended well and before the verdict, and at the very end of an exchange.
    internal virtual void Waited() { }
    internal virtual void Finished() { }
}

// The main application at the door of the one supervisor it holds: one connection,
// one frame out and one frame in for each request, and never one request twice.
//
// Every request is unknown before the first byte of it can leave. A whole answer
// that fits it is a candidate and no more. It becomes the result in one place, once,
// under the lock that a stop takes as well, and only if everything still holds there:
// the wait ended well, the line was closed without an error, no stop came first, the
// request is the one under way, the held process lives, and the clock, read again,
// is before the limit. One thing is excused there: a supervisor that has taken up a
// stop may be gone by then. It lived when its whole answer had come in, and going is
// what it was asked for. Whatever is missing, the request is unknown, and if it was
// more than a look that is kept for good. A failure that was entered is never taken
// back.
//
// This knows about requests only. Whether processes are gone is for the cage to
// say, whose clock runs on whatever happens here. A good end there settles no
// request that is unknown here.
//
// The held process is known by its handle. Its number serves to compare it with
// the number the pipe reports, and for nothing else.
public sealed class Knock {
    // The most one request may take, from the call to the last look at the clock.
    // The supervisor allows itself 1000 for one connection.
    internal const int LimitMs=2500;
    // The most one frame may hold, either way.
    internal const int Most=2048;
    // One request. Read and written inside the lock only, but for what never changes.
    sealed class Slip(string verb,string number,string text,long until) {
        internal readonly string Verb=verb,Number=number,Text=text;
        internal readonly long Until=until;
        internal readonly CancellationTokenSource Cut=new();
        internal Act Act;
        internal string Task="";
        internal bool Closed,Dropped;
        // A look asks and changes nothing. Everything else counts as a change.
        internal bool Changes => Verb!="look";
    }
    static readonly UTF8Encoding Utf8=new(false,true);
    readonly SafeProcessHandle supervisor;
    readonly uint id;
    readonly string name;
    readonly Wire wire;
    readonly Func<long> clock;
    readonly object gate=new();
    Slip? under,ending; // the request under way, and the stop
    Task<Reply>? stop;
    bool lost;

    // The handle its creation returned. The caller keeps it and closes it.
    public Knock(SafeProcessHandle supervisor) : this(supervisor,new Wire(),()=>Environment.TickCount64) { }
    internal Knock(SafeProcessHandle supervisor,Wire wire,Func<long> clock) {
        this.supervisor=supervisor;
        this.wire=wire;
        this.clock=clock;
        id=Wire.Id(supervisor);
        name=Wire.Name(supervisor);
    }
    // Whether anything but a look is, or ever was, unknown. Once it was, that holds
    // for good, and from then on only looks and the stop are sent.
    public bool Unsure { get { lock (gate) return lost || under is {Changes:true} || ending is {Closed:false}; } }

    // One request at a time, and none behind a stop: the others come back Unsent.
    // None of these throws, and none holds the thread that calls it.
    public Task<Reply> Look() {
        string number=Fresh();
        return Send(new("look",number,"look/"+number,Limit()));
    }
    public Task<Reply> Ask(Act act,Guid task) {
        if (Verb(act) is not {} verb) return Unsent();
        string number=Fresh(),subject=task.ToString("N");
        return Send(new("ask",number,"ask/"+verb+"/"+subject+"/"+number,Limit()) {Act=act,Task=subject});
    }
    public Task<Reply> Present(Offer offer) {
        if (Verb(offer.Act) is not {} verb) return Unsent();
        return Send(new(verb,offer.Challenge,verb+"/"+offer.Challenge+"/"+offer.Task+"/"+offer.Mark,Limit()));
    }
    // Goes first. What is under way is given up and its line cut, so that the door
    // is free. A look is dropped then, and any other request is unknown from here on,
    // also when its answer has come in already. The stop does not wait for it. Sent
    // once: every further call gets the same answer. Whether it arrives or not, the
    // cage has to be told by itself, and before this.
    public Task<Reply> Stop() {
        lock (gate) {
            if (stop!=null) return stop;
            if (under!=null) {
                under.Dropped=true;
                if (under.Changes) lost=true;
                _=under.Cut.CancelAsync();
            }
            string number=Fresh();
            ending=new("stop",number,"stop/"+number,Limit());
            return stop=Go(ending);
        }
    }
    static string Fresh() => Guid.NewGuid().ToString("N");
    // Null for whatever is neither of the two. Nothing is sent for that.
    static string? Verb(Act act) => act switch { Act.Clear=>"clear",Act.Resume=>"resume",_=>null };
    static Task<Reply> Unsent() => Task.FromResult(new Reply(Word.Unsent));
    long Limit() => clock()+LimitMs;

    Task<Reply> Send(Slip slip) {
        lock (gate) {
            if (under!=null || stop!=null || slip.Changes && lost) return Unsent();
            under=slip;
        }
        return Go(slip);
    }
    // Waits so long and no longer, whatever the line does. A wait that failed makes
    // the request unknown, also when an answer came in the same moment.
    async Task<Reply> Go(Slip slip) {
        bool waited=false;
        Reply? found=null;
        try {
            found=await Task.Run(()=>Exchange(slip)).WaitAsync(TimeSpan.FromMilliseconds(Math.Max(1,slip.Until-clock())),slip.Cut.Token).ConfigureAwait(false);
            wire.Waited();
            waited=true;
        } catch { }
        _=slip.Cut.CancelAsync();
        return Close(slip,waited,found);
    }
    // The one way from unknown to known, and the one verdict on a request. The clock
    // is read last. An accepted stop does not ask again whether the process lives.
    Reply Close(Slip slip,bool waited,Reply? found) {
        lock (gate) {
            bool current=!slip.Closed && (under==slip || ending==slip);
            bool accepted=slip.Verb=="stop" && found is {Word:Word.Accepted};
            bool known=waited && found!=null && !slip.Dropped && current && (accepted || wire.Alive(supervisor)) && clock()<slip.Until;
            slip.Closed=true;
            if (under==slip) under=null;
            if (known) return found!;
            if (slip.Changes) lost=true;
            return new(slip.Dropped && !slip.Changes ? Word.Dropped : Word.Unknown);
        }
    }
    // Once from top to bottom. Nothing in here is tried again. What it returns is a
    // candidate, and there is none unless the line was closed without an error.
    async Task<Reply?> Exchange(Slip slip) {
        try {
            var token=slip.Cut.Token;
            Reply? found=null;
            if (!wire.Alive(supervisor)) return null;
            var (stream,server)=await wire.Open(name,token).ConfigureAwait(false);
            using (stream) {
                if (server!=id || !wire.Alive(supervisor) || clock()>=slip.Until) return null;
                token.ThrowIfCancellationRequested();
                await stream.WriteAsync(Frame(slip.Text),token).ConfigureAwait(false);
                string answer=await Receive(stream,token).ConfigureAwait(false);
                if (wire.Alive(supervisor)) found=Read(slip,answer);
            }
            return found;
        } catch { return null; } // it stays unknown
        finally { wire.Finished(); }
    }
    internal static byte[] Frame(string text) {
        int length=Utf8.GetByteCount(text);
        if (length is <1 or >Most) throw new IOException();
        byte[] frame=new byte[4+length];
        BinaryPrimitives.WriteInt32LittleEndian(frame,length);
        Utf8.GetBytes(text,0,text.Length,frame,4);
        return frame;
    }
    // Throws at the end of the line, and at a length nobody may send.
    internal static async Task<string> Receive(Stream line,CancellationToken token) {
        byte[] header=new byte[4];
        await line.ReadExactlyAsync(header,token).ConfigureAwait(false);
        int length=BinaryPrimitives.ReadInt32LittleEndian(header);
        if (length is <1 or >Most) throw new IOException();
        byte[] body=new byte[length];
        await line.ReadExactlyAsync(body,token).ConfigureAwait(false);
        return Utf8.GetString(body);
    }
    // Null for whatever is no answer to this request.
    static Reply? Read(Slip slip,string answer) {
        string[] part=answer.Split('/');
        if (part.Length<2 || part[1]!=slip.Number) return null;
        if (slip.Verb=="stop" && part is ["accepted",_,"5000"]) return new(Word.Accepted);
        if (slip.Verb=="ask" && part is ["offer",_,"paused" or "blocked",var challenge,var mark,"2000"])
            return Digits(challenge) && Print(mark) ? new(Word.Offered,new Offer(slip.Act,slip.Task,part[2]=="blocked",challenge,mark)) : null;
        if (part.Length!=2) return null;
        Word? word=(slip.Verb,part[0]) switch {
            ("look","paused")=>Word.Paused,
            ("look" or "clear" or "resume","blocked")=>Word.Blocked,
            ("look" or "ask" or "clear" or "resume","running")=>Word.Running,
            (_,"stopping")=>Word.Stopping,
            (_,"late")=>Word.Late,
            ("ask" or "clear" or "resume","void")=>Word.Void,
            ("clear","cleared")=>Word.Cleared,
            ("resume","resumed")=>Word.Resumed,
            _=>(Word?)null
        };
        return word is {} known ? new(known) : null;
    }
    static bool Digits(string text) => text.Length==32 && text.All(char.IsAsciiHexDigitLower);
    static bool Print(string text) => text=="unread" || text.Length==64 && text.All(char.IsAsciiHexDigitUpper);
}
