"""Offline checks of the record of pending runs and of its cases. Reads the sources,
and runs models in Python, on real bytes: the reading of the record; one step at the
record with everything that can come between its calls; every write of every step cut off
behind every one of its bytes; one offer that is used again; and the room behind a run.

What the last two reach. Cut off: a clearing, a run, its end and a line that calls it into
question, behind a settled record, an open one, and one that lacks its last end of line,
for each kind of line. The disk keeps the first bytes of what it was given, in order.
Bytes that are kept out of order, or lost again later, are not in it. Used again: a
supervisor whose challenge stays good until it is shown, and every row of three attempts,
by the same object, a new one, or a new process. A new process that finds no number in the
record, since that was cut off, would take the offer again. That is not caught here and
is left out: an offer is made for one held process and never handed to another one.

It does not compile or execute C# or PowerShell, and proves nothing about Windows or a
real disk."""
from pathlib import Path
from itertools import product
import hashlib,random,re
root=Path(__file__).resolve().parent.parent
NAMES=('Link/Pending.cs','LinkTests/Pended.cs','LinkTests/pending.ps1','LinkTests/owned.ps1','LinkTests/Program.cs','ci.ps1')
files={name:(root/name).read_text(encoding='utf8') for name in NAMES}
COUNT=29
def body(text,start,stop): return text.split(start,1)[1].split(stop,1)[0]
def bare(text): return re.sub(r'//.*','',text)
def flat(text): return re.sub(r'\s+','',bare(text))
def ordered(text,*parts):
    at=-1
    for part in parts:
        at=text.find(part,at+1)
        assert at>=0,part

# The calls of each step in turn, by name and number.
SPOTS={'register':[('load',1),('write',1),('write',2),('sync',1),('load',2)]}
SPOTS['settle']=SPOTS['register']+[('write',3),('write',4),('sync',2),('load',3)]
SPOTS['clear']=SPOTS['theirs']=SPOTS['register']+[('present',1),('between',1),('load',3),('write',3),('write',4),('sync',2),('load',4)]

