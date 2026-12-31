using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32.SafeHandles;
using Samdive.Link;

// The second suite: a stand-in for the main application at the door of the real
// supervisor. owned.ps1 puts this program at x\Samdive.exe and the real CrossApp
// into x\CrossApp, and runs it without administrator rights. It shows that the
// supervisor takes the program in that place for its owner. It shows nothing about
// the real main application, which has no part in it.
//
// The real supervisor keeps its ledger where every one of this user does. So the
// suite runs only where there is no ledger yet (Book).

// The real calls, with a place in front of each request. "Opens" counts the lines
// that were asked for, "Writes" the frames that were begun, "Taken" the bytes that came in.
sealed class Bent : Wire {
    internal int Opens,Writes,Taken;
    internal Action BeforeOpen=()=>{ },BeforeWrite=()=>{ };
    internal override Task<(Stream Stream,uint Server)> Open(string name,CancellationToken token) {
        Interlocked.Increment(ref Opens);
        BeforeOpen();
        return Wrapped(name,token);
    }
    async Task<(Stream Stream,uint Server)> Wrapped(string name,CancellationToken token) {
        var (stream,server)=await base.Open(name,token);
        return (new Line(stream) {Before=()=>{ Interlocked.Increment(ref Writes); BeforeWrite(); },Came=count=>Interlocked.Add(ref Taken,count)},server);
    }
}
// No pipe at all. The answer to each frame is made here, from its text.
sealed class Staged(uint server,Func<string,byte[]> answer) : Wire {
    internal int Opens,Writes;
    internal bool Lives=true,Truly;
    internal Func<int,Task> BeforeRead=_=>Task.CompletedTask; // by the number of the line, from 1
    internal Action<int> Closed=_=>{ }; // the same. The answer has been read then
    internal Action Behind=()=>{ },Done=()=>{ };
    // "Truly": the process itself is asked as well.
    internal override bool Alive(SafeProcessHandle process) => Lives && (!Truly || base.Alive(process));
    internal override void Waited() => Behind();
    internal override void Finished() => Done();
    internal override Task<(Stream Stream,uint Server)> Open(string name,CancellationToken token) {
        int turn=Interlocked.Increment(ref Opens);
        return Task.FromResult<(Stream,uint)>((new Line(null) {Before=()=>Interlocked.Increment(ref Writes),Answer=answer,Reading=()=>BeforeRead(turn),Over=()=>Closed(turn)},server));
    }
}
sealed class Line(Stream? inner) : Stream {
    internal Action Before=()=>{ },Over=()=>{ };
    internal Action<int> Came=_=>{ };
    internal Func<Task> Reading=()=>Task.CompletedTask;
    internal Func<string,byte[]>? Answer;
    byte[] rest=[];
    // Not an async method: what "Before" throws comes out of the call itself.
    public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer,CancellationToken token=default) {
        Before();
        if (inner!=null) return inner.WriteAsync(buffer,token);
        rest=Answer!(Encoding.UTF8.GetString(buffer.Span[4..]));
        return default;
    }
    // Takes no notice of the token when there is no pipe behind it.
    public override async ValueTask<int> ReadAsync(Memory<byte> buffer,CancellationToken token=default) {
        if (inner!=null) {
            int part=await inner.ReadAsync(buffer,token);
            Came(part);
            return part;
        }
        await Reading();
        int count=Math.Min(buffer.Length,rest.Length);
        rest.AsMemory(0,count).CopyTo(buffer);
        rest=rest[count..];
        return count;
    }
    protected override void Dispose(bool disposing) {
        if (disposing) { inner?.Dispose(); Over(); }
        base.Dispose(disposing);
    }
    public override bool CanRead => true;
    public override bool CanWrite => true;
    public override bool CanSeek => false;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
    public override void Flush() { }
    public override int Read(byte[] buffer,int offset,int count) => throw new NotSupportedException();
    public override void Write(byte[] buffer,int offset,int count) => throw new NotSupportedException();
    public override long Seek(long offset,SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
}
// The real calls of a cage, with a place in front of the first instruction of the process.
sealed class Early : Kernel {
    internal Action Before=()=>{ };
    internal override bool Resume(SafeFileHandle thread) { Before(); return base.Resume(thread); }
}

// One process in a cage, and the door it is held by.
sealed class Held : IDisposable {
    static readonly string runtime=Path.GetFullPath(Path.Combine(RuntimeEnvironment.GetRuntimeDirectory(),"../../.."));
    // Its own, so that a case that ends badly does not block the next one.
    readonly Early kernel=new();
    internal readonly Cage Cage;
    internal readonly Bent Wire=new();
    internal Knock Knock { get; private set; }=null!;
    // "hand": the handle is given. "number": its number is among the variables.
    Held(string image,string arguments,string directory,bool hand,bool number,Action<Held>? before) {
        Cage=new Cage(kernel,()=>Environment.TickCount64);
        // While it is still suspended: its handle is open for certain then.
        kernel.Before=()=>{ Knock=new Knock(Cage.Process!,Wire,()=>Environment.TickCount64); before?.Invoke(this); };
        using var heir=new Heir();
        var variables=heir.Variables(runtime).Where(x=>number || !x.StartsWith(Heir.Name+"=",StringComparison.Ordinal));
        Cage.Start(image,arguments,directory,variables,hand ? heir : null);
    }
    internal static string Lab => Path.Combine(AppContext.BaseDirectory,"CrossApp");
    // The real supervisor.
    internal static Held Real(string arguments="--owned",bool hand=true,bool number=true,Action<Held>? before=null,string? lab=null) =>
        new(Path.Combine(lab ?? Lab,"CrossApp.exe"),arguments,lab ?? Lab,hand,number,before);
    // This program, in the part of one.
    internal static Held Own(string arguments) => new(Environment.ProcessPath!,arguments,AppContext.BaseDirectory,true,true,null);
    internal uint Count => Kernel.Real.Active(Cage.Job);
    internal Word Look() => Owned.Said(Knock.Look()).Word;
    internal Word Stop() { Cage.Stop(); return Owned.Said(Knock.Stop()).Word; }
    internal Offer Ask(Act act,bool blocked=false,[CallerLineNumber] int line=0) {
        var reply=Owned.Said(Knock.Ask(act,Owned.Subject));
        Cases.Check(reply is {Word:Word.Offered,Offer:not null} && reply.Offer.Act==act && reply.Offer.Blocked==blocked,line);
        return reply.Offer!;
    }
    internal Word Present(Offer offer) {
        var word=Owned.Said(Knock.Present(offer)).Word;
        if (word==Word.Resumed) Book.Begun++;
        return word;
    }
    // Its first word. It may be slow to come up, and a look changes nothing.
    internal Word First([CallerLineNumber] int line=0) {
        var clock=Stopwatch.StartNew();
        while (true) {
            var word=Look();
            if (word!=Word.Unknown) return word;
            Cases.Check(!Cage.Ended.IsCompleted && clock.ElapsedMilliseconds<20000,line);
        }
    }
    // Paused, and nothing in the way. An alarm fails the case. It is never cleared here.
    internal Held Ready([CallerLineNumber] int line=0) {
        try {
            Cases.Check(First(line)==Word.Paused && Look()==Word.Paused && Count==1 && !Knock.Unsure,line);
            return this;
        } catch { Dispose(); throw; } // it holds the ledger that the next case needs
    }
    // The supervisor has made its host.
    internal void Runs([CallerLineNumber] int line=0) => Cases.Until(()=>Count==2,15000,line);
    internal Ending End([CallerLineNumber] int line=0) {
        Cases.Until(()=>Cage.Ended.IsCompleted,15000,line);
        return Cage.Ended.Result;
    }
    internal void Clean([CallerLineNumber] int line=0) => Cases.Check(End(line) is {Verdict:Verdict.Cleared,Ran:true,Code:0,Felled:false,Fault:0} && !Cage.Disputed,line);
    // It went by itself with this code, before it opened or did anything.
    internal void Refuses(uint code,[CallerLineNumber] int line=0) => Cases.Check(End(line) is {Verdict:Verdict.Unclean,Ran:true,Felled:false} end && end.Code==code,line);
    public void Dispose() {
        Cage.Stop(0);
        try {
            Kernel.Real.End(Cage.Job);
            var clock=Stopwatch.StartNew();
            // The process itself as well: it holds the ledger until it has exited.
            while ((Kernel.Real.Active(Cage.Job)!=0 || !Kernel.Real.Exited(Cage.Process!)) && clock.ElapsedMilliseconds<5000) Thread.Sleep(10);
        } catch (ObjectDisposedException) { }
        Cage.Job.Dispose();
    }
}

