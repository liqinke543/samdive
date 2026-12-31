using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace Samdive.Link;

// What came of one step at the record.
// Done:    it stands on the disk and was read back, in time, and everything that
//          was asked for still held at that moment.
// Refused: nothing was written that takes away a block. A clearing may have left its
//          preparation, and that one blocks until the user clears again. Take() may
//          have made an empty file.
// Unknown: something may have been written, or not. This object blocks for good. What
//          the next one finds is what stands on the disk: settled if the mark that
//          completes is there and whole, and a block in every other case.
public enum Noted { Done, Refused, Unknown }
// What a look at the record says. "Open": something is not settled, or nobody can
// tell. "Full": there is no room for another run. That blocks as well, and nothing in
// here ends it. "Mark" names exactly this content. It is null when it could not be read,
// also because it is too long.
public sealed record Standing(bool Open,bool Full,string? Mark);

// The system calls of the record. Tests override them, on real folders.
internal class Shelf {
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
    static extern SafeFileHandle CreateFileW(string name,uint access,uint share,nint security,uint disposition,uint flags,nint template);
    // A thread of its own: a disk that does not answer holds up nobody else.
    internal virtual void Begin(ThreadStart body) => new Thread(body) {IsBackground=true,Name="Pending"}.Start();
    // The one writer, from here to the end. Others may read. A second writer, a
    // rename and a removal are refused by Windows for as long as this is open. Made
    // if there is none. A link in this place is not followed, and is no record.
    internal virtual FileStream Hold(string path) {
        var handle=CreateFileW(path,0xC0000000,1,0,4,0x80200080,0);
        try {
            if (handle.IsInvalid || (File.GetAttributes(handle) & (FileAttributes.Directory|FileAttributes.ReparsePoint))!=0) throw new IOException();
            return new FileStream(handle,FileAccess.ReadWrite,0);
        } catch { handle.Dispose(); throw; }
    }
    // The size is checked before anything is read.
    internal virtual byte[] Load(FileStream file) {
        long size=file.Length;
        if (size>Pending.Most) throw new IOException();
        var all=new byte[(int)size];
        file.Position=0;
        file.ReadExactly(all);
        return all;
    }
    internal virtual void Write(FileStream file,byte[] part) => file.Write(part,0,part.Length);
    internal virtual void Sync(FileStream file) => file.Flush(true);
}