def rules(f):
    raw,cases,runner,other,program,driver=(f[name] for name in NAMES)
    code=bare(raw)
    shelf,record=code.split('public sealed class Pending : IDisposable {')
    # The disk: one writer, no link followed, everything written through, and one place for each call.
    assert 'CreateFileW(path,0xC0000000,1,0,4,0x80200080,0);' in shelf and 'if (handle.IsInvalid || (File.GetAttributes(handle) & (FileAttributes.Directory|FileAttributes.ReparsePoint))!=0) throw new IOException();' in shelf
    ordered(shelf,'if (size>Pending.Most) throw new IOException();','new byte[(int)size]','file.ReadExactly(all);')
    # Only ever added to: nothing in the file is made shorter, moved or written over.
    assert 'file.Flush(true);' in shelf and not re.search(r'SetLength|File\.(?!GetAttributes)|Directory\.|Delete|\.Move|\.Replace|Truncate',shelf) and shelf.count('.Position=')==1
    assert not re.search(r'File\.|Directory\.|FileStream\(|SetLength|Console|Process\b(?!!=null)|Knock\.(?!LimitMs)',record)
    assert re.findall(r'shelf\.(\w+)\(',record)==['Hold','Begin','Load','Write','Sync'] and record.count('file!.Seek(0,SeekOrigin.End);')==1 and '.Position' not in record and 'internal const int Most=1024*1024,Brim=Most-2048;' in record
    assert 'const int DiskMs=5000,ClearMs=DiskMs+Knock.LimitMs+500;' in record
    ordered(body(record,'internal Pending(string folder,Shelf shelf,Func<long> clock) {','public bool Blocked'),'if (!Path.IsPathFullyQualified(folder)) throw new ArgumentException(','path=Path.Combine(folder,Name);')
    # The one place where a step becomes final: once, inside the gate, the clock last.
    assert flat(body(record,'Noted Close(Turn turn,Noted said,Func<bool>? holds=null,Action? then=null) {','bool Still('))==flat('''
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
    }''')
    assert record.count('.End.SetResult(')==1 and record.count('Closed=true')==1 and record.count('under=null')==1
    # Latched for good, and known without the disk.
    assert not re.search(r'\b(?:lost|shut|used|tried|full)=false',record) and re.findall(r'\balarmed=(?!=)(\w+)',record)==['open','true','true','false'] and record.count('alarmed|=foreign')==1
    assert 'return !held || alarmed || lost || full || shut || mine!=null || under!=null;' in record
    # What a step looks like. Each asks everything before the first byte, and hands its last question to Close().
    assert flat(body(record,'public Task<Noted> Register(','public Task<Noted> Settle('))==flat('''Guid run,Word theirs,Cage cage,Func<bool> trusted) {
        if (run==Guid.Empty || theirs!=Word.Paused) return Refused();
        string name=run.ToString("N");
        return Go(DiskMs,()=>held && !alarmed && mine==null,turn=>{
            var before=Content();
            if (before==null || !Settled(before)) { lock (gate) alarmed=true; Close(turn,Noted.Refused); return; }
            byte[] line=Began(name);
            if (Full(before) || Has(before,name) || !Starts(turn,cage,trusted)) { Close(turn,Noted.Refused); return; }
            if (Append(before,line)) Close(turn,Noted.Done,()=>Runs(cage,trusted),()=>mine=new Entry(name,[..before,..line],cage,trusted));
        });
    }''')
    # The preparation, then the mark, and in front of each part of that one the last look. No room for both: neither.
    assert flat(body(record,'public Task<Noted> Settle(','public Task<Noted> Clear('))==flat('''Guid run) {
        string name=run.ToString("N");
        return Go(DiskMs,()=>mine?.Run==name,turn=>{
            Entry entry;
            lock (gate) entry=mine!;
            bool Holds() => Proven(entry);
            if (!Proven(entry)) { Close(turn,Noted.Refused); return; }
            var now=Content();
            if (now!=null && !Same(now,entry.Body)) return;
            if (now==null) { Close(turn,Noted.Refused); return; }
            var plan=Plan(now,"done "+name+" "+Guid.NewGuid().ToString("N"),"");
            if (plan.Length>Most || !Still(turn,Holds)) { Close(turn,Noted.Refused); return; }
            if (!Append(now,plan.Ready) || !Append(plan.Body,plan.Last,()=>Still(turn,Holds))) return;
            Close(turn,Noted.Done,Holds,()=>mine=null);
        });
    }''')
    assert flat(body(record,'public Task<Noted> Clear(','public Task<Noted> Denounce('))==flat('''string? seen,Offer offer,Func<Offer,Task<Reply>> present,Func<bool> gone) {
        if (seen==null || !Digest(seen) || offer is not {Act:Act.Clear} || !Theirs(offer.Mark)) return Refused();
        return Go(ClearMs,()=>held && mine==null,turn=>{
            bool Holds() => Says(gone);
            var before=Content();
            if (before==null || Mark(before)!=seen) { Close(turn,Noted.Refused); return; }
            string request=Request(offer);
            var plan=Plan(before,"cleared "+request," "+offer.Mark);
            if (plan.Length>Most || Has(before,request) || !Still(turn,Holds) || !Spend(request)) { Close(turn,Noted.Refused); return; }
            lock (gate) alarmed=true;
            if (!Append(before,plan.Ready)) return;
            if (!Still(turn,Holds)) return;
            var word=Word.Unknown;
            var asked=present(offer);
            if (asked.Wait((int)Math.Clamp(turn.Until-clock(),1,ClearMs))) word=asked.Result.Word;
            if (word is Word.Unknown or Word.Dropped) return;
            if (word!=Word.Cleared) { Close(turn,Noted.Refused); return; }
            var now=Content();
            if (now==null || !Same(now,plan.Body) || !Append(now,plan.Last,()=>Still(turn,Holds))) return;
            Close(turn,Noted.Done,Holds,()=>alarmed=false);
        });
    }''')
    assert flat(body(record,'public Task<Noted> Denounce(','public Task Released'))==flat(''') {
        Turn turn;
        lock (gate) {
            lost=true;
            if (against!=null) return against.End.Task;
            if (shut || !tried) return Refused();
            against=turn=new Turn(clock()+DiskMs,true);
            busy++;
        }
        return Run(turn,x=>{ if (Against()) Close(x,Noted.Done); });
    }''')
    # Its line: one fixed form, nothing read or asked before it, and no limit. A failure is no answer.
    assert flat(body(record,'bool Against() {','sealed record Closing('))==flat('''
        byte[] line=Encoding.ASCII.GetBytes("!\\nfail "+Guid.NewGuid().ToString("N")+"\\n");
        try { if (file==null || !Put(line)) return false; } catch (Exception) { return false; }
        return Content() is {} after && after.AsSpan().EndsWith(line);
    }''')
    assert record.count('Against()')==2 and record.count('fail ')==1
    # One at a time, and a step that comes back without an answer is unknown.
    ordered(body(record,'Task<Noted> Go(','Task<Noted> Run('),'lock (gate) {','if (shut || lost || under!=null || !may()) return Refused();','under=turn=new Turn(clock()+limit,false);','busy++;')
    assert flat(body(record,'void Carry(Turn turn,Action<Turn> work) {','void Leave()'))==flat('lock (desk) { try { work(turn); } catch (Exception) { } Close(turn,Noted.Unknown); } Leave(); }')
    ordered(body(record,'Task<Noted> Run(','void Carry('),'shelf.Begin(()=>Carry(turn,work));','catch (Exception) { Close(turn,Noted.Unknown); Leave(); }','_=Expire(turn);')
    ordered(body(record,'async Task Expire(','Noted Close('),'(rest=turn.Until-clock())>0 && !turn.End.Task.IsCompleted;','Task.Delay((int)rest)','Close(turn,Noted.Unknown);')
    ordered(body(record,'void Release() {','async Task Expire('),'lock (gate) if (!shut || busy!=0) return;','lock (desk) {','file?.Dispose();','released.TrySetResult();')
    assert record.count('lock (desk)')==2 and record.count('busy--')==1 and record.count('busy++')==2
    # The questions. The end of a cage is never waited for.
    assert 'lock (gate) return !turn.Closed && !lost && holds() && clock()<turn.Until;' in record
    assert 'bool may=Still(turn,()=>Runs(cage,trusted));\n            tried|=may;' in record and 'Runs(Cage cage,Func<bool> trusted) => cage.Process!=null && cage.Due==0 && !cage.Ended.IsCompleted && Says(trusted);' in record
    assert flat('entry.Cage.Ended.IsCompletedSuccessfully && entry.Cage.Ended.Result is {Verdict:Verdict.Cleared,Ran:true,Code:0,Felled:false} && !entry.Cage.Disputed && Says(entry.Trusted);') in flat(record)
    assert 'try { return question(); } catch (Exception) { return false; }' in record
    # What was read back has to be the whole of it. Each part is asked about by itself.
    assert flat(body(record,'bool Append(byte[] before,','bool Against('))==flat('''byte[] line,Func<bool>? may=null) {
        try { if (!Put(line,may)) return false; } catch (Exception) { return false; }
        return Content() is {} after && Same(after,[..before,..line]);
    }''')
    assert flat(body(record,'bool Put(','bool Append('))==flat('''byte[] line,Func<bool>? may=null) {
        file!.Seek(0,SeekOrigin.End);
        int half=line.Length/2;
        foreach (byte[] part in new[]{line[..half],line[half..]}) {
            if (may!=null && !may()) return false;
            shelf.Write(file,part);
        }
        shelf.Sync(file);
        return true;
    }''')
    ordered(body(record,'byte[]? Content() {','bool Put('),'var all=shelf.Load(file);','lock (gate) full|=Full(all);','return all;','lock (gate) lost=true;','return null;')
    # Both lines are made before the first is written, and the room is that of both.
    assert flat(body(record,'static Closing Plan(','static bool Full('))==flat('''byte[] before,string text,string more) {
        byte[] gap=before.Length==0 || before[^1]==(byte)'\\n' ? [] : [(byte)'!',(byte)'\\n'];
        byte[] ready=[..gap,..Seal("ready "+text+more,[..before,..gap])],body=[..before,..ready];
        return new(ready,body,Seal(text,body));
    }
    static bool Spend(string request) { lock (spent) return spent.Add(request); }
    static bool Has(byte[] all,string number) => all.AsSpan().IndexOf(Encoding.ASCII.GetBytes(number))>=0;''')
    # A number is used up for the whole process and never given back.
    assert 'static readonly HashSet<string> spent=[];' in record and record.count('spent')==3 and record.count('Spend(')==2
    ordered(body(record,'sealed record Closing(','static bool Full('),'Length => Body.Length+Last.Length;','Seal("ready "+text+more,[..before,..gap])','body=[..before,..ready]','return new(ready,body,Seal(text,body));')
    assert 'Full(byte[] all) => all.Length+37>Brim;' in record and record.count('Brim')==2 and record.count('>Most')==2
    assert 'text.Length==32 && text.All(char.IsAsciiHexDigitLower)' in record and 'text.Length==64 && text.All(char.IsAsciiHexDigitUpper)' in record and 'mark!=null && (mark=="unread" || Digest(mark))' in record and 'offer.Task+"/"+offer.Challenge+"/"+offer.Mark' in record
    read=flat(body(record,'internal static bool Settled(byte[] all) {','\n    }'))
    for part in ('if (end<0) return false;','next=settled ? Opens(line) : null;','then=Prepares(line,run,at,sum);','settled=ready!=null && line.SequenceEqual(Seal(ready,at,sum.GetCurrentHash()));','run=next;ready=then;sum.AppendData(line);','return settled;'): assert flat(part) in read,part
    ready=flat(body(record,'static string? Prepares(','internal static bool Settled('))
    for part in ('if (line.Length>256 || !line.StartsWith("ready "u8)) return null;','["ready","done",var name,var request,_,_] when name==run && Number(request)=>("done "+name+" "+request,"")','["ready","cleared",var request,var theirs,_,_] when Digest(request) && Theirs(theirs)=>("cleared "+request," "+theirs)','return text!="" && line.SequenceEqual(Seal("ready "+text+more,at,sum.GetCurrentHash())) ? text : null;'): assert flat(part) in ready,part
    assert 'if (line.Length!=37) return null;' in record and 'line.SequenceEqual(Began(id.ToString("N"))) ? run : null;' in record

    # The cases: each once and in order, and in each what makes it one.
    listed=re.findall(r'Of\("(\w+)","([a-z0-9-]+)"',cases)
    assert [x for x,_ in listed]==[str(i) for i in range(1,COUNT+1)] and len({y for _,y in listed})==COUNT
    def case(name): return cases.split('"'+name+'",()=>{',1)[1].split('\n        })',1)[0]
    for name,parts in {
        'registered-and-settled':('Same(On(folder),begun) && pending.Blocked','Settle(life.Run))==Noted.Refused','Settle(life.Run))==Noted.Done && !pending.Blocked','known=Finished(begun,run,request);','Same(On(folder),known)'),
        'step-throws':('foreach (string kind in kinds)','in Steps(kind)','throw new IOException()','said==(first ? Noted.Refused : Noted.Unknown)','Shut(pending,bench,life);','Alarmed(folder)==Left(kind,name,turn) && Same(On(folder),before)==none'),
        'read-back-differs':("[..x,(byte)'\\n']",'x[..^1]','(byte)(x[^2]^1)','Range(2,Back(kind)-1)','++reads==turn','==Noted.Unknown && reads==turn','Alarmed(folder)==(kind=="register" || turn!=Back(kind))'),
        'disk-does-not-answer':('free.WaitOne(60000)','long at=Environment.TickCount64;','Check(there.WaitOne(5000));','first.Set(); free.WaitOne(60000);','Check(first.WaitOne(5000));','second.Set(); free.WaitOne(60000);','Check(second.WaitOne(5000));','third.Set(); free.WaitOne(60000);','again.Blocked && third.WaitOne(5000)','==Noted.Unknown && Environment.TickCount64-one.At>=limit-50','Shut(one.Pending,one.Bench,one.Life);','!one.Pending.Released.IsCompleted','Got(looked) is {Open:true,Mark:null} && looking.Blocked','Got(denounced)==Noted.Unknown && again.Blocked','!Alarmed(place) && Alarmed(spot)','Alarmed(one.Folder)==!(none || whole)'),
        'held-by-another':('Part("hold"','Take())==Noted.Refused','Stays(()=>File.Delete(place))','Stays(()=>File.Move(copy,place,true))'),
        'killed-at-each-step':('child.ExitCode==-1','Until(()=>Life.Gone(lives),5000)','Check(Alarmed(folder)==open);','Recovers(folder,new Theirs {Alarm=name=="present"});','Part("live",known+".in",known)','there.WaitOne(15000) && !Life.Gone(known) && !alone.HasExited'),
        'two-at-once':('Range(0,8)','said.Count(x=>x==Noted.Done)==1 && said.Count(x=>x==Noted.Refused)==7','one1.ExitCode+one2.ExitCode==1'),
        'two-steps-at-once':('Shut(pending,bench,life);','Got(step)==Noted.Done'),
        'only-this-record':('Recovers(Folder(Open()));',),
        'only-the-supervisor':('Recovers(Folder(Whole()),new Theirs {Alarm=true});','knock.Present','{Open(),Whole()}','fails ? Noted.Unknown : Noted.Done','bench.Writes==(fails ? 2 : 4)','fails ? Meant(before,offer) : Wiped(before,offer)','if (fails) Stuck(folder,offer,life);'),
        'damaged':('Recovers(Folder(bad));',),'cut-short':('Recovers(Folder(open[..^20]));','half[..^1]'),
        'full':('{Open:false,Full:true}','Noted.Refused && quiet.Writes==0 && Same(On(folder),before)','new[]{0,1}','Pending.Brim-37+more','more==0 ? Pending.Brim : before.Length','new byte[Pending.Most+1]','writes==fits+1','Recovers(place);'),
        'called-into-question':('denounced=pending.Denounce(); at=pending.Blocked;','again.Blocked && !said.IsCompleted && ReferenceEquals(said,again.Denounce())','Recovers(place);','Got(blind.Denounce())==Noted.Unknown && blind.Blocked','Check(Alarmed(spot));','Got(weak.Denounce())==Noted.Unknown && weak.Blocked','Same(On(site),stood) && !Alarmed(site)','still.Writes==0'),
        'evidence-goes-away':('new[]{0,1,2}','{"disputed","untrusted"}','written ? Noted.Unknown : Noted.Refused','Alarmed(folder) && !Marked(folder,before)','new[]{1,2,3,4}','Alarmed(folder)==(turn!=4)','Stuck(folder,offer,life);','Verdict.Unclean','theirs.Shown==0'),
        'limit-to-the-millisecond':('new[]{1,0}','[Back(kind)-1,Back(kind)]','back.WaitOne(4000);','1000+Limit(kind)-early','early==1 ? Noted.Done : Noted.Unknown','Alarmed(folder)==!whole && Marked(folder,before)==whole','theirs.Shown==0'),
        'shown-again':('Enter(pending,next))==Noted.Refused','Settle(next.Run))==Noted.Refused','next.Cage,()=>true))==Noted.Refused','life.Cage,()=>true))==Noted.Refused','theirs.Shown==1 && last.Writes==writes','theirs.Shown==1 && last.Writes==writes && Same(On(alarm),clean) && !third.Blocked','theirs.Shown==3 && last.Writes==writes+2 && Same(On(alarm),Meant(clean,offer)) && third.Blocked','Stuck(alarm,offer,fresh);','Got(Enter(other,next))==Noted.Refused && none.Writes==0'),
        'not-allowed-at-all':('Guid.Empty','(Word)(-1)','{1,-1,2,int.MaxValue}','mark.ToLowerInvariant(),new string(','calls==0 && theirs.Shown==0','ArgumentException','!Directory.Exists(gone)'),
        'nobody-can-tell':('Enum.GetValues<Word>()','Same(then!,Meant(before,offer))','bench.Writes==(word==Word.Cleared ? 4 : 2)','if (word!=Word.Cleared) Stuck(folder,offer,life);','new TaskCompletionSource<Reply>().Task','()=>false,Noted.Refused','one.Bench.Writes==(none ? 0 : 2)'),
        'let-go-in-the-middle':('ElapsedMilliseconds<1000 && !pending.Released.IsCompleted','Got(step)==Noted.Unknown','Alarmed(folder)==(turn==1) && Marked(folder,before)==(turn==2)'),
        'read-to-the-letter':('at<=good.Length','ends.Contains(at)','bad[at]^=1;','!Pending.Settled(foreign)','!Pending.Settled(Behind(first,ready,mark))'),
        'theirs-cleared-and-nobody-told':('{"lost","unsent","again"}','bench.Writes==2','Same(On(folder),Meant(before,offer))','Stuck(folder,offer,life);','theirs.Change(true);','Recovers(folder,theirs);'),
        'last-look-fails':('{"settle","clear","theirs"}','{"untrusted","disputed","late","denounced","let-go"}','new[]{1,2}','bench.At("load",Back(kind)-1,go); else bench.At("write",3,go);','==Noted.Unknown && pending.Blocked','!Marked(folder,before) && Alarmed(folder)'),
        'behind-the-last-look':('{"settle","clear","theirs"}','bench.At("write",4,','{false,true}','==Noted.Unknown && pending.Blocked','Marked(folder,before)==!torn && Alarmed(folder)==torn'),
        'registered-in-doubt':('{"stopped","over","untrusted","let-go"}','bench.At("load",2,','==Noted.Unknown && pending.Blocked','&& Alarmed(folder)','Recovers(folder);'),
        'room-that-is-left':('Pending.Brim-37','On(folder).Length==Pending.Brim+Ended','Check(tries==8 && On(folder).Length==Pending.Brim+tries*Prepared && ','Check(tries==8 && On(folder).Length==Pending.Brim+Gap+tries*Prepared);','Same(On(folder),rest)','Pending.Most-Cleared+more+1-gap','new[]{0,Gap}','gap==0 ? start[1..] : start[..^1]','On(folder).Length==Pending.Brim+Gap+tries*Prepared','bench.Writes==0 && Same(On(folder),before)'),
        'what-the-supervisor-asks-for':('{"in-time","late","version","task","mark","shown"}','Theirs.GoodMs-1','Theirs.GoodMs;','good ? Noted.Done : Noted.Refused','Stuck(folder,offer,life);','Recovers(folder,theirs);'),
        'one-byte-and-no-more':('[true,true,false,false,false,false]','new[]{all.Length-1,(last+all.Length)/2,last+1}','for (int at=1;at<=line.Length;at++) Check(!Pending.Settled([..tail,..line[..at]]));','{(1,_=>1),(1,x=>x/2),(2,_=>1),(2,x=>x-1),(3,_=>1),(3,x=>x/2),(4,_=>1),(4,x=>x-1)}','==Noted.Unknown && pending.Blocked && bench.Writes==turn','Same(now,Wiped(tail,offer)[..now.Length]) && Alarmed(folder)','{"register","settle"}','new[]{1,2} : [1,2,3,4]','On(folder).Length>length && Alarmed(folder)','bench.Own!.SetLength(stood.Length-1);','{(0,x=>x),(1,_=>1),(1,x=>x/2),(2,_=>1),(2,x=>x-1)}',"[..stood[..^1],(byte)'!']) && Alarmed(folder)"),
        'an-offer-is-good-once':('new Reply(Word.Unsent)','new Offer(offer.Act,offer.Task,offer.Blocked,offer.Challenge,offer.Mark)','theirs.Shown==0 && theirs.Alarm && pending.Blocked && bench.Writes==2 && Same(On(folder),stands)','theirs.Shown==0 && theirs.Alarm && next.Blocked && shelf.Writes==0 && Same(On(folder),stands)','Stuck(folder,offer,life);','Recovers(folder,theirs);','Stuck(written,offer,life);','new[]{0,1}','theirs.Shown==shown && quiet.Writes==0 && Same(On(bare),left)','theirs.Ask(),theirs.Present,()=>true))==Noted.Done')}.items():
        for part in parts: assert part in case(name),(name,part)
    # The hand is moved only once the call is back, both times.
    assert case('limit-to-the-millisecond').count('came=back.WaitOne(4000); Interlocked.Exchange(')==2 and case('limit-to-the-millisecond').count('Check(came);')==2 and case('limit-to-the-millisecond').count('back.Set();')==2
    # What each process that dies leaves, position by position: against the calls of a step, one by one.
    table=re.findall(r'\("(\w+)","(\w+)",(\d),(true|false)\)',case('killed-at-each-step').split('kind,name,turn,open) in new[]{',1)[1].split('}) {',1)[0])
    want=[]
    for kind in ('register','settle','clear','theirs'):
        calls=[x for x in SPOTS[kind] if x!=('load',1)]+[('end',1)]
        last=calls.index(('write',4)) if kind!='register' else len(calls)
        want+=[(kind,name,str(turn),'false' if i>last or i==0 and kind in ('register','theirs') else 'true') for i,(name,turn) in enumerate(calls)]
    assert table==want,(table,want)
    ordered(body(cases,'static void Recovers(','static void Stuck('),'!seen.Open || Got(Enter(pending,life),line)==Noted.Refused','Enter(pending,life,theirs.Look),line)==Noted.Refused && bench.Writes==0 && Same(On(folder),before)','==Noted.Done && theirs.Shown==shown+1 && !theirs.Alarm && !pending.Blocked','==Noted.Done && pending.Blocked','pending.Settle(life.Run),line)==Noted.Done && !pending.Blocked','!Alarmed(folder,line)')
    ordered(body(cases,'static void Stuck(','static void Shut('),'life.Trusted && life.Cage.Due==0 && seen.Open && pending.Blocked && Got(Enter(pending,life),line)==Noted.Refused && bench.Writes==0 && Same(On(folder),before)','var theirs=Theirs.Holding(old);','old,theirs.Present,()=>true),line)==Noted.Refused && theirs.Shown==0 && pending.Blocked && bench.Writes==0 && Same(On(folder),before)','Check(theirs.Present(old).Result.Word==Word.Cleared,line);','Check(Alarmed(folder,line),line);')
    # The stand-in: used up by being shown, and then the four questions.
    ordered(body(cases,'internal Task<Reply> Present(Offer offer) {','return Task.FromResult'),'Shown++;','held=null;','good==null ||','offer.Challenge!=good.Challenge || offer.Task!=good.Task || offer.Mark!=good.Mark || Now>=until) word=Word.Void;','else if (Version!=good.Mark) word=Word.Blocked;','else if (Alarm) Change(false);')
    assert 'Holding(Offer offer) => new() {Alarm=true,Version=offer.Mark,held=offer,until=GoodMs};' in cases
    assert 'if (!HasExited) { Kill(true); if (!WaitForExit(5000)) Interlocked.Increment(ref Stayed); }' in cases and 'if (Interlocked.Exchange(ref Child.Stayed,0)!=0 && result=="OK") result="FAIL ' in cases
    assert 'Prepared=217,Cleared=Prepared+146,Ended=150+144,Gap=2;' in cases
    # The one that lives in the cage has the signal open before it says so. And a disk that takes a part.
    ordered(body(cases,'case ["live",var ready,var name]: {','}'),'using var go=Program.Signal(name);','Program.Signal(ready).Set();','return go.WaitOne(40000) ? 0 : 9;')
    assert 'Peer.Start(Cage,"--pend live "+name+".in "+name);' in cases
    ordered(body(cases,'internal override void Write(FileStream file,byte[] part) {','internal override void Sync('),'Interlocked.Increment(ref Writes);','Before("write");','Interlocked.Increment(ref torn)!=tearing) { base.Write(file,part); return; }','base.Write(file,part[..takes(part.Length)]);','throw new IOException();')
    steps=body(cases,'static (string Name,int Turn)[] Steps(string kind) => kind switch {','};')
    for kind in ('register','settle'): assert flat('"'+kind+'"=>[("begin",1),'+','.join('("%s",%d)'%x for x in SPOTS[kind])+']') in flat(steps)
    assert flat('_=>[("begin",1),'+','.join('("%s",%d)'%x for x in SPOTS['clear'] if x[0] not in ('present','between'))+']') in flat(steps)
    assert flat('bool whole=kind!="register" && (name=="sync" && turn==2 || name=="load" && turn==Back(kind)); return !whole && !(none && kind!="settle" && kind!="clear");') in flat(cases)
    # Only in the folder of the run, and never the ledger of the user.
    assert cases.count('AppContext.BaseDirectory')==1 and 'Path.Combine(AppContext.BaseDirectory,"Scratch",Fresh())' in cases and not re.search(r'LocalApplicationData|GetTempPath|\bBook\b|\bHeld\b|supervisor\.ledger',cases)
    assert 'return failed==0 ? 0 : 1;' in cases and '$"PASS {all.Length} pending cases"' in cases and 'if (result!="OK") failed++;' in cases and '.Message' not in cases+runner and 'Skip' not in cases and not re.search(r'catch *\{ *\}',cases)
    assert bare(program).count('Pended.')==2
    # The runner: the launcher of owned.ps1, the same user, every gate once, one end that throws.
    launcher=lambda text:body(text,"Add-Type -TypeDefinition @'","\n'@")
    assert launcher(runner)==launcher(other).replace('OwnedRun','PendingRun')
    assert f'$cases.Count -ne {COUNT} -or' in runner and '$limit=300000\n' in runner and '$most=65536\n' in runner and "'Remove-Item'" not in runner
    for gate in ("    if ($Result.Late -or $Result.Milliseconds -gt $Limit) { '","    if ($Result.Code -ne 0) { '","    if ($Result.Left -ne 0) { '","    if ($Result.Unread) { '","    if ($Result.OutputCut -or $Result.ErrorCut) { '","    if ($Result.ErrorBytes -ne 0) { '",
                 "$lines.Count -ne $Cases.Count+2","$lines[-1] -cne ''","$lines[-2] -cne \"PASS $($Cases.Count) pending cases\"","($passed -join '|') -cne ($Cases -join '|')","$wrong+='launcher stopped'","elseif ($line -cne '') { $withheld++ }",
                 "if ($withheld -ne 0) { $wrong+='unexpected output' }","$wrong+=@(Get-Wrong $result $limit $cases)","if ($admin) { throw 'Pending cases would run as administrator' }","if ($named -ne 0) { $wrong+='left processes by name' }","if ($found -cnotcontains $Reason) { throw","'--pending-test'"): assert runner.count(gate)==1,gate
    assert runner.count('Assert-Refused ')==8 and runner.rstrip().endswith("if ($wrong.Count -ne 0) { throw 'Pending cases did not pass' }")
    ordered(driver,'LinkTests/cage.ps1"','$pendingOK = $false','LinkTests/pending.ps1"','$pendingOK = $true','} catch { Write-Output "Pending cases FAILED" }','Write-Output "Pending pendingOK=$pendingOK"',"if (!$pendingOK) { throw 'Pending suite failure' }","'pack'")
    assert driver.count('LinkTests/pending.ps1')==1 and driver.count('$pendingOK = $')==2