// The one ledger of this user, which the real supervisor writes. The file is made
// here, empty, before any case, and only if there is none. A ledger that was there, or
// that nobody can tell about, is left alone, and nothing runs.
//
// From its creation on it is held by a handle that lets others read and write and
// nobody rename, replace or remove it. That goes with the way the supervisor takes it
// (Ledger.cs, Hold): one writer, which lets others read. So what is read here is always
// that one file, and the place always leads to it. What cannot be told counts as "no":
// nothing is cleared then and nothing removed. Only at the very end, while the file is
// handed on to the handle that removes it, could somebody rename it (Drop). Cases that
// try the refusals do so on ledgers in a folder of their own, never on this one.
sealed class Book : IDisposable {
    internal const string Shown=@"%LOCALAPPDATA%\Samdive\supervisor.ledger";
    // The same as in Ledger.cs. What is longer than the one without the other is an alarm there.
    internal const int Most=4*1024*1024, Room=1024;
    internal static Book Real=null!;
    internal static int Begun; // the runs that a supervisor said it has resumed
    internal string Place;
    readonly SafeFileHandle held;
    readonly string mine;
    byte[] known=[]; // what stood in it behind the last case
    // The number Windows gave for a call here that failed and was not meant to. It is
    // for the log, as a number and no more. Nothing is decided by it.
    internal static int Odd;
    static void Tell() => Odd=Marshal.GetLastPInvokeError();
    internal static string Number => Odd==0 ? "" : " win32="+(uint)Odd;
    Book(string place,SafeFileHandle held) { Place=place; this.held=held; mine=Identity(held); }
    public void Dispose() => held.Dispose();
    // Whether something stands there. Only the two answers that say "no" count as no.
    internal static string State(string place) {
        try { File.GetAttributes(place); return "present"; }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException) { return "absent"; }
        catch (Exception) { return "unclear"; }
    }
    // Null once the ledger of this user is ours. Otherwise why nothing may run.
    internal static string? Take() {
        try {
            string root=Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (!Path.IsPathFullyQualified(root)) return "unclear";
            string? why=Make(Path.Combine(root,"Samdive","supervisor.ledger"),out var made);
            if (why==null) Real=made!;
            return why;
        } catch (Exception) { return "unclear"; }
    }
    // The handle comes from the creation itself (CREATE_NEW), which fails if somebody
    // has made one since. It reads, and shares reading and writing.
    internal static string? Make(string place,out Book? made) {
        made=null;
        try {
            string found=State(place);
            if (found!="absent") return found;
            Directory.CreateDirectory(Path.GetDirectoryName(place)!);
            var file=CreateFileW(place,0x80000000,3,0,1,0x80,0);
            if (file.IsInvalid) { Tell(); return "unclear"; }
            try { made=new Book(place,file); } catch (Exception) { file.Dispose(); throw; }
            return null;
        } catch (Exception) { return "unclear"; }
    }
    // Whether the place still leads to the file that was made. A link there is not followed.
    bool Leads() {
        using var seen=CreateFileW(Place,0x80,7,0,3,0x00200000,0);
        if (seen.IsInvalid) Tell();
        return !seen.IsInvalid && Identity(seen)==mine;
    }
    // Whether one who asks to write is refused now because of the sharing. That shows a
    // handle that does not share writing, as the one of the supervisor. It does not show whose.
    internal bool Written() {
        using var second=CreateFileW(Place,0x40000000,7,0,3,0x00200000,0);
        int error=Marshal.GetLastPInvokeError();
        if (second.IsInvalid && error!=32) Odd=error;
        return second.IsInvalid && error==32 && Leads();
    }
    // All of it, out of the held file. Null when it is longer than the supervisor would
    // still call settled, or does not come whole. Nothing longer is ever read or kept.
    internal byte[]? Read() => Whole(held);
    static byte[]? Whole(SafeFileHandle file) {
        long size=RandomAccess.GetLength(file);
        if (size>Most-Room) return null;
        byte[] all=new byte[(int)size];
        int at=0;
        while (at<all.Length) {
            int part=RandomAccess.Read(file,all.AsSpan(at),at);
            if (part<=0) return null;
            at+=part;
        }
        return RandomAccess.Read(file,new byte[1].AsSpan(),size)==0 ? all : null;
    }
    // The very file, and byte for byte this content.
    internal bool Holds(byte[]? all) => all!=null && Leads() && Read() is {} now && now.AsSpan().SequenceEqual(all);
    // Behind each case: its doing is added to what stood there. Before the next one, and
    // before the end, nothing else may have come to it.
    internal bool Note() {
        if (!Leads() || Read() is not {} now || !now.AsSpan().StartsWith(known)) return false;
        known=now;
        return true;
    }
    internal bool Still() => Holds(known);
    internal static string Mark(byte[] all) => Convert.ToHexString(SHA256.HashData(all));
    // One run was begun on top of "before", and nothing else was written.
    internal static bool Opened(byte[]? before,byte[]? after) => before!=null && after!=null &&
        after.AsSpan().StartsWith(before) && Regex.IsMatch(Encoding.ASCII.GetString(after[before.Length..]),@"\Aopen [0-9a-f]{32}\n\z");
    // No alarm, by the rule of the supervisor: these two are its own, word for word
    // (Ledger.cs). The last line is made again and compared, and never parsed.
    internal static byte[] Seal(byte[] before,string kind) => Encoding.ASCII.GetBytes(
        "seal "+kind+" "+before.Length+" "+Convert.ToHexString(SHA256.HashData(before))+"\n");
    static bool Settled(byte[] all) {
        if (all.Length==0) return true;
        if (all[^1]!=(byte)'\n') return false;
        int start=all.AsSpan(0,all.Length-1).LastIndexOf((byte)'\n')+1;
        byte[] before=all[..start];
        var last=all.AsSpan(start);
        return last.SequenceEqual(Seal(before,"stopped")) || last.SequenceEqual(Seal(before,"unstarted")) ||
            last.SequenceEqual(Seal(before,"cleared"));
    }
    internal static bool Quiet(byte[]? all) => all!=null && all.Length<=Most-Room && Settled(all);
    // Removes the file, or says why it stays. It stays whenever a case has failed. It goes
    // only if the place still leads to it, nobody has written to it since the last case,
    // it holds no alarm, and it has as many runs in it as this suite began. The file is
    // handed on from handle to handle, each opened out of the one before while that is
    // still open, and never by its name. The last one lets nobody write any more. Between
    // the first and the last somebody could rename it or mark it for removal. Then the
    // last does not open, or the place leads elsewhere, and whatever is there stays.
    internal string Drop(int begun,bool clean) {
        if (!clean) return "kept after-a-failure";
        try {
            using var bridge=ReOpenFile(held,0x80000000,7,0);
            if (bridge.IsInvalid) { Tell(); return "kept unclear"; }
            if (Identity(bridge)!=mine) return "kept unclear";
            held.Dispose(); // it does not allow a removal, and the next one asks for that
            using (var last=ReOpenFile(bridge,0x80010000,1,0)) {
                if (last.IsInvalid) { Tell(); return "kept unclear"; }
                if (Identity(last)!=mine) return "kept unclear";
                bridge.Dispose();
                if (!Leads()) return "kept another-file";
                byte[]? all=Whole(last);
                if (all==null || !Quiet(all)) return "kept with-alarm";
                if (!all.AsSpan().SequenceEqual(known)) return "kept changed-since";
                if (Regex.Matches(Encoding.ASCII.GetString(all),"(?m)^open ").Count!=begun) return "kept with-other-runs";
                byte yes=1;
                if (!SetFileInformationByHandle(last,4,ref yes,1)) { Tell(); return "kept not-removable"; }
            }
            return State(Place)=="absent" ? "removed" : "kept not-removable";
        } catch (Exception) { return "kept unclear"; }
    }
    // The volume, the number of the file on it, and when it was made.
    static string Identity(SafeFileHandle file) {
        var facts=new uint[13]; // BY_HANDLE_FILE_INFORMATION
        if (!GetFileInformationByHandle(file,facts)) { Tell(); throw new IOException(); }
        return $"{facts[7]:X8}-{facts[11]:X8}{facts[12]:X8}-{facts[2]:X8}{facts[1]:X8}";
    }
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,ExactSpelling=true,SetLastError=true)]
    static extern SafeFileHandle CreateFileW(string name,uint access,uint share,nint security,uint disposition,uint flags,nint template);
    [DllImport("kernel32.dll",SetLastError=true)] static extern SafeFileHandle ReOpenFile(SafeFileHandle file,uint access,uint share,uint flags);
    [DllImport("kernel32.dll",SetLastError=true)] static extern bool GetFileInformationByHandle(SafeFileHandle file,[Out] uint[] facts);
    [DllImport("kernel32.dll",SetLastError=true)] static extern bool SetFileInformationByHandle(SafeFileHandle file,int kind,ref byte value,uint size);
}