// The main application's own record of runs whose end is not settled. It is not the
// ledger of the supervisor, and neither stands for the other. One file in a folder
// that the caller names. It is only ever added to, without an exception:
//
//   run <run>                                      written and read back before a request
//                                                  to go on may be sent
//   ready done <run> <request> <length> <digest>   this run is about to be settled
//   done <run> <request> <length> <digest>         and now it is
//   ready cleared <request> <theirs> <length> <digest>   the user wants it cleared. The
//                                                  digest is that of the content the user
//                                                  saw (and of "!" and an end of line, if it
//                                                  had none), "theirs" is the mark the supervisor
//                                                  offered to clear, and "request" is made
//                                                  from the whole of that offer
//   cleared <request> <length> <digest>            and now it is
//   ! and fail <id>, two lines                     the run was called into question
//
// The numbers at the end of a line cover every byte before it. The file is settled when
// it is empty, or when it is made of whole lines and the last one is a mark that completes
// ("done", "cleared") directly behind its own preparation. Anything else blocks: a run
// without its end, a preparation without its mark, half a line, a line that is not known,
// an edit, a file that cannot be read. A run can be done only directly behind its own line,
// and only if everything before that was settled. Settled never means "go".
// No text of a task is kept here, only numbers and digests.
//
// EVERY FIRST PART OF WHAT IS WRITTEN IS SAFE, be it one byte. No write is taken for
// whole: the disk may keep any number of its first bytes. Whatever stood there before,
// what is blocked stays blocked until the last byte of the mark that completes. The danger
// is half a line at the end of the file. It can be a mark that lacks nothing but its end
// of line, and one such byte would settle it. So no line is ever closed for it: what goes
// behind half a line begins with "!". A line that counts is made again and compared byte
// by byte, and it holds small letters, digits, A to F and spaces only. With "!" in it, it
// is none, whatever stood there and whatever comes. The end of line behind that closes a
// line that is broken for good. A run is only written behind a settled record, which ends
// with a whole line.
//
// There are two ways to settle, and no third:
//   Settle()  this run. Its cage says Cleared and does not dispute it, and the caller
//             says that its requests can be trusted. Both were named when the run was
//             registered, so the good end of another run does not serve.
//   Clear()   an old alarm. The user has seen it and asked for it now. No run of this
//             object is open, the caller says that the old processes are proven gone, the
//             supervisor has cleared its own ledger first, and the record is still the
//             one the user saw.
//
// THE ONE STEP THAT CANNOT BE UNDONE is the last part of the mark that completes, on
// the disk. A block goes first and is taken away last. The preparation is written and read
// back before that, and for a clearing before the supervisor is asked: from then on every
// reader finds a block, on whichever side the alarm was. In front of each of the two parts
// of the mark everything is asked once more in one step inside the gate, the clock last. If
// anything does not hold the part is not written, and the block stays. Nothing takes such a
// mark back afterwards, and nothing relies on that.
//
// What is unknown blocks this object for good. For the next one the disk decides, and
// nothing else: half a mark is none, and a whole one settles, also when the answer was lost
// or came too late. Everything it stands for had been shown inside the gate before. The gate
// is not held while the disk writes, or a disk that hangs would hold up the stop. So there
// is a gap between the last question and the last part. What is lost in it is told as
// Unknown here, and the mark stands there whole if the disk took it.
//
// The way back from a preparation without its mark is a whole new clearing: the user is
// asked again, the supervisor makes a new offer, and a new preparation is bound to that one.
// It never goes on by itself, and an old click or an old offer is not renewed. An offer is
// good for one preparation, whether the supervisor was ever shown it or not. Its number is
// used up in this process before the first byte is written, and it is looked for in the
// record, so that another object does not take it either. Then nothing is written and nobody
// is asked. Also an offer that was not sent is over: only a new one clears. The supervisor
// says "cleared" also when it had no alarm, and only over the content that its new offer
// named, so that is the proof that it has none now. The mark in the old preparation is
// evidence and no condition: a clearing of an alarm changes the ledger of the supervisor,
// and one without an alarm need not, so whether the two are the same says nothing. An
// alarm that came to the supervisor in between is cleared by the new click as well. It is
// the one the user was shown.
//
// Two limits, and the file is never made shorter. A run is registered only if its line ends
// at Brim or before. The two lines that close may go on to Most. A run needs 150+144 bytes
// for them, a clearing up to 2+217+146. While a run of this object is open nothing else is
// written behind it but Denounce(), and that one gives up settling. So all of the 2048 bytes
// between the two are there for it, and a run that was registered can always be settled.
// Clearings use up what is left behind that, and are refused in the end. There is no way back
// from there in here.
//
// Denounce() says that a run cannot be trusted. It writes "!" and one line of a fixed form
// behind whatever stands there. It does not read first, asks for no limit of length and
// shortens nothing: its first byte and all behind it can only add a block, and a file that
// is too long to be read blocks too.
//
// Two locks. "desk" is held by the one thread that uses the disk, for as long as the
// disk takes. "gate" guards what is told and decided, and whoever has it reads and
// writes memory and the clock only. The answer to a step is fixed in one place, once,
// inside the gate (Close), together with the look at the clock.
//
// "trusted" and "gone" are asked inside the gate. They read memory, and never wait and
// never call in here. One that throws has said no.
public sealed class Pending : IDisposable {
    internal const string Name="pending.runs";
    // For each step at the disk, and for a clearing, in which the supervisor is asked too.
    internal const int DiskMs=5000,ClearMs=DiskMs+Knock.LimitMs+500;
    // The most that is ever read or written by a step, and the most that the line of a run
    // may reach. What is between the two is there for the lines that close.
    internal const int Most=1024*1024,Brim=Most-2048;

    // One step. "Against": it only ever adds a block, so nothing can speak against it.
    sealed class Turn(long until,bool against) {
        internal readonly long Until=until;
        internal readonly bool Against=against;
        internal readonly TaskCompletionSource<Noted> End=new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal bool Closed;
    }
    // The run that is open here, and everything in the file up to its line.
    sealed record Entry(string Run,byte[] Body,Cage Cage,Func<bool> Trusted);
    // The requests that went into a preparation, or were about to, in this process. The
    // supervisor hears only the process that holds it, so no other one can use them.
    static readonly HashSet<string> spent=[];