# The record on real bytes, read as Settled() does, and by a second description of the
# same thing: a pattern over the lines, and only then the sums.
def began(run): return b'run '+run+b'\n'
def seal(kind,before): return kind+b' %d '%len(before)+hashlib.sha256(before).hexdigest().upper().encode()+b'\n'
MARK=b'B'*64
def ready(text,before,more=b''): return seal(b'ready '+text+more,before)
BREAK=b'!\n' # what goes behind half a line first
def closing(text,before,more=b'',gap=BREAK): # the preparation and the mark
    before=before if before[-1:] in (b'',b'\n') else before+gap
    one=ready(text,before,more)
    return before,one,seal(text,before+one)
def settled(data,flaw=''):
    ok,run,then,at=True,None,None,0
    while at<len(data):
        end=data.find(b'\n',at)
        if end<0: return flaw=='half-a-line' and ok
        line=data[at:end+1]
        found=re.fullmatch(rb'run ([0-9a-f]{32})\n',line)
        following=found[1] if found and (ok or flaw=='run-on-open') else None
        part=line[:-1].split(b' '); text=more=b''
        if len(part)==6 and part[:2]==[b'ready',b'done'] and part[2]==run and re.fullmatch(rb'[0-9a-f]{32}',part[3]): text=b' '.join(part[1:4])
        if len(part)==6 and part[:2]==[b'ready',b'cleared'] and re.fullmatch(rb'[0-9A-F]{64}',part[2]) and re.fullmatch(rb'unread|[0-9A-F]{64}',part[3]): text,more=b' '.join(part[1:3]),b' '+part[3]
        if text and line!=ready(text,data[:at],more): text=b''
        ok=then is not None and line==seal(then,data[:at]) or flaw=='ready-settles' and text!=b'' or flaw=='no-ready' and run is not None and line==seal(b'done '+run,data[:at])
        run=following; then=text or None; at=end+1
    return ok