static class Owned {
    internal static readonly Guid Subject=Guid.NewGuid();
    static void Check(bool ok,[CallerLineNumber] int line=0) => Cases.Check(ok,line);
    internal static T Said<T>(Task<T> task,[CallerLineNumber] int line=0) {
        Check(task.Wait(10000),line);
        return task.Result;
    }
    static string Fresh() => Guid.NewGuid().ToString("N");
    static NamedPipeServerStream Serve(string name) => new(name,PipeDirection.InOut,1,PipeTransmissionMode.Byte,PipeOptions.Asynchronous|PipeOptions.CurrentUserOnly);
    // This process on a line of its own making: nobody there has to be created.
    static Knock Alone(out Staged wire,Func<string,byte[]> answer,Func<long>? clock=null) {
        var self=Process.GetCurrentProcess();
        wire=new Staged((uint)self.Id,answer);
        return new Knock(self.SafeHandle,wire,clock ?? (()=>Environment.TickCount64));
    }
    static byte[] Frame(string text) => Knock.Frame(text);
    // The good answer to each request.
    static string Good(string text) {
        string[] part=text.Split('/');
        return part[0] switch {
            "look"=>"paused/"+part[1],
            "stop"=>"accepted/"+part[1]+"/5000",
            "ask"=>"offer/"+part[3]+"/paused/"+new string('a',32)+"/"+new string('A',64)+"/2000",
            "clear"=>"cleared/"+part[1],
            _=>"resumed/"+part[1]
        };
    }