    readonly string path;
    readonly Shelf shelf;
    readonly Func<long> clock;
    readonly object desk=new(),gate=new();
    FileStream? file; // at the desk only
    // All of these inside the gate only. "used", "lost", "full" and "shut" are never taken back.
    Entry? mine;
    Turn? under,against;
    int busy; // threads that were started and have not come to their end
    bool used,held;
    bool alarmed; // something open was read, and has not been cleared here
    bool lost;    // something is unknown here
    bool full;    // no other run fits behind what was read
    bool tried;   // a run may have been written by this object
    bool shut;
    readonly TaskCompletionSource released=new(TaskCreationOptions.RunContinuationsAsynchronously);

    // The folder must be there. It is the caller's business where it leads: the folders
    // of a packaged application may well be redirected, so no final path is compared.
    public Pending(string folder) : this(folder,new Shelf(),()=>Environment.TickCount64) { }
    internal Pending(string folder,Shelf shelf,Func<long> clock) {
        if (!Path.IsPathFullyQualified(folder)) throw new ArgumentException("Not a full path");
        path=Path.Combine(folder,Name);
        this.shelf=shelf;
        this.clock=clock;
    }
    // Whether nothing new may begin. Known at once, whatever the disk is doing. False
    // is no permission: it says that this object knows of nothing in the way.
    public bool Blocked { get { lock (gate) return !held || alarmed || lost || full || shut || mine!=null || under!=null; } }

    internal bool Idle { get { lock (gate) return busy==0; } }

    // Every step below comes back within its limit. None throws or holds its caller. One
    // at a time: what comes in meanwhile is refused, but for Denounce().