def second(data):
    if data==b'': return True
    if data[-1:]!=b'\n': return False
    lines=data[:-1].split(b'\n'); at=[0]
    for line in lines: at.append(at[-1]+len(line)+1)
    def closed(i,shape,more): # this line and the next are a preparation and its mark
        one=re.fullmatch(rb'ready (%s)(%s) \d+ [0-9A-F]{64}'%(shape,more),lines[i])
        return i+1<len(lines) and one is not None and lines[i]+b'\n'==ready(one[1],data[:at[i]],one[2]) and lines[i+1]+b'\n'==seal(one[1],data[:at[i+1]])
    def cleared(i): return closed(i,rb'cleared [0-9A-F]{64}',rb' (?:unread|[0-9A-F]{64})')
    # Behind the last good clearing, or from the start: a run, its preparation and its mark, and nothing else.
    first=max([i+2 for i in range(len(lines)-1) if cleared(i)],default=0)
    rest=range(first,len(lines),3)
    return (len(lines)-first)%3==0 and all(re.fullmatch(rb'run [0-9a-f]{32}',lines[i]) and closed(i+1,rb'done '+lines[i][4:]+rb' [0-9a-f]{32}',rb'') for i in rest)
def reading(flaw=''):
    draw=random.Random(3); seen=set()
    for _ in range(6000):
        data=b''; last=b'0'*32
        for _ in range(draw.randrange(7)):
            kind=draw.choice('rrdddccxhupqo')
            number=b'%032x'%draw.getrandbits(128); big=b'%064X'%draw.getrandbits(256)
            if kind=='r': last=number; data+=began(last)
            if kind=='d': a,b,c=closing(b'done '+last+b' '+number,data); data=a+b+c
            if kind=='c': a,b,c=closing(b'cleared '+big,data,draw.choice([b' '+MARK,b' unread'])); data=a+b+c
            if kind=='x': data+=draw.choice([BREAK,b'\n'])+b'fail '+last+b'\n'
            if kind=='h': data+=began(last)[:20]
            if kind=='u': a,b,c=closing(b'done '+last+b' '+number,data); data=a+b+seal(b'done '+last+b' '+big[:32].lower(),a+b)
            if kind=='p': a,b,c=closing(b'cleared '+big,data,b' '+MARK); data=a+b
            if kind=='q': a,b,c=closing(b'done '+last+b' '+number,data); data=a+b+c[:-9]
            if kind=='o': data+=seal(b'done '+last,data)
        assert settled(data,flaw)==second(data),data
        seen.add(second(data))
    assert seen=={True,False}