    static readonly (string Id,string Name,Action Body)[] all=[
        Of("1","asked-resumed-stopped",()=>{
            using var s=Held.Real().Ready();
            var offer=s.Ask(Act.Resume);
            Check(s.Count==1); // an offer starts nothing
            Check(s.Present(offer)==Word.Resumed);
            s.Runs();
            Thread.Sleep(1500); // long enough for the panel to come up and to be asked for its sign of life
            Check(s.Look()==Word.Running && s.Count==2 && !s.Cage.Ended.IsCompleted && !s.Knock.Unsure);
            Check(s.Stop()==Word.Accepted && !s.Knock.Unsure);
            s.Clean();
            int opens=s.Wire.Opens;
            Check(ReferenceEquals(s.Knock.Stop(),s.Knock.Stop()) && s.Look()==Word.Unsent && s.Wire.Opens==opens);
        }),
        Of("2","stopped-while-paused",()=>{
            using var s=Held.Real().Ready();
            Check(s.Stop()==Word.Accepted);
            s.Clean();
        }),
        Of("3","other-owner",()=>{
            // The same bytes under another name, and under the right name in another
            // place. The control is this program itself, on the same way.
            foreach (var (image,code) in new[]{(Environment.ProcessPath!,40u),(Path.Combine(AppContext.BaseDirectory,"Other.exe"),8u),(Path.Combine(AppContext.BaseDirectory,"Elsewhere","Samdive.exe"),8u)}) {
                using var s=new Stage();
                Peer.Start(s.Cage,"--proxy \""+Held.Lab+"\"",image);
                Check(s.End(40000) is {Verdict:Verdict.Unclean,Felled:false} end && end.Code==code);
            }
        }),
        Of("4","no-handle",()=>{
            using (var s=Held.Real(number:false)) s.Refuses(8);
            // The number alone, of a handle it was not given.
            using (var s=Held.Real(hand:false)) s.Refuses(8);
            // Without the argument its owner is another copy of itself, as before.
            using (var s=Held.Real("")) s.Refuses(8);
            // The owner is not named by the caller.
            using (var s=Held.Real("--owned \""+Environment.ProcessPath+"\"")) s.Refuses(2);
        }),
        Of("5","false-door",()=>{
            // Somebody has the name before the supervisor comes to it. The real one
            // does not start then, and nothing is said to the false one.
            NamedPipeServerStream? taken=null;
            try {
                using var s=Held.Real(before:x=>taken=Serve(Wire.Name(x.Cage.Process!)));
                s.Refuses(8);
            } finally { taken?.Dispose(); }
            // The same with a process that lives on, so that the line comes about.
            using var t=Held.Own("--wait");
            using var door=Serve(Wire.Name(t.Cage.Process!));
            var came=door.WaitForConnectionAsync();
            var asked=t.Knock.Ask(Act.Resume,Subject);
            Check(came.Wait(5000));
            Check(Said(door.ReadAsync(new byte[1]).AsTask())==0); // the line ends, and not one byte came
            Check(Said(asked).Word==Word.Unknown && t.Knock.Unsure && t.Wire.Opens==1 && t.Wire.Writes==0);
        }),
        Of("6","offer-too-old",()=>{
            using var s=Held.Real().Ready();
            var offer=s.Ask(Act.Resume);
            Thread.Sleep(2300);
            Check(s.Present(offer)==Word.Void && s.Look()==Word.Paused && s.Count==1 && !s.Knock.Unsure);
            Check(s.Stop()==Word.Accepted);
            s.Clean();
        }),
        Of("7","shown-twice",()=>{
            var book=Book.Real;
            byte[]? before,opened;
            using (var s=Held.Real().Ready()) {
                // From here to its end this supervisor is the one writer of the held file.
                before=book.Read();
                Check(book.Written() && Book.Quiet(before));
                Check(s.Present(s.Ask(Act.Resume))==Word.Resumed);
                s.Runs();
                // The very line of this run, taken while its writer still has the file.
                opened=book.Read();
                Check(book.Written() && s.Count==2 && Book.Opened(before,opened));
                // It dies in the middle of the run. That stands as an alarm.
                Check(Kernel.Real.Kill(s.Cage.Process!));
                Check(s.End() is {Verdict:Verdict.Unclean,Code:Kernel.Forced});
            }
            // The one alarm that is ever cleared here: the same file, byte for byte.
            Check(book.Holds(opened));
            using var t=Held.Real();
            Check(t.First()==Word.Blocked);
            Check(t.Present(t.Ask(Act.Resume,true))==Word.Blocked && t.Count==1);
            var clear=t.Ask(Act.Clear,true);
            // Again, now that the second one is the writer, and it speaks of exactly that content.
            Check(book.Written() && book.Holds(opened) && clear.Mark==Book.Mark(opened!));
            Check(t.Present(clear)==Word.Cleared && t.Present(clear)==Word.Void && t.Look()==Word.Paused);
            Check(book.Holds([..opened!,..Book.Seal(opened!,"cleared")]));
            var resume=t.Ask(Act.Resume);
            Check(t.Present(resume)==Word.Resumed && t.Present(resume)==Word.Running);
            t.Runs();
            Check(t.Stop()==Word.Accepted);
            t.Clean();
            Check(!t.Knock.Unsure);
        }),
        Of("8","offer-of-another",()=>{
            Offer old;
            using (var s=Held.Real().Ready()) {
                old=s.Ask(Act.Resume);
                Check(s.Stop()==Word.Accepted);
                s.Clean();
            }
            using var t=Held.Real().Ready();
            var own=t.Ask(Act.Resume);
            // The old one is void, and showing it has used up the new one.
            Check(t.Present(old)==Word.Void && t.Present(own)==Word.Void && t.Look()==Word.Paused && t.Count==1);
            Check(t.Stop()==Word.Accepted);
            t.Clean();
        }),
        Of("9","send-throws",()=>{
            using var s=Held.Real().Ready();
            var offer=s.Ask(Act.Resume);
            int opens=s.Wire.Opens,writes=s.Wire.Writes;
            s.Wire.BeforeWrite=()=>throw new InvalidOperationException();
            Check(s.Present(offer)==Word.Unknown && s.Knock.Unsure);
            s.Wire.BeforeWrite=()=>{ };
            Thread.Sleep(300);
            Check(s.Wire.Opens==opens+1 && s.Wire.Writes==writes+1); // once, and not again
            // Looking works, and takes nothing back. Nothing else is sent any more.
            Check(s.Look()==Word.Paused && s.Count==1 && s.Knock.Unsure);
            opens=s.Wire.Opens;
            Check(s.Present(offer)==Word.Unsent && Said(s.Knock.Ask(Act.Resume,Subject)).Word==Word.Unsent && s.Wire.Opens==opens);
            // The stop does. The processes end well, and the request stays unknown.
            Check(s.Stop()==Word.Accepted);
            s.Clean();
            Check(s.Knock.Unsure);
        }),
        Of("10","half-an-answer",()=>{
            foreach (string how in new[]{"head","body"}) {
                string name=Fresh();
                // Two bytes of the head, or half of a good answer, whose length is always this.
                int part=how=="head" ? 2 : Frame(Good("ask/resume/"+Fresh()+"/"+Fresh())).Length/2;
                using var up=Program.Signal(name+".up");
                using var sent=Program.Signal(name+"."+part);
                using var go=Program.Signal(name+".go");
                using var s=Held.Own("--fake "+how+" "+name);
                Check(up.WaitOne(10000));
                var asked=s.Knock.Ask(Act.Resume,Subject);
                // The other side has put down that it sent so many bytes. So many have
                // been read here, and the request still waits. Only then the line ends.
                Check(sent.WaitOne(5000));
                Until(()=>Volatile.Read(ref s.Wire.Taken)==part);
                Check(!asked.IsCompleted);
                go.Set();
                Check(Said(asked) is {Word:Word.Unknown,Offer:null} && s.Knock.Unsure && s.Wire.Taken==part);
                s.Clean(); // gone with code 0, and that settles nothing
                Check(s.Knock.Unsure && s.Wire.Writes==1);
                // Nobody is asked who is gone.
                Check(s.Look()==Word.Unknown && s.Wire.Opens==1);
            }
        }),
        Of("11","late-answer",()=>{
            using (var s=Held.Own("--fake late "+Fresh())) {
                var asked=s.Knock.Ask(Act.Resume,Subject);
                Check(Said(asked).Word==Word.Unknown && !s.Cage.Ended.IsCompleted);
                s.Clean(); // it has given its whole answer meanwhile, to nobody
                Check(asked.Result.Word==Word.Unknown && s.Knock.Unsure);
            }
            // To the millisecond, by a clock that is set by hand.
            foreach (var (spent,word) in new[]{(Knock.LimitMs-1,Word.Offered),(Knock.LimitMs,Word.Unknown)}) {
                long hand=1000;
                var knock=Alone(out var wire,text=>Frame(Good(text)),()=>Interlocked.Read(ref hand));
                wire.BeforeRead=_=>{ Interlocked.Exchange(ref hand,1000+spent); return Task.CompletedTask; };
                Check(Said(knock.Ask(Act.Resume,Subject)).Word==word && knock.Unsure==(word==Word.Unknown));
            }
        }),
        Of("12","answer-of-another-time",()=>{
            var gates=new[]{new TaskCompletionSource(),new TaskCompletionSource()};
            using var over=new ManualResetEvent(false);
            int ends=0;
            var knock=Alone(out var wire,text=>Frame(Good(text)));
            wire.BeforeRead=turn=>turn<=2 ? gates[turn-1].Task : Task.CompletedTask;
            // The second cannot end before its gate opens, so the first end is that of the first.
            wire.Done=()=>{ if (Interlocked.Increment(ref ends)==1) over.Set(); };
            var first=knock.Ask(Act.Resume,Subject);
            Check(Said(first).Word==Word.Unknown);
            var second=knock.Look();
            Until(()=>Volatile.Read(ref wire.Opens)==2);
            Check(Said(knock.Look()).Word==Word.Unsent); // one at a time
            // The whole good answer to the first, while the second is under way.
            gates[0].SetResult();
            Check(over.WaitOne(5000)); // its exchange has come to its very end
            Check(first.Result is {Word:Word.Unknown,Offer:null} && knock.Unsure && !second.IsCompleted);
            gates[1].SetResult();
            Check(Said(second).Word==Word.Paused && knock.Unsure);
        }),
        Of("13","stop-goes-first",()=>{
            foreach (bool change in new[]{false,true}) {
                string name=Fresh();
                using var heard=Program.Signal(name);
                using var done=Program.Signal(name+".done");
                using var s=Held.Own("--fake hold "+name);
                var asked=change ? s.Knock.Ask(Act.Resume,Subject) : s.Knock.Look();
                Check(heard.WaitOne(10000) && !asked.IsCompleted);
                var clock=Stopwatch.StartNew();
                Check(s.Stop()==Word.Accepted && clock.ElapsedMilliseconds<2000);
                done.Set(); // it lives until its answer has been judged
                // The look leaves nothing open. The other one does, for good.
                Check(Said(asked).Word==(change ? Word.Unknown : Word.Dropped) && s.Knock.Unsure==change);
                s.Clean(); // it had both frames, in this order
                Check(s.Knock.Unsure==change && s.Wire.Writes==2);
            }
        }),
        Of("14","stop-does-not-arrive",()=>{
            // Neither a line that throws nor one that holds its thread moves the end.
            foreach (bool hangs in new[]{false,true}) {
                using var s=Held.Own("--wait");
                s.Wire.BeforeOpen=()=>{ if (hangs) Thread.Sleep(4000); throw new InvalidOperationException(); };
                var clock=Stopwatch.StartNew();
                s.Cage.Stop();
                long due=s.Cage.Due;
                var stop=s.Knock.Stop();
                Check(clock.ElapsedMilliseconds<1000 && s.Knock.Unsure);
                Check(Said(stop).Word==Word.Unknown && s.Knock.Unsure && s.Cage.Due==due);
                Check(s.End() is {Verdict:Verdict.Unclean,Code:Kernel.Forced,Felled:true} && s.Cage.Due==due);
                Check(clock.ElapsedMilliseconds is >=7900 and <10000 && s.Wire.Opens==1);
            }
        }),
        Of("15","answers",Answers),
        Of("16","one-handle",()=>{
            // Another handle that could be inherited, and a variable of ours. Neither gets there.
            using var self=Process.GetCurrentProcess();
            Environment.SetEnvironmentVariable("SAMDIVE_MARK","1");
            Check(DuplicateHandle(self.SafeHandle,self.SafeHandle.DangerousGetHandle(),self.SafeHandle,out var other,0x1000,true,0));
            using (other)
            using (var s=Held.Own("--heir "+self.Id+" "+other.DangerousGetHandle())) s.Clean();
            using var heir=new Heir();
            Check(heir.Variables().Length==5 && heir.Variables("C:\\x").Length==6 && heir.Variables().All(x=>!x.StartsWith("DOTNET_ROOT",StringComparison.Ordinal)));
        }),
        Of("17","limit-behind-the-answer",()=>{
            // The whole good answer has been read in time. The clock moves while the
            // line is closed, or behind the wait, which has ended well.
            foreach (bool closing in new[]{true,false})
            foreach (var (spent,word) in new[]{(Knock.LimitMs-1,Word.Offered),(Knock.LimitMs,Word.Unknown)}) {
                long hand=1000;
                int moved=0;
                var knock=Alone(out var wire,text=>Frame(Good(text)),()=>Interlocked.Read(ref hand));
                void Move() { Interlocked.Exchange(ref hand,1000+spent); Interlocked.Increment(ref moved); }
                if (closing) wire.Closed=_=>Move(); else wire.Behind=Move;
                Check(Said(knock.Ask(Act.Resume,Subject)).Word==word && knock.Unsure==(word==Word.Unknown) && moved==1);
            }
        }),
        Of("18","stop-before-the-verdict",()=>{
            foreach (bool change in new[]{false,true}) {
                var knock=Alone(out var wire,text=>Frame(Good(text)));
                Reply? stopped=null;
                bool latched=false;
                int turns=0;
                // The wait for the answer has ended well, and the verdict is held up
                // here. The stop comes now, and has its own answer before that goes on.
                wire.Behind=()=>{
                    if (Interlocked.Increment(ref turns)!=1) return;
                    var stop=knock.Stop();
                    Check(stop.Wait(5000)); // within the wait outside
                    stopped=stop.Result;
                    latched=knock.Unsure;
                };
                var asked=Said(change ? knock.Ask(Act.Resume,Subject) : knock.Look());
                Check(stopped is {Word:Word.Accepted} && turns==2 && wire.Opens==2 && wire.Writes==2);
                Check(asked is {Offer:null} && asked.Word==(change ? Word.Unknown : Word.Dropped));
                Check(latched==change && knock.Unsure==change);
            }
        }),
        Of("19","line-ends-badly",()=>{
            foreach (bool change in new[]{false,true}) {
                var knock=Alone(out var wire,text=>Frame(Good(text)));
                int thrown=0;
                wire.Closed=turn=>{ if (turn==1) { thrown++; throw new IOException(); } };
                Check(Said(change ? knock.Ask(Act.Resume,Subject) : knock.Look()) is {Word:Word.Unknown,Offer:null} && thrown==1 && knock.Unsure==change);
                // The next line ends well, and takes nothing back.
                Check(Said(knock.Look()).Word==Word.Paused && knock.Unsure==change);
            }
        }),
        Of("20","gone-behind-the-answer",()=>{
            foreach (bool closing in new[]{true,false})
            foreach (string verb in new[]{"look","ask","clear","resume","stop"}) {
                var knock=Alone(out var wire,text=>Frame(Good(text)));
                int gone=0;
                void Go() { wire.Lives=false; Interlocked.Increment(ref gone); }
                if (closing) wire.Closed=_=>Go(); else wire.Behind=Go;
                // Only a stop that was accepted is excused: to go is what it asked for.
                Check(Said(Sent(knock,verb)) is {Offer:null} reply && reply.Word==(verb=="stop" ? Word.Accepted : Word.Unknown));
                Check(gone==1 && knock.Unsure==(verb is not ("look" or "stop")));
            }
            // A real process, asked by its real handle. The clock stands still, so that
            // nothing but its end can make the difference.
            using var s=Held.Own("--wait");
            var real=new Staged(Wire.Id(s.Cage.Process!),text=>Frame(Good(text))) {Truly=true};
            var held=new Knock(s.Cage.Process!,real,()=>1000);
            Check(Said(held.Ask(Act.Resume,Subject)).Word==Word.Offered && !held.Unsure);
            bool dead=false;
            real.Behind=()=>{ Check(Kernel.Real.Kill(s.Cage.Process!)); Until(()=>s.Cage.Ended.IsCompleted); dead=true; }; // 5 seconds, within the 10 outside
            Check(Said(held.Ask(Act.Resume,Subject)) is {Word:Word.Unknown,Offer:null} && dead && held.Unsure);
        }),
        Of("21","no-such-act",()=>{
            foreach (int odd in new[]{-1,2,int.MinValue,int.MaxValue}) {
                var texts=new List<string>();
                var knock=Alone(out var wire,text=>{ lock (texts) texts.Add(text); return Frame(Good(text)); });
                Check(Said(knock.Ask((Act)odd,Subject)) is {Word:Word.Unsent,Offer:null});
                Check(Said(knock.Present(new Offer((Act)odd,Fresh(),false,Fresh(),"unread"))) is {Word:Word.Unsent,Offer:null});
                Check(wire.Opens==0 && wire.Writes==0 && !knock.Unsure);
                // The two there are go out, each under its own name.
                foreach (var (act,verb,word) in new[]{(Act.Clear,"clear",Word.Cleared),(Act.Resume,"resume",Word.Resumed)}) {
                    texts.Clear();
                    var offer=Said(knock.Ask(act,Subject)).Offer;
                    Check(offer!=null && offer.Act==act && Said(knock.Present(offer)).Word==word);
                    Check(texts.Count==2 && texts[0].StartsWith("ask/"+verb+"/",StringComparison.Ordinal) && texts[1].StartsWith(verb+"/",StringComparison.Ordinal));
                }
                Check(wire.Opens==4 && wire.Writes==4 && !knock.Unsure);
            }
        }),
        Of("22","ledger-of-this-suite",()=>{
            // A second suite would be refused now, and so would one that cannot tell.
            var book=Book.Real;
            Check(Book.Take()=="present" && ReferenceEquals(book,Book.Real) && Book.State(book.Place+"|")=="unclear" && Book.State(book.Place+".none")=="absent");
            // It is held, it has no writer now, and nothing has come to it since the last case.
            Check(book.Still() && !book.Written() && Book.Quiet(book.Read()));
        }),
        Of("23","alarm-of-another",()=>{
            // On a ledger of its own. A run is on record, and one more was begun.
            string place=Apart();
            Check(Book.Make(place,out var made)==null && Book.Make(place,out _)=="present");
            using var book=made!;
            byte[] first=Line(),before=[..first,..Book.Seal(first,"stopped")],opened=[..before,..Line()],other=[..before,..Line()];
            Put(place,opened);
            Check(Book.Opened(before,book.Read()) && book.Holds(opened) && !book.Written());
            // The same file and the same beginning, with another run on top. That looks just as good, and is not it.
            Put(place,other);
            Check(Book.Opened(before,book.Read()) && !book.Holds(opened) && Book.Mark(other)!=Book.Mark(opened));
            Put(place,opened);
            Check(book.Holds(opened));
            // While it is held, nobody puts another file in its place, and one writer can have it as the supervisor does.
            string copy=place+".copy";
            File.WriteAllBytes(copy,opened);
            Check(Stays(()=>File.Delete(place)) && Stays(()=>File.Move(place,place+".old")) && Stays(()=>File.Move(copy,place,true)) && book.Holds(opened));
            using (new FileStream(place,FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.Read,1,FileOptions.WriteThrough)) Check(book.Written() && book.Holds(opened));
            // Another file with the same content, byte for byte, where the ledger is looked for.
            book.Place=copy;
            Check(File.ReadAllBytes(copy).AsSpan().SequenceEqual(book.Read()) && !book.Holds(opened) && !book.Note());
            Check(book.Drop(2,true)=="kept another-file");
            // Neither is touched by the refusal.
            Check(Intact(place,opened) && Intact(copy,opened));
        }),
        Of("24","seal-to-the-letter",()=>{
            byte[] open=Line();
            string Sealed(string kind) => Encoding.ASCII.GetString(Book.Seal(open,kind));
            // The controls, and then what the supervisor would call an alarm.
            Check(Dropped([],0)=="removed");
            foreach (string kind in new[]{"stopped","unstarted","cleared"}) Check(Dropped([..open,..Book.Seal(open,kind)],1)=="removed");
            string good=Sealed("stopped"),length=" "+open.Length+" ";
            foreach (string bad in new[]{good.Replace(length," 0"+open.Length+" "),good.Replace(length," +"+open.Length+" "),good.Replace(length," "+(open.Length+1)+" "),
                good[..^2]+(good[^2]=='0' ? '1' : '0')+"\n",good.ToLowerInvariant(),good[..^1],good[..^1]+"\r\n",good+"\n",good+"halt "+Fresh()+"\n",Sealed("halted"),""})
                Check(bad!=good && Dropped([..open,..Encoding.ASCII.GetBytes(bad)],1)=="kept with-alarm");
            // As long as it may be, and one byte longer. Both have a good seal.
            foreach (int more in new[]{0,1}) {
                byte[] full=new byte[Book.Most-Book.Room-Book.Seal(new byte[Book.Most-Book.Room-200],"stopped").Length+more];
                Array.Fill(full,(byte)'x');
                open.CopyTo(full,0);
                full[^1]=(byte)'\n';
                byte[] whole=[..full,..Book.Seal(full,"stopped")];
                Check(whole.Length==Book.Most-Book.Room+more && Dropped(whole,1)==(more==0 ? "removed" : "kept with-alarm"));
            }
            // Nothing wrong with the ledger itself. One run in it, and one fewer or one more was begun.
            byte[] fine=[..open,..Book.Seal(open,"stopped")];
            Check(Dropped(fine,0)=="kept with-other-runs" && Dropped(fine,2)=="kept with-other-runs");
            Check(Dropped(fine,1,clean:false)=="kept after-a-failure");
            Check(Dropped(fine,1,later:[..fine,..Book.Seal(fine,"unstarted")])=="kept changed-since");
        }),
        Of("25","stop-taken-up",()=>{
            // Gone behind its whole answer, and every other thing that is asked of a stop still holds.
            foreach (var (what,word) in new[]{("gone",Word.Accepted),("dead-before",Word.Unknown),("badly-closed",Word.Unknown),("just-in-time",Word.Accepted),("late",Word.Unknown),("stopping",Word.Unknown),("late-word",Word.Unknown)}) {
                long hand=1000;
                var knock=Alone(out var wire,text=>Frame(what switch { "stopping"=>"stopping/"+Number(text),"late-word"=>"late/"+Number(text),_=>Good(text) }),()=>Interlocked.Read(ref hand));
                // While the frame comes in, and not behind it.
                if (what=="dead-before") wire.BeforeRead=_=>{ wire.Lives=false; return Task.CompletedTask; };
                wire.Closed=_=>{
                    wire.Lives=false;
                    if (what=="just-in-time") Interlocked.Exchange(ref hand,1000+Knock.LimitMs-1);
                    if (what=="late") Interlocked.Exchange(ref hand,1000+Knock.LimitMs);
                    if (what=="badly-closed") throw new IOException();
                };
                Check(Said(knock.Stop()) is {Offer:null} reply && reply.Word==word && knock.Unsure==(word==Word.Unknown) && wire.Writes==1);
            }
        })
    ];
    static (string,string,Action) Of(string id,string name,Action body) => (id,name,body);
    static void Until(Func<bool> done,[CallerLineNumber] int line=0) => Cases.Until(done,5000,line);
    static Task<Reply> Sent(Knock knock,string verb) => verb switch {
        "look"=>knock.Look(),
        "ask"=>knock.Ask(Act.Resume,Subject),
        "clear"=>knock.Present(new Offer(Act.Clear,Fresh(),false,Fresh(),"unread")),
        "resume"=>knock.Present(new Offer(Act.Resume,Fresh(),false,Fresh(),"unread")),
        _=>knock.Stop()
    };
    // Ledgers to try the refusals on, in the one folder of x that can be written to
    // (owned.ps1). Each has a folder of its own, and what is kept stays there.
    static string Apart() => Path.Combine(AppContext.BaseDirectory,"Scratch",Fresh(),"supervisor.ledger");
    static byte[] Line() => Encoding.ASCII.GetBytes("open "+Fresh()+"\n");
    static void Put(string place,byte[] all) {
        using var file=new FileStream(place,FileMode.Open,FileAccess.Write,FileShare.ReadWrite);
        file.SetLength(0);
        file.Write(all);
    }
    // Refused by Windows, one way or the other.
    static bool Stays(Action act) {
        try { act(); return false; } catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return true; }
    }
    static bool Intact(string place,byte[] all) => File.Exists(place) && File.ReadAllBytes(place).AsSpan().SequenceEqual(all);
    static string Dropped(byte[] all,int begun,bool clean=true,byte[]? later=null) {
        string place=Apart();
        Check(Book.Make(place,out var made)==null);
        using var book=made!;
        Put(place,all);
        Check(book.Note()==(all.Length<=Book.Most-Book.Room));
        if (later!=null) Put(place,later);
        string said=book.Drop(begun,clean);
        // Whatever the reason to keep it: what stays is what stood there, byte for byte.
        Check(said=="removed" ? !File.Exists(place) : Intact(place,later ?? all));
        return said;
    }

    // What is an answer to what. Everything else leaves the request unknown.
    static void Answers() {
        var offer=new Offer(Act.Resume,Fresh(),false,Fresh(),"unread");
        var clear=new Offer(Act.Clear,Fresh(),false,Fresh(),"unread");
        Word Told(string verb,Func<string,byte[]> answer,bool alive=true,uint? server=null) {
            using var self=Process.GetCurrentProcess();
            var wire=new Staged(server ?? (uint)self.Id,answer);
            if (!alive) wire.BeforeRead=_=>{ wire.Lives=false; return Task.CompletedTask; };
            var knock=new Knock(self.SafeHandle,wire,()=>Environment.TickCount64);
            var reply=Said(verb switch { "look"=>knock.Look(),"ask"=>knock.Ask(Act.Resume,Subject),"clear"=>knock.Present(clear),"resume"=>knock.Present(offer),_=>knock.Stop() });
            Check(knock.Unsure==(reply.Word==Word.Unknown && verb!="look") && (reply.Offer!=null)==(reply.Word==Word.Offered) && wire.Opens==1);
            return reply.Word;
        }
        string[] verbs=["look","ask","clear","resume","stop"];
        // Each word to each request, with the right number.
        var known=new Dictionary<string,string[]> {
            ["look"]=["paused","blocked","running","stopping","late"],["ask"]=["running","stopping","late","void"],
            ["clear"]=["blocked","running","stopping","late","void","cleared"],["resume"]=["blocked","running","stopping","late","void","resumed"],["stop"]=["stopping","late"]
        };
        foreach (string verb in verbs) {
            Check(Told(verb,text=>Frame(Good(text)))==verb switch { "look"=>Word.Paused,"ask"=>Word.Offered,"clear"=>Word.Cleared,"resume"=>Word.Resumed,_=>Word.Accepted });
            foreach (string word in new[]{"paused","blocked","running","stopping","late","void","cleared","resumed","accepted","offer","Paused",""}) {
                var told=Told(verb,text=>Frame(word+"/"+Number(text)));
                Check(known[verb].Contains(word) ? told.ToString().Equals(word,StringComparison.OrdinalIgnoreCase) : told==Word.Unknown);
            }
            // The good answer, and one thing wrong with it.
            Check(Told(verb,text=>Frame(Good(text).Replace(Number(text),Fresh())))==Word.Unknown);
            Check(Told(verb,text=>Frame(Good(text)+"/"))==Word.Unknown && Told(verb,text=>Frame(" "+Good(text)))==Word.Unknown);
            Check(Told(verb,text=>Frame(Good(text))[..^1])==Word.Unknown && Told(verb,text=>Frame(Good(text))[..3])==Word.Unknown && Told(verb,_=>[])==Word.Unknown);
            Check(Told(verb,text=>Frame(Good(text)),alive:false)==Word.Unknown && Told(verb,text=>Frame(Good(text)),server:4)==Word.Unknown);
            // Lengths nobody may send, and bytes that are no text.
            foreach (byte[] head in new byte[][]{[0,0,0,0],[1,8,0,0],[255,255,255,255],[255,255,255,127]}) Check(Told(verb,text=>[..head,..Frame(Good(text))[4..],..new byte[2100]])==Word.Unknown);
            Check(Told(verb,text=>[..Frame(Good(text))[..^1],255])==Word.Unknown);
        }
        // An offer and an acceptance, field by field.
        string a=new('a',32),b=new('A',64);
        foreach (string rest in new[]{$"running/{a}/{b}/2000",$"paused/{a[1..]}/{b}/2000",$"paused/{a.ToUpperInvariant()}/{b}/2000",$"paused/{a}/{b[1..]}/2000",$"paused/{a}/{b.ToLowerInvariant()}/2000",$"paused/{a}/{b}/2001",$"paused/{a}/{b}"})
            Check(Told("ask",text=>Frame("offer/"+Number(text)+"/"+rest))==Word.Unknown);
        foreach (string rest in new[]{$"paused/{a}/unread/2000",$"blocked/{a}/{b}/2000"}) Check(Told("ask",text=>Frame("offer/"+Number(text)+"/"+rest))==Word.Offered);
        foreach (string rest in new[]{"5001","","05000"}) Check(Told("stop",text=>Frame("accepted/"+Number(text)+"/"+rest))==Word.Unknown);
        // The most one frame may hold, either way.
        Check(Frame(new string('x',Knock.Most)).Length==Knock.Most+4);
        try { Frame(new string('x',Knock.Most+1)); Check(false); } catch (IOException) { }
    }
    static string Number(string text) => text.Split('/') is ["ask",_,_,var n] ? n : text.Split('/')[1];

    // The parts of the program that Program.cs calls.

    // In the place of an owner. 40: the supervisor heard it. Otherwise the code the
    // supervisor went with.
    internal static int Proxy(string lab) {
        using var s=Held.Real(lab:lab);
        var clock=Stopwatch.StartNew();
        while (clock.ElapsedMilliseconds<20000) {
            if (s.Cage.Ended.IsCompleted) return (int)(s.Cage.Ended.Result.Code ?? 41);
            if (s.Look()==Word.Unknown) continue;
            Check(s.Stop()==Word.Accepted);
            s.End();
            return 40;
        }
        return 41;
    }
    // In the place of a supervisor. Zero only if everything came as it has to.
    internal static int Fake(string how,string heard) {
        using var self=Process.GetCurrentProcess();
        using var door=Serve(Wire.Name(self.SafeHandle));
        Program.Signal(heard+".up").Set();
        if (!door.WaitForConnectionAsync().Wait(15000)) return 50;
        byte[] whole=Frame(Good(Said(Knock.Receive(door,CancellationToken.None))));
        if (how=="hold") {
            Program.Signal(heard).Set();
            // Says nothing. The other side gives up and comes back with a stop.
            if (Said(door.ReadAsync(new byte[1]).AsTask())!=0) return 51;
            door.Disconnect();
            if (!door.WaitForConnectionAsync().Wait(10000)) return 52;
            string stop=Said(Knock.Receive(door,CancellationToken.None));
            if (!stop.StartsWith("stop/",StringComparison.Ordinal)) return 53;
            whole=Frame(Good(stop));
        }
        if (how is "head" or "body") {
            int part=how=="head" ? 2 : whole.Length/2;
            door.Write(whole[..part]);
            // How many went out stands in the name. The line ends when it is told to.
            Program.Signal(heard+"."+part).Set();
            return Program.Signal(heard+".go").WaitOne(10000) ? 0 : 54;
        }
        if (how=="late") Thread.Sleep(Knock.LimitMs+1500);
        try { door.Write(whole); }
        catch (IOException) when (how=="late") { return 0; } // nobody is there any more
        // As the supervisor does: until the other side has read it and hung up.
        if (how!="hold") return 0;
        Said(door.ReadAsync(new byte[1]).AsTask());
        return Program.Signal(heard+".done").WaitOne(10000) ? 0 : 55;
    }
    // What came with the birth of this process.
    internal static int Inherited(uint owner,nint other) {
        if (!nint.TryParse(Environment.GetEnvironmentVariable(Heir.Name),out nint given)) return 60;
        if (Environment.GetEnvironmentVariable("SAMDIVE_MARK")!=null) return 61;
        if (GetProcessId(given)!=owner || WaitForSingleObject(given,0)!=258) return 62;
        // Exactly these rights, and the other handle is not here.
        if (Rights(given)!=Heir.Watch) return 63;
        return GetProcessId(other)==owner ? 64 : 0;
    }
    static uint Rights(nint handle) {
        var facts=new uint[14]; // PUBLIC_OBJECT_BASIC_INFORMATION: attributes, granted access, ...
        return NtQueryObject(handle,0,facts,56,out _)==0 ? facts[1] : 0;
    }
    [DllImport("ntdll.dll")] static extern int NtQueryObject(nint handle,int kind,[Out] uint[] facts,uint size,out uint used);
    [DllImport("kernel32.dll")] static extern uint GetProcessId(nint process);
    [DllImport("kernel32.dll")] static extern uint WaitForSingleObject(nint handle,uint milliseconds);
    [DllImport("kernel32.dll",SetLastError=true)]
    static extern bool DuplicateHandle(SafeProcessHandle from,nint handle,SafeProcessHandle to,out SafeFileHandle copy,uint access,bool inherit,uint options);

    internal static int Run() {
        // Before anything else. Nothing has been started or written when it says no.
        if (Book.Take() is {} why) {
            Console.WriteLine("LEDGER refused "+why+Book.Number+" at "+Book.Shown);
            return 9;
        }
        int failed=0;
        foreach (var (id,name,body) in all) {
            var clock=Stopwatch.StartNew();
            string result="OK";
            Book.Odd=0;
            // What has come to the ledger between two cases is nobody's here.
            try { Check(Book.Real.Still()); body(); }
            catch (Missed miss) { result="FAIL line="+miss.Line; }
            catch (Exception error) { result="FAIL type="+error.GetType().Name+" hr="+error.HResult.ToString("X8"); }
            bool noted;
            try { noted=Book.Real.Note(); } catch (Exception) { noted=false; }
            if (!noted && result=="OK") result="FAIL type=Ledger hr=00000000";
            if (result!="OK") { failed++; result+=Book.Number; }
            Console.WriteLine($"CASE {id} {name} {result} ms={clock.ElapsedMilliseconds}");
        }
        Book.Odd=0;
        Console.WriteLine("LEDGER "+Book.Real.Drop(Book.Begun,failed==0)+Book.Number+" at "+Book.Shown);
        Console.WriteLine(failed==0 ? $"PASS {all.Length} owned cases" : $"FAILED {failed} of {all.Length} owned cases");
        return failed==0 ? 0 : 1;
    }
}