    // Once, and first. Only one object on this machine gets the file, until its Dispose().
    public Task<Noted> Take() => Go(DiskMs,()=>!used && (used=true),turn=>{
        try { file=shelf.Hold(path); } catch (Exception) { }
        var all=Content();
        if (all==null) { Close(turn,Noted.Refused); return; }
        bool open=!Settled(all);
        Close(turn,Noted.Done,null,()=>{ held=true; alarmed=open; });
    });
    public async Task<Standing> See() {
        var found=new Standing(true,false,null);
        await Go(DiskMs,()=>held,turn=>{
            var all=Content();
            if (all==null) { Close(turn,Noted.Refused); return; }
            Entry? own;
            lock (gate) own=mine;
            bool open=!Settled(all),foreign=open && !(own!=null && Same(own.Body,all));
            string mark=Mark(all);
            Close(turn,Noted.Done,null,()=>{ alarmed|=foreign; found=new(open || alarmed || lost,Full(all),mark); });
        }).ConfigureAwait(false);
        return found;
    }
    // Before the first request to go on. Only Done lets it be sent. "theirs" is what
    // the supervisor said last: with an alarm of its own, or no answer, nothing is
    // registered. The cage holds that supervisor and has not begun to end it. Done says that
    // the line stands and that this still held then. It says nothing about any time after.
    public Task<Noted> Register(Guid run,Word theirs,Cage cage,Func<bool> trusted) {
        if (run==Guid.Empty || theirs!=Word.Paused) return Refused();
        string name=run.ToString("N");
        return Go(DiskMs,()=>held && !alarmed && mine==null,turn=>{
            var before=Content();
            if (before==null || !Settled(before)) {
                lock (gate) alarmed=true;
                Close(turn,Noted.Refused);
                return;
            }
            // A number is good for one run. The file knows the ones before.
            byte[] line=Began(name);
            if (Full(before) || Has(before,name) || !Starts(turn,cage,trusted)) { Close(turn,Noted.Refused); return; }
            // Whatever of it stands there blocks. It is not taken back.
            if (Append(before,line)) Close(turn,Noted.Done,()=>Runs(cage,trusted),()=>mine=new Entry(name,[..before,..line],cage,trusted));
        });
    }
    // The run that was registered here, and no other. Refused while its cage has not
    // ended well or its requests cannot be trusted. It stays open then.
    public Task<Noted> Settle(Guid run) {
        string name=run.ToString("N");
        return Go(DiskMs,()=>mine?.Run==name,turn=>{
            Entry entry;
            lock (gate) entry=mine!;
            bool Holds() => Proven(entry);
            if (!Proven(entry)) { Close(turn,Noted.Refused); return; }
            var now=Content();
            // Nobody else can write to it. If it is another one all the same, it is not ours to settle.
            if (now!=null && !Same(now,entry.Body)) return;
            if (now==null) { Close(turn,Noted.Refused); return; }
            var plan=Plan(now,"done "+name+" "+Guid.NewGuid().ToString("N"),"");
            // Asked again: the disk may have taken its time.
            if (plan.Length>Most || !Still(turn,Holds)) { Close(turn,Noted.Refused); return; }
            if (!Append(now,plan.Ready) || !Append(plan.Body,plan.Last,()=>Still(turn,Holds))) return;
            Close(turn,Noted.Done,Holds,()=>mine=null);
        });
    }
    // One click of the user on the alarm that "seen" names. The offer is the one the
    // supervisor made for it, and "present" shows it there, once. It is asked only
    // when everything here holds and the preparation stands. If it says a clear no, that one stays
    // and blocks, and this object can be asked again, with a new click and a new offer. An offer
    // that got as far as a preparation once is refused, and nothing is written for it.
    public Task<Noted> Clear(string? seen,Offer offer,Func<Offer,Task<Reply>> present,Func<bool> gone) {
        if (seen==null || !Digest(seen) || offer is not {Act:Act.Clear} || !Theirs(offer.Mark)) return Refused();
        return Go(ClearMs,()=>held && mine==null,turn=>{
            bool Holds() => Says(gone);
            var before=Content();
            if (before==null || Mark(before)!=seen) { Close(turn,Noted.Refused); return; }
            string request=Request(offer);
            var plan=Plan(before,"cleared "+request," "+offer.Mark);
            // Used up here, as the last thing before the first byte, and for good.
            if (plan.Length>Most || Has(before,request) || !Still(turn,Holds) || !Spend(request)) { Close(turn,Noted.Refused); return; }
            lock (gate) alarmed=true;
            if (!Append(before,plan.Ready)) return;
            // It took its time as well. The supervisor is not asked then.
            if (!Still(turn,Holds)) return;
            var word=Word.Unknown;
            var asked=present(offer);
            if (asked.Wait((int)Math.Clamp(turn.Until-clock(),1,ClearMs))) word=asked.Result.Word;
            if (word is Word.Unknown or Word.Dropped) return;
            if (word!=Word.Cleared) { Close(turn,Noted.Refused); return; }
            // From here on theirs is cleared and this one is not. The preparation blocks.
            var now=Content();
            if (now==null || !Same(now,plan.Body) || !Append(now,plan.Last,()=>Still(turn,Holds))) return;
            Close(turn,Noted.Done,Holds,()=>alarmed=false);
        });
    }
    // The run is called into question, whatever was said about it before, also behind a
    // Done. Blocks here at once, before the disk is asked. Then a line that is no mark goes
    // behind everything, also when that comes too late to be told. Once: every further call
    // gets the same answer. Without a run of this object, or behind Dispose(), nothing is
    // written. If it is not Done the next object may find the run settled. The caller must
    // not go on with another one then, and has to tell the user.
    public Task<Noted> Denounce() {
        Turn turn;
        lock (gate) {
            lost=true;
            if (against!=null) return against.End.Task;
            if (shut || !tried) return Refused();
            against=turn=new Turn(clock()+DiskMs,true);
            busy++;
        }
        return Run(turn,x=>{ if (Against()) Close(x,Noted.Done); });
    }
    // Lets the file go, once whatever is under way has come to its end. Does not wait for
    // that. If nothing is under way the file is closed here, as fast as Windows does it.
    // What is under way does not become final any more. "Released" says when another object
    // can take the file.
    public Task Released => released.Task;
    public void Dispose() {
        lock (gate) { shut=true; lost=true; }
        Release();
    }