reading()

# One step at the record, call by call, as Pending.cs takes it. "clear" begins with an alarm
# here, "theirs" with one that only the supervisor has. At one of the calls one thing
# happens: it throws, the process dies, the limit goes by, the run is called into question or
# the object let go, what the step rests on is gone, a reading is not what stands there, or the
# supervisor says no. "Dead": the disk takes and gives nothing any more behind that. Then the
# next reader is asked, and what stands there is held against what was true at the last look.
RUN,OLD,REQUEST=b'1'*32,b'2'*32,b'4'*32
CALLS={kind:[name for name,_ in spots if name!='between'] for kind,spots in SPOTS.items()}
class Died(Exception): pass
def pair(run,request,before):
    a,b,c=closing(b'done '+run+b' '+request,before)
    return a+b+c
def step(kind,at,event,dead,flaw='',disk=None,cut=None): # "cut": of which write how many bytes are taken
    good=pair(OLD,REQUEST,began(OLD))
    if disk is None: disk={'register':good,'settle':good+began(RUN),'clear':good+began(OLD[::-1].replace(b'2',b'5')),'theirs':good}[kind]
    start=disk
    s=dict(calls=0,writes=0,late=False,lost=False,holds=True,closed=False,said=None,gone=False,alarm=kind in ('clear','theirs'),sound=None)
    def call(name):
        # What was true when the look in front of the last part was over.
        if name=='write':
            s['writes']+=1
            if s['writes']==4: s['sound']=s['holds'] and not s['lost'] and not s['late'] and not s['alarm']
        s['calls']+=1
        if s['gone'] and name!='present': raise IOError
        if s['calls']!=at: return
        s['gone']=dead
        if event=='throws': raise IOError
        if event=='dies': raise Died
        if event=='late': s['late']=True; close('unknown') # and somebody has been told so already
        if event=='tardy': s['late']=True # nobody has noticed yet
        if event=='denounced': s['lost']=True
        if event=='evidence': s['holds']=False
    def held(): return (not s['lost'] or flaw=='no-latch') and (s['holds'] or flaw=='evidence-once') and (not s['late'] or flaw=='no-limit')
    def close(said):
        if s['closed']: return 'unknown'
        if said=='done' and not (held() or kind=='register' and flaw=='register-exempt' and not s['lost'] and not s['late']): said='unknown'
        s['closed']=True; s['said']=said
        if said=='unknown': s['lost']=True
        return said
    def load():
        try: call('load')
        except IOError: s['lost']=True; return None
        return disk+b'x' if event=='differs' and s['calls']==at else disk
    def look(): return (not s['closed'] or flaw=='no-limit') and held()
    def put(part):
        nonlocal disk
        call('write')
        if cut and s['writes']==cut[0]:
            s['size']=len(part); disk+=part[:cut[1]]
            raise IOError
        disk+=part
    def append(before,line,may=None):
        half=len(line)//2
        try:
            if may and flaw!='no-look' and not look(): return False
            put(line[:half])
            if may and flaw not in ('no-look','one-look') and not look(): return False
            put(line[half:])
            call('sync')
        except IOError: return False
        return load()==before+line or flaw=='no-read-back'
    def work():
        nonlocal disk
        before=load()
        if kind=='register':
            if before is None or not settled(before) or not look(): return close('refused')
            if append(before,began(RUN)): close('done')
            return
        if kind=='settle': text,more=b'done '+RUN+b' '+REQUEST,b''
        else: text,more=b'cleared '+b'A'*64,b' '+MARK
        if before is not None and before!=start: return close('unknown' if kind=='settle' else 'refused')
        if before is None or not look(): return close('refused')
        whole,one,last=closing(text,before,more,b'\n' if flaw=='only-an-end-of-line' else b'' if flaw=='nothing-first' else BREAK); one=whole[len(before):]+one
        def prepare(): return append(before,one)
        if flaw!='ask-first' and not prepare(): return
        if kind!='settle':
            if not look(): return
            try: call('present')
            except IOError: return
            if event=='says-no' and s['calls']==at: return close('refused')
            s['alarm']=False
            if flaw=='ask-first' and not prepare(): return
            if load()!=before+one: return
        if append(before+one,last,True): close('done')
    died=False
    try: work(); close('unknown')
    except Died: died=True
    s.update(written=disk!=start,after=settled(disk),before=settled(start),died=died,disk=disk)
    return s
def attempts(flaw=''):
    ends=set()
    for kind,calls in CALLS.items():
        final=len(calls)-2 # the call that writes the last part, from 1
        for at,event,dead in product(range(len(calls)+1),('throws','dies','late','tardy','denounced','evidence','differs','says-no'),(False,True)):
            s=step(kind,at,event,dead,flaw); where=(kind,at,event,dead)
            whole=s['after'] and s['written']
            if whole:
                # THE rule: a record that something was written to reads as settled only if all of it was true at the last look.
                assert s['sound'] and kind!='register',where
            # Theirs is gone and ours is not finished: whoever comes next is blocked. Whatever became of this process.
            if kind in ('clear','theirs') and not s['alarm']: assert s['written'] and s['after']==whole,where
            # The whole mark is there from its last part on, and never before.
            if s['died'] and at: assert whole==(kind!='register' and at>final),where
            if s['said']=='done':
                # Nothing had happened: that reading, or that word, does not belong to this call.
                assert at==0 or (event=='differs' and calls[at-1]!='load' or event=='says-no' and calls[at-1]!='present') and (not dead or at==len(calls)),where
                assert s['after']==(kind!='register') and not s['alarm'],where
            elif not s['died']:
                assert s['lost'] or s['said']=='refused',where
                # Refused: nothing that settles. Only a clear no of the supervisor leaves a preparation behind.
                if s['said']=='refused': assert not whole and (not s['written'] or event=='says-no'),where
            # The way back from all that is open: a whole new clearing, with a new offer.
            if not s['after']:
                again=step('clear',0,'',False,'',s['disk'])
                assert again['said']=='done' and again['after'],where
            ends.add((kind,s['said'],s['after']))
    for kind in ('settle','clear','theirs'): assert {(kind,'done',True),(kind,'unknown',True),(kind,'unknown',False),(kind,'refused',kind=='theirs')}<=ends,ends
    assert {('register','done',False),('register','unknown',False),('register','refused',True)}<=ends and ('register','unknown',True) in ends,ends
attempts()