    static Task<Noted> Refused() => Task.FromResult(Noted.Refused);
    Task<Noted> Go(int limit,Func<bool> may,Action<Turn> work) {
        Turn turn;
        lock (gate) {
            if (shut || lost || under!=null || !may()) return Refused();
            under=turn=new Turn(clock()+limit,false);
            busy++;
        }
        return Run(turn,work);
    }
    Task<Noted> Run(Turn turn,Action<Turn> work) {
        try { shelf.Begin(()=>Carry(turn,work)); }
        catch (Exception) { Close(turn,Noted.Unknown); Leave(); }
        _=Expire(turn);
        return turn.End.Task;
    }
    // What comes back without an answer, or throws, is unknown.
    void Carry(Turn turn,Action<Turn> work) {
        lock (desk) {
            try { work(turn); } catch (Exception) { }
            Close(turn,Noted.Unknown);
        }
        Leave();
    }
    void Leave() {
        lock (gate) busy--;
        Release();
    }
    void Release() {
        lock (gate) if (!shut || busy!=0) return;
        lock (desk) {
            try { file?.Dispose(); } catch (Exception) { }
            file=null;
        }
        released.TrySetResult();
    }
    // Only sees to it that somebody hears of the limit. Close() judges by the clock.
    async Task Expire(Turn turn) {
        for (long rest;(rest=turn.Until-clock())>0 && !turn.End.Task.IsCompleted;)
            await Task.WhenAny(turn.End.Task,Task.Delay((int)rest)).ConfigureAwait(false);
        Close(turn,Noted.Unknown);
    }
    // The one place where a step becomes final. Done only if everything still holds, and
    // the clock, read last, is before the limit.
    Noted Close(Turn turn,Noted said,Func<bool>? holds=null,Action? then=null) {
        lock (gate) {
            if (turn.Closed) return Noted.Unknown;
            if (said==Noted.Done && !((turn.Against || !lost) && (holds==null || holds()) && clock()<turn.Until)) said=Noted.Unknown;
            turn.Closed=true;
            if (under==turn) under=null;
            if (said==Noted.Unknown) lost=true;
            if (said==Noted.Done) then?.Invoke();
            turn.End.SetResult(said);
            return said;
        }
    }
    // Asked right before something is written, and in front of each part of a mark that
    // completes: in one step, the clock last.
    bool Still(Turn turn,Func<bool> holds) { lock (gate) return !turn.Closed && !lost && holds() && clock()<turn.Until; }
    bool Starts(Turn turn,Cage cage,Func<bool> trusted) {
        lock (gate) {
            bool may=Still(turn,()=>Runs(cage,trusted));
            tried|=may;
            return may;
        }
    }
    static bool Runs(Cage cage,Func<bool> trusted) => cage.Process!=null && cage.Due==0 && !cage.Ended.IsCompleted && Says(trusted);
    static bool Says(Func<bool> question) { try { return question(); } catch (Exception) { return false; } }
    // Never waits for the end: the result is asked for only when it is there.
    static bool Proven(Entry entry) => entry.Cage.Ended.IsCompletedSuccessfully && entry.Cage.Ended.Result is {Verdict:Verdict.Cleared,Ran:true,Code:0,Felled:false} &&
        !entry.Cage.Disputed && Says(entry.Trusted);

    // From here on: at the desk.

    byte[]? Content() {
        try {
            if (file!=null) {
                var all=shelf.Load(file);
                lock (gate) full|=Full(all);
                return all;
            }
        } catch (Exception) { }
        lock (gate) lost=true;
        return null;
    }
    // In two parts. "may" is asked in front of each.
    bool Put(byte[] line,Func<bool>? may=null) {
        file!.Seek(0,SeekOrigin.End);
        int half=line.Length/2;
        foreach (byte[] part in new[]{line[..half],line[half..]}) {
            if (may!=null && !may()) return false;
            shelf.Write(file,part);
        }
        shelf.Sync(file);
        return true;
    }
    // Counts only when what is read back is exactly what was there before, and the line.
    bool Append(byte[] before,byte[] line,Func<bool>? may=null) {
        try { if (!Put(line,may)) return false; } catch (Exception) { return false; }
        return Content() is {} after && Same(after,[..before,..line]);
    }
    // What blocks, of a fixed form, behind whatever stands there. Nothing is read before it, and
    // no length is asked for. The first byte alone breaks the line that it comes to.
    bool Against() {
        byte[] line=Encoding.ASCII.GetBytes("!\nfail "+Guid.NewGuid().ToString("N")+"\n");
        try { if (file==null || !Put(line)) return false; } catch (Exception) { return false; }
        return Content() is {} after && after.AsSpan().EndsWith(line);
    }