# Every write of every step, and the disk keeps so many of its first bytes. Behind every kind
# of record, also one that lacks its last end of line.
def tails():
    good=pair(OLD,REQUEST,began(OLD)); a,b,c=closing(b'cleared '+b'C'*64,good,b' '+MARK)
    done=good+began(OLD[::-1].replace(b'2',b'5')); begun=done+ready(b'done '+done[-33:-1]+b' '+REQUEST,done)
    whole=[good,a+b+c,begun,a+b,good+BREAK+b'fail '+OLD+b'\n',done]
    assert [settled(x) for x in whole]==[True,True,False,False,False,False]
    for one in whole:
        last=one.rfind(b'\n',0,-1)+1
        yield from (one,one[:-1],one[:(last+len(one))//2],one[:last+1])
TAILS=list(tails())
cuts=0
def short(flaw=''):
    global cuts
    count=0
    for kind,starts in (('clear',TAILS),('theirs',[TAILS[0]]),('register',[TAILS[0],TAILS[4]]),('settle',[None])):
        for start in starts:
            if kind=='register' and not settled(start): continue
            for turn in range(1,3 if kind=='register' else 5):
                taken,size=0,1
                while taken<=size:
                    s=step(kind,0,'',False,flaw,start,(turn,taken)); size=s['size']; where=(kind,start,turn,taken)
                    whole=turn==4 and taken==size
                    assert s['said']=='unknown' and s['after']==(whole or s['before'] and not s['written']),where
                    taken+=1; count+=1
    # The line that calls a run into question. Nobody knows what stands there: it was read as whole, and has lost its end since.
    for start in TAILS:
        gap={'only-an-end-of-line':b'\n','read-before-deciding':b'\n' }.get(flaw,BREAK)
        line=(b'' if flaw=='nothing-first' else gap)+b'fail '+RUN+b'\n'
        for taken in range(1,len(line)+1):
            assert not settled(start+line[:taken]),(start,taken)
            count+=1
    cuts=count
short()
# What makes "!" good for it: no line that counts can have it, so none that has it can be made to count.
assert not re.search(rb'[^a-zA-F0-9 \n]',b''.join(x for x in TAILS if BREAK not in x))

# One offer again. The supervisor waits for it until it is shown, whatever this side has heard.
# Each attempt: by whom, how much of the preparation the disk takes, and what is said to it.
rows=0
def again(flaw=''):
    global rows
    count=0
    good=pair(OLD,REQUEST,began(OLD)); number=b'D'*64
    single=list(product(('same','object','process'),('none','byte','all'),('unsent','lost','no','yes')))
    for row in product(single,repeat=3):
        # Without the whole preparation nobody is asked, so one answer stands for all.
        if any(took!='all' and word!='unsent' for _,took,word in row): continue
        disk,spent,prepared,shown,cleared,known=good,set(),0,0,0,True
        for who,took,word in row:
            if who=='process':
                if prepared and number not in disk: known=False; break # see above: not reached
                spent=set()
            if number in disk and flaw!='record-not-asked' or number in spent and flaw!='process-not-asked': continue
            if flaw!='used-up-by-the-answer': spent.add(number)
            prepared+=1
            whole,one,last=closing(b'cleared '+number,disk,b' '+MARK); one=whole[len(disk):]+one
            disk+={'none':b'','byte':one[:1],'all':one}[took]
            if took!='all': continue
            if word!='unsent':
                spent.add(number)
                shown+=1
            if word=='yes' and shown==1: disk+=last; cleared+=1
        if not known: continue
        count+=1
        assert prepared==1 and shown<=1 and disk.count(b'\ncleared '+number)==cleared and settled(disk)==(cleared==1 or disk==good),row
        # A new one is taken, and settles it.
        a,b,c=closing(b'cleared '+b'E'*64,disk,b' '+MARK)
        assert b'E'*64 not in disk and settled(a+b+c),row
    rows=count
again()

# The room. Lengths of real lines, with the numbers of Pending.cs.
MOST,BRIM=1024*1024,1024*1024-2048
def room(flaw=''):
    for start in range(BRIM-37-40,BRIM-37+3):
        if start+37>(BRIM if flaw!='one-limit' else MOST): continue
        n=start+37; one=n+150; end=one+144
        assert end<=(MOST if flaw!='brim-for-all' else BRIM),(start,end)
    # Behind half a line it takes two bytes more, once: behind what was written then stands a whole line.
    for gap in (0,2 if flaw!='gap-each-time' else 217):
        n=BRIM; tries=0
        while n+(gap if tries==0 else 0)+217+146<=MOST: n+=217+(gap if tries==0 else 0); tries+=1
        assert tries==8 and n<=MOST
    assert 2+217+146==365 and 150+144==294 and MOST-BRIM-365==1683
    # The longest of each line, letter by letter.
    assert [len(x) for x in (began(RUN),ready(b'done '+RUN+b' '+REQUEST,b'x'*BRIM),seal(b'done '+RUN+b' '+REQUEST,b'x'*BRIM),ready(b'cleared '+b'A'*64,b'x'*BRIM,b' '+MARK),seal(b'cleared '+b'A'*64,b'x'*BRIM))]==[37,150,144,217,146]
room()
FLAWS=[(reading,x) for x in ('half-a-line','run-on-open','ready-settles','no-ready')]+[(attempts,x) for x in ('no-latch','evidence-once','no-limit','no-read-back','ask-first','register-exempt','no-look','one-look')]+[(room,'brim-for-all'),(room,'gap-each-time')]+[(short,x) for x in ('only-an-end-of-line','nothing-first','read-before-deciding')]+[(again,x) for x in ('record-not-asked','process-not-asked','used-up-by-the-answer')]
for run,flaw in FLAWS:
    try: run(flaw)
    except AssertionError: continue
    raise SystemExit('Flaw not caught: '+flaw)

# The three sources as they were reviewed, without comments and spaces. A digest judges
# nothing. When it no longer fits, read the source against the version before, and
# write the new one down by hand. The mutations below are told without it.
FROZEN={'Link/Pending.cs':'f3e5c3bef1482fbc03efe484a19fbde9b1b1a1e3d7d966ca61878ff17ace9d6f','LinkTests/Pended.cs':'36509ab5e3cee0a2367c1df7713a33546fa6ce9ec804254a00d0a52ed1d10ff1','LinkTests/pending.ps1':'50698eb7650e710f3a980ae260804188bd4a59576485e8097ea1c997494da288'}
def digest(name):
    text=files[name]
    return hashlib.sha256((re.sub(r'\s+',' ',re.sub(r'(?m)^\s*#.*$','',text)) if name.endswith('.ps1') else flat(text)).encode()).hexdigest()
rules(files)
changed={name:digest(name) for name in FROZEN if digest(name)!=FROZEN[name]}
assert not changed,changed
P,T,R,_,_,D=NAMES
MUTATIONS=[
    # The gate: in time, once, latched, and asked again at the end.
    (P,' && clock()<turn.Until)) said',')) said'),(P,'clock()<turn.Until)) said','clock()<=turn.Until)) said'),(P,'(turn.Against || !lost) && ',''),(P,' && (holds==null || holds())',''),(P,'            if (turn.Closed) return Noted.Unknown;\n',''),(P,'if (said==Noted.Unknown) lost=true;',''),
    (P,'Close(turn,Noted.Done,Holds,()=>mine=null)','Close(turn,Noted.Done,null,()=>mine=null)'),(P,'Close(turn,Noted.Done,Holds,()=>alarmed=false)','Close(turn,Noted.Done,null,()=>alarmed=false)'),(P,'Close(turn,Noted.Done,()=>Runs(cage,trusted),','Close(turn,Noted.Done,null,'),(P,'if (shut || lost || under!=null || !may())','if (shut || lost || !may())'),(P,'if (shut || lost || under!=null','if (shut || under!=null'),
    (P,'()=>held && !alarmed && mine==null','()=>held && mine==null'),(P,'()=>held && !alarmed && mine==null','()=>held && !alarmed'),(P,'()=>mine?.Run==name','()=>mine!=null'),(P,'()=>held && mine==null,turn','()=>held,turn'),
    # The last look: in front of each part, of everything, the clock last. And the preparation before that.
    (P,'!lost && holds() && clock()<turn.Until; }','!lost && clock()<turn.Until; }'),(P,'!lost && holds() && clock()<turn.Until; }','!lost && holds(); }'),(P,'!lost && holds() && clock()<turn.Until; }','!lost && clock()<turn.Until && holds(); }'),(P,'!turn.Closed && !lost && holds()','!turn.Closed && holds()'),(P,'return !turn.Closed && !lost && holds()','return !lost && holds()'),(P,'!lost && holds() && clock()<turn.Until; }','!lost && holds() && clock()<=turn.Until; }'),
    (P,'!Append(plan.Body,plan.Last,()=>Still(turn,Holds))) return;','!Append(plan.Body,plan.Last)) return;'),(P,'!Append(now,plan.Last,()=>Still(turn,Holds))) return;','!Append(now,plan.Last)) return;'),(P,'            if (may!=null && !may()) return false;\n',''),(P,'        foreach (byte[] part in','        if (may!=null && !may()) return false;\n        foreach (byte[] part in'),
    (P,'if (!Append(now,plan.Ready) || !Append(plan.Body','if (!Append(plan.Body'),(P,'            if (!Append(before,plan.Ready)) return;\n',''),(P,'            if (!Append(before,plan.Ready)) return;\n','            Append(before,plan.Ready);\n'),(P,'            if (!Still(turn,Holds)) return;\n',''),(P,'            lock (gate) alarmed=true;\n            if (!Append','            if (!Append'),
    # The room, for both lines at once and before the first.
    (P,'if (plan.Length>Most || !Still','if (!Still'),(P,'if (plan.Length>Most || !Still','if (plan.Body.Length>Most || !Still'),(P,'if (plan.Length>Most || Has','if (Has'),(P,'if (plan.Length>Most || Has','if (plan.Body.Length>Most || Has'),(P,'=> Body.Length+Last.Length;','=> Body.Length;'),(P,'all.Length+37>Brim','all.Length>Brim'),(P,'all.Length+37>Brim','all.Length+37>Most'),(P,'Brim=Most-2048','Brim=Most-256'),(P,'if (Full(before) || ','if ('),(P,'lock (gate) full|=Full(all);',''),(P,'alarmed || lost || full || shut','alarmed || lost || shut'),(P,'full|=Full(all)','full=Full(all)'),
    # Nothing that is not allowed reaches the disk or the supervisor.
    (P,'run==Guid.Empty || ',''),(P,' || theirs!=Word.Paused',''),(P,'theirs!=Word.Paused','theirs==Word.Blocked'),(P,' || offer is not {Act:Act.Clear}',''),(P,'!Digest(seen) || ',''),(P,' || !Theirs(offer.Mark)',''),(P,'if (!Path.IsPathFullyQualified(folder)) throw new ArgumentException("Not a full path");',''),
    # Shown again.
    (P,'Full(before) || Has(before,name) || ','Full(before) || '),(P,' || Mark(before)!=seen',''),(P,'Holds,()=>mine=null)','Holds,()=>{ })'),(P,'offer.Task+"/"+offer.Challenge+"/"+offer.Mark','offer.Task+"/"+offer.Mark'),
    # Used once, whether it was sent or not: by the record, by this process, and before the first byte.
    (P,' || Has(before,request)',''),(P,' || !Spend(request)',''),(P,' || !Still(turn,Holds) || !Spend(request))',' || !Spend(request) || !Still(turn,Holds))'),(P,'return spent.Add(request);','{ spent.Add(request); return true; }'),(P,'static readonly HashSet<string> spent','readonly HashSet<string> spent'),(P,'            if (!Append(before,plan.Ready)) return;\n','            if (!Append(before,plan.Ready)) { lock (spent) spent.Remove(request); return; }\n'),
    (P,'            if (word!=Word.Cleared) { Close','            if (word==Word.Unsent) lock (spent) spent.Remove(request);\n            if (word!=Word.Cleared) { Close'),
    # Half a line: broken first, both ways, and never by what somebody has read.
    (P,"? [] : [(byte)'!',(byte)'\\n'];","? [] : [(byte)'\\n'];"),(P,"? [] : [(byte)'!',(byte)'\\n'];","? [] : [];"),(P,"? [] : [(byte)'!',(byte)'\\n'];","? [] : [(byte)'\\n',(byte)'!',(byte)'\\n'];"),(P,'[..before,..gap])],body','before)],body'),(P,'"!\\nfail "','"\\nfail "'),(P,'"!\\nfail "','"\\n\\nfail "'),(P,'"!\\nfail "','"\\n!\\nfail "'),
    (P,'GetBytes("!\\nfail "','GetBytes((Content() is {Length:>0} all && all[^1]!=(byte)\'\\n\' ? "!" : "")+"\\nfail "'),
    # Evidence.
    (P,'Verdict:Verdict.Cleared,Ran:true,Code:0,Felled:false','Ran:true'),(P,'!entry.Cage.Disputed && ',''),(P,' && Says(entry.Trusted)',''),(P,'try { return question(); } catch (Exception) { return false; }','try { return question(); } catch (Exception) { return true; }'),
    (P,'cage.Due==0 && ',''),(P,'cage.Process!=null && ',''),(P,' && !cage.Ended.IsCompleted && Says(trusted)',' && Says(trusted)'),(P,'entry.Cage.Ended.IsCompletedSuccessfully && ',''),(P,'tried|=may;','tried=may;'),
    # The supervisor first, one word, and then the mark here.
    (P,'if (word is Word.Unknown or Word.Dropped) return;',''),(P,'if (word!=Word.Cleared) {','if (word is not (Word.Cleared or Word.Paused)) {'),(P,'            if (word!=Word.Cleared) { Close(turn,Noted.Refused); return; }\n',''),(P,'now==null || !Same(now,plan.Body) || ','now==null || '),
    # The disk.
    (P,'path,0xC0000000,1,0,4,','path,0xC0000000,3,0,4,'),(P,'path,0xC0000000,1,0,4,','path,0xC0000000,5,0,4,'),(P,'path,0xC0000000,1,0,4,','path,0xC0000000,1,0,2,'),(P,'0x80200080','0x80000080'),(P,'|FileAttributes.ReparsePoint',''),(P,'file.Flush(true)','file.Flush()'),(P,'if (size>Pending.Most) throw new IOException();',''),
    (P,'file.Write(part,0,part.Length);','{ file.SetLength(0); file.Write(part,0,part.Length); }'),(P,'SeekOrigin.End','SeekOrigin.Begin'),
    (P,'return Content() is {} after && Same(after,[..before,..line]);','return true;'),(P,'        shelf.Sync(file);\n',''),
    (P,'        lock (gate) lost=true;\n        return null;','        return null;'),(P,'lock (gate) if (!shut || busy!=0) return;','lock (gate) if (!shut) return;'),(P,'            Close(turn,Noted.Unknown);\n        }\n        Leave();','        }\n        Leave();'),(P,'        _=Expire(turn);\n',''),
    # The run called into question: at once, always, and without a look at the file.
    (P,'            lost=true;\n            if (against','            if (against'),(P,'if (shut || !tried) return','if (shut) return'),(P,'if (against!=null) return against.End.Task;',''),(P,'if (Against()) Close(x,Noted.Done);','Close(x,Noted.Done); Against();'),
    (P,'if (file==null || !Put(line)) return false;','if (file==null || Content()==null || !Put(line)) return false;'),(P,'if (file==null || !Put(line)) return false;','if (file==null || file.Length+line.Length>Most || !Put(line)) return false;'),(P,'"!\\nfail "','"fail "'),(P,'return Content() is {} after && after.AsSpan().EndsWith(line);','return true;'),
    # The reading.
    (P,'if (end<0) return false;','if (end<0) break;'),(P,'next=settled ? Opens(line) : null','next=Opens(line)'),(P,'settled=ready!=null && line.SequenceEqual(Seal(ready,at,sum.GetCurrentHash()));','settled=ready!=null;'),(P,'settled=ready!=null && ','settled=then!=null || ready!=null && '),(P,'            run=next;\n','            run??=next;\n'),(P,'            ready=then;\n','            ready??=then;\n'),(P,'name==run && Number(request)','Number(request)'),(P,'name==run && Number(request)','name==run'),(P,'Digest(request) && Theirs(theirs)','Digest(request)'),
    (P,'text!="" && line.SequenceEqual(Seal("ready "+text+more,at,sum.GetCurrentHash()))','text!=""'),(P,'line.SequenceEqual(Began(id.ToString("N"))) ? run','true ? run'),(P,'if (line.Length!=37) return null;',''),
    (P,'DiskMs=5000','DiskMs=50000'),(P,'return !held || alarmed || lost','return alarmed || lost'),(P,'()=>alarmed=false','()=>{ alarmed=false; lost=false; }'),
    # The cases and the runner.
    (T,'("register","end",1,true),',''),(T,'("clear","between",1,true),',''),(T,'("theirs","between",1,true)','("theirs","between",1,false)'),(T,'("settle","sync",2,false)','("settle","sync",2,true)'),(T,'("theirs","write",4,true),',''),(T,'                Cases.Until(()=>Life.Gone(lives),5000);\n',''),(T,'there.WaitOne(15000) && !Life.Gone(known) && ','there.WaitOne(15000) && '),(T,'                using var go=Program.Signal(name);\n                Program.Signal(ready).Set();\n','                Program.Signal(ready).Set();\n                using var go=Program.Signal(name);\n'),(T,'Kill(true); ',''),(T,'if (!WaitForExit(5000)) Interlocked.Increment(ref Stayed);','WaitForExit(5000);'),(T,' && result=="OK") result="FAIL type=Child',' && result=="") result="FAIL type=Child'),
    (T,'                Check(Got(denounced)==Noted.Unknown && again.Blocked);\n',''),(T,'Got(blind.Denounce())==Noted.Unknown && ',''),(T,'child.ExitCode==-1','child.HasExited'),(T,'Check(Alarmed(folder)==open);','Alarmed(folder);'),(T,'new[]{1,0}','new[]{1}'),(T,'("write",4),("sync",2),("load",4)]','("write",4),("load",4)]'),(T,'                Check(there.WaitOne(5000)); // it hangs','                // it hangs'),(T,'came=back.WaitOne(4000); ','came=true; '),(T,'                    Check(came); // if','                    // if'),(T,'            Check(first.WaitOne(5000));\n',''),(T,'            Check(second.WaitOne(5000));\n',''),(T,' && third.WaitOne(5000)',''),
    (T,' && bench.Writes==0 && Same(On(folder),before),line);\n        Check(Got(pending.Clear(',',line);\n        Check(Got(pending.Clear('),(T,'{"disputed","untrusted"}','{"untrusted"}'),(T,'{"lost","unsent","again"}','{"lost"}'),(T,'"late","denounced","let-go"}','"late","let-go"}'),(T,'{"in-time","late",','{"in-time",'),(T,'Marked(folder,before)==!torn && ',''),(T,'!Marked(folder,before) && Alarmed(folder));\n                    if (what','Alarmed(folder));\n                    if (what'),(T,'Check(tries==8 && ','Check('),(T,'offer.Task!=good.Task || ',''),(T,'        held=null;\n',''),(T,'theirs.Shown==0 && pending.Blocked && bench.Writes==0 && Same(On(folder),before),line);','theirs.Shown==0,line);'),(T,'Theirs.Holding(old)','new Theirs {Alarm=true}'),(T,'        Check(theirs.Present(old).Result.Word==Word.Cleared,line);\n',''),
    (T,'{(1,_=>1),(1,x=>x/2),(2,_=>1),(2,x=>x-1),(3,','{(1,x=>x/2),(2,_=>1),(2,x=>x-1),(3,'),(T,'{(0,x=>x),(1,_=>1),','{(0,x=>x),'),(T,'base.Write(file,part[..takes(part.Length)]);',''),(T,'                    bench.Own!.SetLength(stood.Length-1);\n',''),(T,'foreach (int bytes in new[]{0,1})','foreach (int bytes in new[]{1})'),(T,'                Stuck(written,offer,life);\n',''),(T,'foreach (int gap in new[]{0,Gap})','foreach (int gap in new[]{0})'),
    (T,'return failed==0 ? 0 : 1;','return 0;'),(T,'Of("17","shown-again"','Of("17","full"'),(T,'AppContext.BaseDirectory,"Scratch"','Path.GetTempPath(),"Scratch"'),(T,'(Word)(-1)','Word.Unknown'),
    (R,'-ne 29 -or','-lt 1 -or'),(R,'$limit=300000','$limit=900000'),(R,"        if ($admin) { throw 'Pending cases would run as administrator' }\n",''),(R,"    if ($Result.Left -ne 0) { 'left processes behind' }\n",''),(R,"elseif ($line -cne '') { $withheld++ }",''),(R,"if ($wrong.Count -ne 0) { throw 'Pending cases did not pass' }",''),(R,'adjust=0x80,luaToken=4','adjust=0x80,luaToken=0'),
    (D,"if (!$pendingOK) { throw 'Pending suite failure' }\n",''),(D,'$pendingOK = $false','$pendingOK = $true'),
]
missed=[]
for name,old,new in MUTATIONS:
    assert files[name].count(old)>=1,(name,old)
    try: rules(dict(files,**{name:files[name].replace(old,new,1)}))
    except (AssertionError,IndexError,ValueError): continue
    missed.append((name,old,new))
if missed: raise SystemExit('Not caught: '+'\n'.join(map(repr,missed)))
print(f'Pending audit passed: 6000 records read two ways, {2*8*sum(len(x)+1 for x in CALLS.values())} interrupted steps, {cuts} writes cut off, {rows} rows with one offer, {len(FLAWS)} flaws and {len(MUTATIONS)} mutations caught, {COUNT} cases listed')