    // Both lines that close, made before the first of them is written.
    sealed record Closing(byte[] Ready,byte[] Body,byte[] Last) { internal int Length => Body.Length+Last.Length; }
    static Closing Plan(byte[] before,string text,string more) {
        // Half a line is broken before it is closed.
        byte[] gap=before.Length==0 || before[^1]==(byte)'\n' ? [] : [(byte)'!',(byte)'\n'];
        byte[] ready=[..gap,..Seal("ready "+text+more,[..before,..gap])],body=[..before,..ready];
        return new(ready,body,Seal(text,body));
    }
    static bool Spend(string request) { lock (spent) return spent.Add(request); }
    // Anywhere in the record, also in half a line.
    static bool Has(byte[] all,string number) => all.AsSpan().IndexOf(Encoding.ASCII.GetBytes(number))>=0;
    static bool Full(byte[] all) => all.Length+37>Brim;
    static bool Number(string text) => text.Length==32 && text.All(char.IsAsciiHexDigitLower);
    static bool Digest(string text) => text.Length==64 && text.All(char.IsAsciiHexDigitUpper);
    static bool Theirs(string? mark) => mark!=null && (mark=="unread" || Digest(mark));
    // The whole offer in one number. The challenge itself is not written down.
    static string Request(Offer offer) => Mark(Encoding.UTF8.GetBytes(offer.Task+"/"+offer.Challenge+"/"+offer.Mark));
    static bool Same(byte[] left,byte[] right) => left.AsSpan().SequenceEqual(right);
    static string Mark(byte[] all) => Convert.ToHexString(SHA256.HashData(all));
    static byte[] Began(string run) => Encoding.ASCII.GetBytes("run "+run+"\n");
    static byte[] Seal(string kind,byte[] before) => Seal(kind,before.Length,SHA256.HashData(before));
    static byte[] Seal(string kind,int length,byte[] digest) => Encoding.ASCII.GetBytes(kind+" "+length+" "+Convert.ToHexString(digest)+"\n");
    // The number of a run, if this is the line of one, to the letter.
    static string? Opens(ReadOnlySpan<byte> line) {
        if (line.Length!=37) return null;
        string run=Encoding.ASCII.GetString(line.Slice(4,32));
        return Guid.TryParseExact(run,"N",out var id) && line.SequenceEqual(Began(id.ToString("N"))) ? run : null;
    }
    // The mark that a preparation allows directly behind it, or null if this is none.
    static string? Prepares(ReadOnlySpan<byte> line,string? run,int at,IncrementalHash sum) {
        if (line.Length>256 || !line.StartsWith("ready "u8)) return null;
        string[] part=Encoding.ASCII.GetString(line[..^1]).Split(' ');
        var (text,more)=part switch {
            ["ready","done",var name,var request,_,_] when name==run && Number(request)=>("done "+name+" "+request,""),
            ["ready","cleared",var request,var theirs,_,_] when Digest(request) && Theirs(theirs)=>("cleared "+request," "+theirs),
            _=>("","")
        };
        return text!="" && line.SequenceEqual(Seal("ready "+text+more,at,sum.GetCurrentHash())) ? text : null;
    }
    // Line by line from the first byte. A line that closes is made again and compared.
    internal static bool Settled(byte[] all) {
        using var sum=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        bool settled=true;
        string? run=null,ready=null;
        for (int at=0;at<all.Length;) {
            int end=all.AsSpan(at).IndexOf((byte)'\n');
            if (end<0) return false;
            var line=all.AsSpan(at,end+1);
            string? next=settled ? Opens(line) : null;
            string? then=Prepares(line,run,at,sum);
            settled=ready!=null && line.SequenceEqual(Seal(ready,at,sum.GetCurrentHash()));
            run=next;
            ready=then;
            sum.AppendData(line);
            at+=line.Length;
        }
        return settled;
    }
}
