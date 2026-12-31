"""Offline checks of the knock, the handle that is handed over, and their cases.
Reads the sources, holds the words of both sides of the door against each other,
and runs a small model of the latch in Python. It does not compile or execute C#
or PowerShell, and proves nothing about Windows or the real main application."""
from pathlib import Path
from itertools import product
import hashlib,re
root=Path(__file__).resolve().parent.parent
NAMES=('Link/Knock.cs','Link/Heir.cs','LinkTests/Owned.cs','LinkTests/owned.ps1','ci.ps1','CrossApp/Halt.cs','CrossApp/Round.cs','CrossApp/supervise.ps1','CrossApp/Program.cs','CrossApp/Ledger.cs','LinkTests/Book.cs','CrossApp/CrossApp.csproj','CrossApp/SupervisorCases.cs')
files={name:(root/name).read_text(encoding='utf8') for name in NAMES}
COUNT=25
BOOK='429210c1ef188e2dd0f60e486c53c7a78301245920033fc39e9e67b9048b1a63'
def body(text,start,stop): return text.split(start,1)[1].split(stop,1)[0]
def bare(text): return re.sub(r'//.*','',text)
def ordered(text,*parts):
    at=-1
    for part in parts:
        at=text.find(part,at+1)
        assert at>=0,part

# One request, step by step as Knock.cs takes them: the answer is read, the line is
# closed, the wait comes back, the verdict is given. Before, between and behind these a
# stop, the limit and the end of the process can come. What decides is the condition as
# it stands in the source, so a part that is missing there is missing here as well.
TERMS={'waited':'waited','found!=null':'found','!slip.Dropped':'not dropped','current':'current','wire.Alive(supervisor)':'alive','(accepted || wire.Alive(supervisor))':'(accepted or alive)','clock()<slip.Until':'intime','clock()<=slip.Until':'(intime or edge)'}
def model(knock):
    terms=re.search(r'bool known=(.+?);',knock)[1].split(' && ')
    assert all(term in TERMS for term in terms),terms
    verdict=' and '.join(TERMS[term] for term in terms)
    assert re.search(r'bool current=(.+?);',knock)[1]=='!slip.Closed && (under==slip || ending==slip)'
    # An accepted stop is the one answer that does not ask for a living process again.
    excused=re.search(r'bool accepted=(.+?);',knock)[1].split(' && ')
    latched='if (under.Changes) lost=true;' in body(knock,'if (under!=null) {','string number=Fresh();')
    ends=set()
    # "at": before which of the four steps each thing happens. 4: behind the verdict. 5: never.
    # "taken": the answer to a stop is that it was accepted, and not another word.
    # "wait": it comes back as it should, well although it had just been cut or run out, or badly for a reason of its own.
    for verb,cut,limit,gone,broken,whole,taken,wait in product(('look','resume','stop'),range(6),range(6),range(6),(False,True),(False,True),(False,True),('fair','raced','failed')):
        if verb=='stop' and cut!=5 or taken and verb!='stop': continue
        accepted=('slip.Verb=="stop"' not in excused or verb=='stop') and ('found is {Word:Word.Accepted}' not in excused or taken)
        dropped=lost=found=False; alive=intime=True; edge=False; word=None
        for step in range(5):
            if cut==step and word is None:
                dropped=True
                if verb!='look' and latched: lost=True
                assert lost==(verb!='look'),'a stop that comes first leaves a change unknown at once'
            if limit==step: intime,edge=False,True
            if gone==step: alive=False
            if step==0: found=whole and alive
            if step==1 and broken: found=False
            if step==2: waited=wait=='raced' or wait=='fair' and not dropped and intime
            if step==3:
                for current in (True,False): # and never once more
                    known=bool(eval(verdict))
                    if word is None: word='known' if known else 'dropped' if dropped and verb=='look' else 'unknown'
                    else: assert not known,'a second verdict'
                if word!='known' and verb!='look': lost=True
        good=whole and not broken and waited and cut>3 and limit>3 and (gone>3 or verb=='stop' and taken and gone>0)
        assert (word=='known')==good,(verb,cut,limit,gone,broken,whole,taken,wait,word)
        assert lost==(word!='known' and verb!='look') and (word!='dropped' or verb=='look')
        ends.add((verb,word))
    assert ends=={('look','known'),('look','dropped'),('look','unknown'),('resume','known'),('resume','unknown'),('stop','known'),('stop','unknown')}

def checks(f):
    raw,heir,own,runner,driver,halt,rounds,other,main,ledger,shared,project,entry=(f[name] for name in NAMES)
    cases=shared+own
    knock=bare(raw)
    model(knock)
    # Both sides of the door say the same: the name, the words, the times, the length of a frame.
    assert 'static string Name(string service,uint id,long born) => "Samdive."+service+"."+id+"."+born;' in halt and 'Address("Stop")' in halt and '"Samdive.Stop."+Id(process)+"."+born' in knock
    times={name:re.search(r'const int '+name+r'=(\d+);',halt)[1] for name in ('StopMs','OfferMs','AnswerMs')}
    assert times=={'StopMs':'5000','OfferMs':'2000','AnswerMs':'1000'}
    assert 'part is ["accepted",_,"%s"]'%times['StopMs'] in knock and 'var mark,"%s"]'%times['OfferMs'] in knock and 'internal const int LimitMs=2500;' in knock
    assert 'const int Maximum=2048;' in rounds and 'internal const int Most=2048;' in knock and knock.count('if (length is <1 or >Most) throw new IOException();')==2
    spoken=set(re.findall(r'"([a-z]+)/?"',bare(body(halt,'string Word(bool settled=false)','async Task Keep()'))))-{'clear','resume','stop','look','ask'}
    assert spoken=={'paused','blocked','running','stopping','late','void','cleared','offer','resumed','accepted'},spoken
    read=body(knock,'static Reply? Read(Slip slip,string answer) {','static bool Digits(')
    assert spoken<=set(re.findall(r'"([a-z]+)"',read)) and 'if (part.Length<2 || part[1]!=slip.Number) return null;' in read and 'if (part.Length!=2) return null;' in read
    words=dict(re.findall(r'\((.+?)\)=>Word\.(\w+),',read))
    assert words=={'"look","paused"':'Paused','"look" or "clear" or "resume","blocked"':'Blocked','"look" or "ask" or "clear" or "resume","running"':'Running','_,"stopping"':'Stopping','_,"late"':'Late',
                   '"ask" or "clear" or "resume","void"':'Void','"clear","cleared"':'Cleared','"resume","resumed"':'Resumed'},words
    assert '_=>(Word?)null' in read and 'Digits(challenge) && Print(mark) ?' in read
    for form in ('"look/"+number','"stop/"+number','"ask/"+verb+"/"+subject+"/"+number','verb+"/"+offer.Challenge+"/"+offer.Task+"/"+offer.Mark'): assert knock.count(form)==1,form
    # Two actions, and nothing goes out for any other number.
    assert 'enum Act { Clear, Resume }' in knock and knock.count('static string? Verb(Act act) => act switch { Act.Clear=>"clear",Act.Resume=>"resume",_=>null };')==1 and knock.count('Verb(')==3
    ordered(body(knock,'public Task<Reply> Ask(Act act,Guid task) {','public Task<Reply> Present('),'if (Verb(act) is not {} verb) return Unsent();','Fresh()','return Send(')
    ordered(body(knock,'public Task<Reply> Present(Offer offer) {','public Task<Reply> Stop()'),'if (Verb(offer.Act) is not {} verb) return Unsent();','return Send(new(verb,offer.Challenge,')
    assert 'static Task<Reply> Unsent() => Task.FromResult(new Reply(Word.Unsent));' in knock and knock.count('Word.Unsent')==1
    # One attempt, from top to bottom. The process is asked for before the line, before the frame and behind the
    # answer. What was read is handed on only behind the end of the block that closes the line.
    exchange=body(knock,'async Task<Reply?> Exchange(Slip slip) {','internal static byte[] Frame(')
    ordered(exchange,'try {','Reply? found=null;','if (!wire.Alive(supervisor)) return null;','await wire.Open(name,token)','            using (stream) {\n','if (server!=id || !wire.Alive(supervisor) || clock()>=slip.Until) return null;',
            'token.ThrowIfCancellationRequested();','await stream.WriteAsync(Frame(slip.Text),token)','await Receive(stream,token)','if (wire.Alive(supervisor)) found=Read(slip,answer);\n            }\n            return found;\n        } catch { return null; }','finally { wire.Finished(); }')
    assert exchange.count('return found;')==1 and exchange.count('return ')==4 and 'lock (' not in exchange
    assert knock.count('WriteAsync(')==1 and knock.count('wire.Open(')==1 and knock.count('Exchange(slip)')==1 and not re.search(r'\b(?:while|for|goto|do)\b',knock)
    # The one verdict. Nothing before it is more than a candidate, and it is given once, inside the lock, clock last.
    go=body(knock,'async Task<Reply> Go(Slip slip) {','Reply Close(')
    ordered(go,'bool waited=false;','Reply? found=null;','try {','found=await Task.Run(()=>Exchange(slip)).WaitAsync(','slip.Cut.Token)','wire.Waited();','waited=true;','} catch { }','_=slip.Cut.CancelAsync();','return Close(slip,waited,found);')
    assert go.count('return ')==1 and go.count('waited=')==2
    close=body(knock,'Reply Close(Slip slip,bool waited,Reply? found) {','async Task<Reply?> Exchange(')
    assert close.split()=='''lock (gate) {
        bool current=!slip.Closed && (under==slip || ending==slip);
        bool accepted=slip.Verb=="stop" && found is {Word:Word.Accepted};
        bool known=waited && found!=null && !slip.Dropped && current && (accepted || wire.Alive(supervisor)) && clock()<slip.Until;
        slip.Closed=true;
        if (under==slip) under=null;
        if (known) return found!;
        if (slip.Changes) lost=true;
        return new(slip.Dropped && !slip.Changes ? Word.Dropped : Word.Unknown); } }'''.split(),close
    assert knock.count('Close(slip')==1 and '.Found' not in knock and 'Settle' not in knock
    assert knock.count('lost=true')==2 and knock.count('accepted')==3 and 'lost=false' not in knock and 'bool lost;' in knock and 'internal bool Changes => Verb!="look";' in knock
    assert re.findall(r'\.(Dropped|Closed)=(\w+)',knock)==[('Dropped','true'),('Closed','true')]
    assert 'lost || under is {Changes:true} || ending is {Closed:false}' in knock
    # The two places for a test do nothing in the product.
    for place in ('Waited','Finished'): assert knock.count(f'internal virtual void {place}() {{ }}')==1 and knock.count(f'{place}(')==2
    # Sent only when nothing is under way, no stop has come, and no change is unknown.
    ordered(body(knock,'Task<Reply> Send(Slip slip) {','async Task<Reply> Go('),'lock (gate) {','if (under!=null || stop!=null || slip.Changes && lost) return Unsent();','under=slip;','return Go(slip);')
    # The stop marks what is under way inside the lock, sends its own at once, and waits for nothing.
    assert body(knock,'public Task<Reply> Stop() {','static string Fresh()').split()=='''lock (gate) {
        if (stop!=null) return stop;
        if (under!=null) {
            under.Dropped=true;
            if (under.Changes) lost=true;
            _=under.Cut.CancelAsync();
        }
        string number=Fresh();
        ending=new("stop",number,"stop/"+number,Limit());
        return stop=Go(ending); } }'''.split()
    # Held by its handle. The number is compared, and never turned into a process.
    assert not re.search(r'OpenProcess|GetProcessById|GetProcessesByName|Snapshot',knock+bare(heir)) and 'PipeOptions.Asynchronous|PipeOptions.CurrentUserOnly,TokenImpersonationLevel.Identification' in knock
    assert 'WaitForSingleObject(process,0)==258' in knock and 'File.' not in knock and 'Console' not in knock and 'Cage' not in knock
    # What is handed over: one handle, two rights, and variables that are all named here.
    assert 'const uint Watch=0x00101000;' in heir and 'const uint Watch=0x00101000;' in halt and 'DuplicateHandle(self,self,self,out given,Watch,true,0)' in heir
    assert 'const string Name="SAMDIVE_PATRON";' in heir and 'const string Given="SAMDIVE_PATRON";' in halt
    assert '["DOTNET_CLI_TELEMETRY_OPTOUT=1","DOTNET_EnableDiagnostics=0",..place,\n            Name+"="+given.DangerousGetHandle(),"SystemRoot="+windows,"windir="+windows]' in heir and 'GetEnvironmentVariable' not in heir
    # The cases: each once and in order, and in each what makes it one.
    listed=re.findall(r'Of\("(\w+)","([a-z0-9-]+)"',cases)
    assert [x for x,_ in listed]==[str(i) for i in range(1,COUNT+1)] and len({y for _,y in listed})==COUNT
    def case(name): return cases.split('"'+name+'",()=>{',1)[1].split('\n        })',1)[0]
    for name,parts in {
        'asked-resumed-stopped':('var offer=s.Ask(Act.Resume);\n            Check(s.Count==1);','s.Present(offer)==Word.Resumed','s.Runs();','s.Look()==Word.Running && s.Count==2','s.Stop()==Word.Accepted && !s.Knock.Unsure','s.Clean();'),
        'stopped-while-paused':('s.Stop()==Word.Accepted','s.Clean();'),
        'other-owner':('(Environment.ProcessPath!,40u)','"Other.exe"),8u)','"Elsewhere","Samdive.exe"),8u)','&& end.Code==code'),
        'no-handle':('Held.Real(number:false)) s.Refuses(8);','Held.Real(hand:false)) s.Refuses(8);','Held.Real("")) s.Refuses(8);','s.Refuses(2);'),
        'false-door':('s.Refuses(8);','AsTask())==0);','Word.Unknown && t.Knock.Unsure && t.Wire.Opens==1 && t.Wire.Writes==0'),
        'offer-too-old':('Thread.Sleep(2300);','Word.Void && s.Look()==Word.Paused && s.Count==1','s.Clean();'),
        'shown-twice':('Kill(s.Cage.Process!)','t.First()==Word.Blocked','==Word.Blocked && t.Count==1','t.Present(clear)==Word.Cleared && t.Present(clear)==Word.Void','t.Present(resume)==Word.Resumed && t.Present(resume)==Word.Running','t.Clean();'),
        'offer-of-another':('t.Present(old)==Word.Void && t.Present(own)==Word.Void','t.Count==1'),
        'send-throws':('BeforeWrite=()=>throw','==Word.Unknown && s.Knock.Unsure','s.Wire.Opens==opens+1 && s.Wire.Writes==writes+1','s.Look()==Word.Paused && s.Count==1 && s.Knock.Unsure','Word.Unsent && s.Wire.Opens==opens','s.Clean();\n            Check(s.Knock.Unsure);'),
        'half-an-answer':('{"head","body"}','Program.Signal(name+"."+part)','Check(up.WaitOne(10000));','Check(sent.WaitOne(5000));\n                Until(()=>Volatile.Read(ref s.Wire.Taken)==part);\n                Check(!asked.IsCompleted);\n                go.Set();','{Word:Word.Unknown,Offer:null} && s.Knock.Unsure && s.Wire.Taken==part','s.Clean();','Check(s.Knock.Unsure && s.Wire.Writes==1);','s.Wire.Opens==1'),
        'late-answer':('--fake late ','Word.Unknown && !s.Cage.Ended.IsCompleted','s.Clean();','(Knock.LimitMs-1,Word.Offered),(Knock.LimitMs,Word.Unknown)'),
        'answer-of-another-time':('Word.Unsent','wire.Closed=_=>Interlocked.Increment(ref closes);','Interlocked.Increment(ref ends)==1) over.Set();','gates[0].SetResult();\n            Check(over.WaitOne(5000));','Check(Volatile.Read(ref closes)==1);','Check(Said(second).Word==Word.Paused && knock.Unsure);\n            Check(Volatile.Read(ref closes)==2);','{Word:Word.Unknown,Offer:null} && knock.Unsure && !second.IsCompleted','Word.Paused && knock.Unsure'),
        'stop-goes-first':('{false,true}','==Word.Accepted && clock.ElapsedMilliseconds<2000','done.Set();','(change ? Word.Unknown : Word.Dropped) && s.Knock.Unsure==change','s.Clean();','s.Wire.Writes==2'),
        'stop-does-not-arrive':('{false,true}','clock.ElapsedMilliseconds<1000','Word.Unknown && s.Knock.Unsure && s.Cage.Due==due','Felled:true} && s.Cage.Due==due','>=7900 and <10000 && s.Wire.Opens==1'),
        'limit-behind-the-answer':('{true,false}','(Knock.LimitMs-1,Word.Offered),(Knock.LimitMs,Word.Unknown)','if (closing) wire.Closed=_=>Move(); else wire.Behind=Move;','.Word==word && knock.Unsure==(word==Word.Unknown) && moved==1'),
        'stop-before-the-verdict':('{false,true}','wire.Behind=()=>{','Check(stop.Wait(5000));','stopped=stop.Result;\n                    latched=knock.Unsure;','stopped is {Word:Word.Accepted} && turns==2 && wire.Opens==2 && wire.Writes==2','asked.Word==(change ? Word.Unknown : Word.Dropped)','latched==change && knock.Unsure==change'),
        'line-ends-badly':('{false,true}','thrown++; throw new IOException();','is {Word:Word.Unknown,Offer:null} && thrown==1 && knock.Unsure==change','Word.Paused && knock.Unsure==change'),
        'gone-behind-the-answer':('{true,false}','{"look","ask","clear","resume","stop"}','if (closing) wire.Closed=_=>Go(); else wire.Behind=Go;','reply.Word==(verb=="stop" ? Word.Accepted : Word.Unknown)','gone==1 && knock.Unsure==(verb is not ("look" or "stop"))','{Truly=true}','real,()=>1000)','Kill(s.Cage.Process!)); Until(()=>s.Cage.Ended.IsCompleted); dead=true;','is {Word:Word.Unknown,Offer:null} && dead && held.Unsure'),
        'no-such-act':('{-1,2,int.MinValue,int.MaxValue}','knock.Ask((Act)odd,Subject)) is {Word:Word.Unsent,Offer:null}','new Offer((Act)odd,','wire.Opens==0 && wire.Writes==0 && !knock.Unsure','(Act.Clear,"clear",Word.Cleared),(Act.Resume,"resume",Word.Resumed)','texts[0].StartsWith("ask/"+verb+"/"','texts[1].StartsWith(verb+"/"'),
        'ledger-of-this-suite':('Book.Take()=="present" && ReferenceEquals(book,Book.Real)','Book.State(book.Place+"|")=="unclear"','Book.State(book.Place+".none")=="absent"','Check(book.Still() && !book.Written() && Book.Quiet(book.Read()));'),
        'alarm-of-another':('string place=Apart();','opened=[..before,..Line()],other=[..before,..Line()];','Put(place,other);\n            Check(Book.Opened(before,book.Read()) && !book.Holds(opened) &&','Stays(()=>File.Delete(place)) && Stays(()=>File.Move(place,place+".old")) && Stays(()=>File.Move(copy,place,true)) && book.Holds(opened)',
            'FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.Read,1,FileOptions.WriteThrough)) Check(book.Written() && book.Holds(opened));','book.Place=copy;','SequenceEqual(book.Read()) && !book.Holds(opened) && !book.Note()','book.Drop(2,true)=="kept another-file"'),
        'seal-to-the-letter':('Dropped([],0)=="removed"','{"stopped","unstarted","cleared"}','Book.Seal(open,kind)],1)=="removed"','" 0"+open.Length+" "','" +"+open.Length+" "','(open.Length+1)','good[..^2]+','good.ToLowerInvariant()','good[..^1],','Sealed("halted"),""}','bad!=good && Dropped([..open,..Encoding.ASCII.GetBytes(bad)],1)=="kept with-alarm"',
            '{0,1}','whole.Length==Book.Most-Book.Room+more && Dropped(whole,1)==(more==0 ? "removed" : "kept with-alarm")','Dropped(fine,0)=="kept with-other-runs" && Dropped(fine,2)=="kept with-other-runs"','clean:false)=="kept after-a-failure"','=="kept changed-since"'),
        'stop-taken-up':('("gone",Word.Accepted),("dead-before",Word.Unknown),("badly-closed",Word.Unknown),("just-in-time",Word.Accepted),("late",Word.Unknown),("stopping",Word.Unknown),("late-word",Word.Unknown)','wire.BeforeRead=_=>{ wire.Lives=false;','                    wire.Lives=false;\n','1000+Knock.LimitMs-1)','1000+Knock.LimitMs);','throw new IOException();','reply.Word==word && knock.Unsure==(word==Word.Unknown)'),
        'one-handle':('DuplicateHandle(','--heir ','s.Clean();')}.items():
        for part in parts: assert part in case(name),(name,part)
    assert '{Verdict:Verdict.Cleared,Ran:true,Code:0,Felled:false,Fault:0} && !Cage.Disputed' in cases and '{Verdict:Verdict.Unclean,Ran:true,Felled:false} end && end.Code==code' in cases
    assert 'Rights(given)!=Heir.Watch) return 63;' in cases and 'return GetProcessId(other)==owner ? 64 : 0;' in cases and 'SAMDIVE_MARK")!=null) return 61;' in cases
    assert 'return failed==0 ? 0 : 1;' in cases and '$"PASS {all.Length} owned cases"' in cases and 'if (result!="OK") { failed++; result+=Book.Number; }' in cases and '.Message' not in cases+runner and 'Skip' not in cases
    assert not re.search(r'catch *\{ *\}',cases)
    # The ledger of this user. Only where there is none, and asked before any case.
    assert own.count('class Book')==0 and shared.count('class ')==1
    book=shared.split('sealed class Book : IDisposable {',1)[1]
    ordered(body(book,'internal static string State(string place) {','internal static string? Take()'),'File.GetAttributes(place); return "present";','when (error is FileNotFoundException or DirectoryNotFoundException) { return "absent"; }','catch (Exception) { return "unclear"; }')
    ordered(body(book,'internal static string? Take() {','internal static string? Make('),'if (!Path.IsPathFullyQualified(root)) return "unclear";','Make(Path.Combine(root,"Samdive","supervisor.ledger"),out var made);','if (why==null) Real=made!;','return why;','catch (Exception) { return "unclear"; }')
    # Held from the creation on, by one handle that nobody can remove or replace the file under, and that the one writer
    # of Ledger.cs can live with: it reads, and shares reading and writing.
    ordered(body(book,'internal static string? Make(','bool Leads() {'),'found=State(place);','if (found!="absent") return found;','CreateFileW(place,0x80000000,3,0,1,0x80,0);','if (file.IsInvalid) { Tell(); return "unclear"; }','try { made=new Book(place,file); } catch (Exception) { file.Dispose(); throw; }','return null;','catch (Exception) { return "unclear"; }')
    assert 'new FileStream(path,FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.Read,1,FileOptions.WriteThrough);' in ledger
    assert 'readonly SafeFileHandle held;' in book and 'readonly string mine;' in book and 'mine=Identity(held); }' in book and book.count('held.Dispose()')==2 and cases.count('Place=')==2 and len(re.findall(r'\bReal=',cases))==2
    flat=lambda text:re.sub(r'\s+','',text)
    assert flat(bare(body(book,'bool Leads() {','internal byte[]? Read()')))==flat("""
            using var seen=CreateFileW(Place,0x80,7,0,3,0x00200000,0);
            if (seen.IsInvalid) Tell();
            return !seen.IsInvalid && Identity(seen)==mine;
        }
        internal bool Written() {
            using var second=CreateFileW(Place,0x40000000,7,0,3,0x00200000,0);
            int error=Marshal.GetLastPInvokeError();
            if (second.IsInvalid && error!=32) Odd=error;
            return second.IsInvalid && error==32 && Leads();
        }""")
    # Never more than the supervisor would read as settled, and all of it.
    assert flat(body(book,'internal byte[]? Read()','internal bool Holds('))==flat("""=> Whole(held);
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
        // The very file, and byte for byte this content.""")
    assert 'CopyTo(' not in book and 'ReadAllBytes' not in book and 'int.Parse' not in book
    for text in ('internal bool Holds(byte[]? all) => all!=null && Leads() && Read() is {} now && now.AsSpan().SequenceEqual(all);','if (!Leads() || Read() is not {} now || !now.AsSpan().StartsWith(known)) return false;\n        known=now;\n        return true;','internal bool Still() => Holds(known);',
                 'internal static string Mark(byte[] all) => Convert.ToHexString(SHA256.HashData(all));',r'after.AsSpan().StartsWith(before) && Regex.IsMatch(Encoding.ASCII.GetString(after[before.Length..]),@"\Aopen [0-9a-f]{32}\n\z");',
                 'internal static bool Quiet(byte[]? all) => all!=null && all.Length<=Most-Room && Settled(all);'): assert book.count(text)==1,text
    # What is no alarm is said by the very words of the supervisor.
    for start,stop in (('static byte[] Seal(byte[] before,string kind) =>',';'),('static bool Settled(byte[] all) {','\n    }'),('const int Most=',';')):
        assert body(book,start,stop)==body(ledger,start,stop) and book.count(start)==ledger.count(start)==1,start
    assert 'all!=null && all.Length<=Most-Room && Settled(all) ? Reading.Settled : Reading.Open;' in ledger
    # Removed in one place, through handles only, and only behind every question.
    # Word for word, so that nothing can be put into a refusal: what is kept is not touched.
    drop=body(book,'internal string Drop(int begun,bool clean) {','// The volume, the number of the file on it')
    assert flat(bare(drop))==flat("""
            if (!clean) return "kept after-a-failure";
            try {
                using var bridge=ReOpenFile(held,0x80000000,7,0);
                if (bridge.IsInvalid) { Tell(); return "kept unclear"; }
                if (Identity(bridge)!=mine) return "kept unclear";
                held.Dispose();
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
        }"""),drop
    # And the whole class as it was reviewed, without its comments and spaces. The digest judges nothing: when it no longer
    # fits, read the class against the version before, and write the new digest down by hand.
    assert hashlib.sha256(flat(bare(book)).encode()).hexdigest()==BOOK
    # It says nothing for itself, but what it asks for by name can be told: nothing in there writes to a file, and the one other handle that asks for writing is closed at once.
    assert not re.search(r'FileStream|SetLength|SetEndOfFile|WriteFile|RandomAccess\.(?!Read\(|GetLength\()|File\.(?!GetAttributes\()',book) and book.count('0x40000000')==1 and book.count('CreateFileW(')==4 and book.count('ReOpenFile(')==3
    assert cases.count('File.Delete')==1 and 'Remove-Item' not in runner and cases.count('SetFileInformationByHandle(')==2
    # The number of Windows goes to the log and decides nothing.
    assert re.findall(r'\bOdd\b[^;]*;',cases)==['Odd;','Odd=Marshal.GetLastPInvokeError();','Odd==0 ? "" : " win32="+(uint)Odd;','Odd=error;','Odd=0;','Odd=0;'] and cases.count('Book.Number')==3
    # What a refusal leaves is compared byte for byte, behind it and for every reason there is to keep a ledger.
    assert 'static bool Intact(string place,byte[] all) => File.Exists(place) && File.ReadAllBytes(place).AsSpan().SequenceEqual(all);' in cases
    ordered(case('alarm-of-another'),'book.Place=copy;','Check(book.Drop(2,true)=="kept another-file");','Check(Intact(place,opened) && Intact(copy,opened));')
    assert flat(bare(body(cases,'static string Dropped(byte[] all,int begun,bool clean=true,byte[]? later=null) {','\n    }')))==flat("""
        string place=Apart();
        Check(Book.Make(place,out var made)==null);
        using var book=made!;
        Put(place,all);
        Check(book.Note()==(all.Length<=Book.Most-Book.Room));
        if (later!=null) Put(place,later);
        string said=book.Drop(begun,clean);
        Check(said=="removed" ? !File.Exists(place) : Intact(place,later ?? all));
        return said;""")
    ordered(body(cases,'internal static int Run() {','\n}\n'),'if (Book.Take() is {} why) {','Console.WriteLine("LEDGER refused "+why+Book.Number+" at "+Book.Shown);\n            return 9;','foreach (var (id,name,body) in all)','try { Check(Book.Real.Still()); body(); }',
            'try { noted=Book.Real.Note(); } catch (Exception) { noted=false; }','if (!noted && result=="OK") result="FAIL type=Ledger hr=00000000";','if (result!="OK") { failed++; result+=Book.Number; }','"LEDGER "+Book.Real.Drop(Book.Begun,failed==0)','"PASS')
    # The refusals are tried on ledgers in a folder of the runner, never on the one of the user.
    assert 'Path.Combine(AppContext.BaseDirectory,"Scratch",Fresh(),"supervisor.ledger")' in cases and "$scratch=[IO.Directory]::CreateDirectory(\"$Place/Scratch\")" in runner and runner.count("'Modify'")==1
    for name in ('alarm-of-another','seal-to-the-letter'): assert 'Real' not in case(name)
    ready=body(cases,'internal Held Ready(','internal void Runs(')
    assert 'Cases.Check(First(line)==Word.Paused && Look()==Word.Paused && Count==1 && !Knock.Unsure,line);' in ready and 'Clear' not in ready and 'Blocked' not in ready
    # The one alarm that is cleared: its line is taken while its writer lives, and is the same, in the same file, when that
    # is dead, and again under the next writer. Then the offer has to speak of it.
    assert len(re.findall(r'\.Ask\(Act\.Clear',cases))==1 and '.Ask(Act.Clear,true)' in case('shown-twice')
    ordered(case('shown-twice'),'var book=Book.Real;','Held.Real().Ready()','before=book.Read();\n                Check(book.Written() && Book.Quiet(before));','.Present(s.Ask(Act.Resume))==Word.Resumed','s.Runs();',
            'opened=book.Read();\n                Check(book.Written() && s.Count==2 && Book.Opened(before,opened));','Kill(s.Cage.Process!)','s.End() is','            }\n','            Check(book.Holds(opened));\n            using var t=Held.Real();','var clear=t.Ask(Act.Clear,true);',
            'Check(book.Written() && book.Holds(opened) && clear.Mark==Book.Mark(opened!));','t.Present(clear)==Word.Cleared','Check(book.Holds([..opened!,..Book.Seal(opened!,"cleared")]));')
    assert case('shown-twice').count('opened=')==1
    assert listed[0][1]=='asked-resumed-stopped' and 'Held.Real().Ready()' in case('asked-resumed-stopped') and 'Thread.Sleep' not in case('answer-of-another-time')
    # The runner: without administrator rights, in a folder of its own, every gate once, and one end that throws.
    assert f'$cases.Count -ne {COUNT} -or' in runner and '$limit=240000\n' in runner and '$most=65536\n' in runner
    # The token is made as in supervise.ps1, word for word.
    ordinary=lambda text:body(text,'    public static nint Ordinary(','    static nint Client(')
    assert ordinary(runner)==ordinary(other) and '[SupervisorRun]' not in runner
    # The reasons there are, one by one, and no other. They are those of the class.
    kept='after-a-failure|unclear|another-file|with-alarm|changed-since|with-other-runs|not-removable'
    assert set(re.findall(r'"kept ([a-z-]+)"',book))==set(kept.split('|')) and '"kept "' not in cases
    assert "$ledger='\\ALEDGER (?:removed|kept (?:"+kept+")(?: win32=[0-9]{1,10})?) at %LOCALAPPDATA%\\\\Samdive\\\\supervisor\\.ledger\\z'" in runner
    assert "$refused='\\ALEDGER refused (?:present|unclear)(?: win32=[0-9]{1,10})? at %LOCALAPPDATA%\\\\Samdive\\\\supervisor\\.ledger\\z'" in runner and "'kept for-no-reason'" in runner
    for gate in ("    if ($Result.Late -or $Result.Milliseconds -gt $Limit) { '","    if ($Result.Code -ne 0) { '","    if ($Result.Left -ne 0) { '","    if ($Result.Unread) { '",
                 "    if ($Result.OutputCut -or $Result.ErrorCut) { '","    if ($Result.ErrorBytes -ne 0) { '","$lines.Count -ne $Cases.Count+3","$lines[-3] -cnotmatch $ledger","$lines[-1] -cne ''","$lines[-2] -cne \"PASS $($Cases.Count) owned cases\"",
                 "($passed -join '|') -cne ($Cases -join '|')","$wrong+='launcher stopped'","elseif ($line -cne '') { $withheld++ }","if ($withheld -ne 0) { $wrong+='unexpected output' }","$wrong+=@(Get-Wrong $result $limit $cases)",
                 "if ($admin) { throw 'Owned cases would run as administrator' }","if ($named -ne 0) { $wrong+='left processes by name' }","if ($found -cnotcontains $Reason) { throw"): assert runner.count(gate)==1,gate
    ordered(runner,"if ((Get-Left) -ne 0) { throw","'ReadAndExecute'",'Copy-Same "$Folder/LinkTests.exe" "$target/Samdive.exe"','"$Place/Other.exe"','Copy-Same "$Lab/$name" "$inner/$name"','[OwnedRun]::Ordinary($sid,$acl)','if ($admin)',"'--late'","'--owned-test'",'[OwnedRun]::Close($token)')
    ordered(runner,'long rest=limit-clock.ElapsedMilliseconds;','result.Left=Active(job);','result.Milliseconds=clock.ElapsedMilliseconds;','result.Late=wait!=0 || result.Milliseconds>limit;','TerminateJobObject(job,91)')
    assert runner.count('CreateProcessAsUserW(')==2 and 'CreateProcessW' not in runner and runner.count("'--owned-test'")==1 and runner.count('Assert-Refused ')==8
    assert runner.rstrip().endswith("if ($wrong.Count -ne 0) { throw 'Owned cases did not pass' }")
    # In the run: once, and a failure ends it.
    assert driver.count('LinkTests/owned.ps1')==1 and driver.count('$ownedOK = $')==2
    ordered(driver,'CrossCheck lifecycle FAILED','$ownedOK = $false','LinkTests/owned.ps1"','$ownedOK = $true','} catch { Write-Output "Owned cases FAILED" }','CrossApp/supervise.ps1"','LinkTests/cage.ps1"','Write-Output "Owned ownedOK=$ownedOK"',"if (!$ownedOK) { throw 'Owned suite failure' }","'pack'")
    assert main.count('if (args is [] or ["--owned"]) {')==1
    # Case 29 of the supervisor: the same class, a ledger of its own, and everything that was asked before is still asked.
    assert project.count('<Compile Include="../LinkTests/Book.cs" Link="Book.cs"/>')==1 and project.count('Compile Include')==1
    assert flat(bare(body(entry,'static async Task ShippedEntry(long end) {','static async Task<Script> Ward(')))==flat("""
        Check(Book.Take()==null);
        using var book=Book.Real;
        await ShippedOver(end,book);
        Check(book.Note() && book.Drop(0,true)=="removed");
    }
    static async Task ShippedOver(long end,Book book) {
        string home=Ledger.Home(),path=Ledger.Name(home);
        Check(string.Equals(path,book.Place,StringComparison.OrdinalIgnoreCase) && book.Holds([]));
        int launched=Launches;
        using (var other=new Ledger.Disk().Hold(path)) {
            byte[] before=State(home);
            Check(await Panel()==8);
            using var entry=Spawn(true);
            using var budget=new CancellationTokenSource((int)Math.Clamp(Math.Min(end,now+8000)-now,1L,8000L));
            try { await entry.WaitForExitAsync(budget.Token); }
            catch { entry.Kill(true); throw; }
            Check(entry.ExitCode==8);
            Check(Launches==launched && Same(State(home),before));
        }
        {
            byte[] before=State(home);
            using var entry=Spawn(true);
            using var budget=new CancellationTokenSource((int)Math.Clamp(Math.Min(end,now+8000)-now,1L,8000L));
            try {
                Check(GetProcessTimes(entry.SafeHandle,out long born,out _,out _,out _));
                uint id=checked((uint)entry.Id);
                string door=Door.Name("Stop",id,born),word=await Ask(door,"look",id);
                Check(word is "paused" or "blocked");
                Check(word=="paused" && book.Written());
                Check(await Ask(door,"stop",id)=="accepted/"+StopMs);
                await entry.WaitForExitAsync(budget.Token);
                Check(entry.ExitCode==(word=="paused" ? 0 : 5));
                OnRecord(before,State(home),word=="blocked");
                Check(book.Holds(State(home)) && !book.Written());
            } catch { if (!entry.HasExited) entry.Kill(true); throw; }
        }
    }""")
checks(files)
K,H,T,R,D,_,_,_,M,L,B,P,E=NAMES
MUTATIONS=[
    (K,'if (server!=id || ','if ('),(K,'if (wire.Alive(supervisor)) found=Read','found=Read'),(K,' || clock()>=slip.Until) return null;',') return null;'),(K,'                token.ThrowIfCancellationRequested();\n',''),
    (K,'                if (wire.Alive(supervisor)) found=Read(slip,answer);\n            }\n            return found;','                if (wire.Alive(supervisor)) return Read(slip,answer);\n            }\n            return found;'),(K,'} catch { return null; }','} catch { return found; }'),
    (K,'known=waited && ','known='),(K,' && !slip.Dropped',''),(K,' && current',''),(K,' && (accepted || wire.Alive(supervisor)) && clock()',' && clock()'),(K,'(accepted || wire.Alive(supervisor))','wire.Alive(supervisor)'),(K,'accepted=slip.Verb=="stop" && found','accepted=found'),(K,'accepted=slip.Verb=="stop" && found is {Word:Word.Accepted};','accepted=slip.Verb=="stop";'),(K,'accepted=slip.Verb=="stop"','accepted=slip.Changes'),(K,' && clock()<slip.Until;',';'),(K,'clock()<slip.Until;','clock()<=slip.Until;'),
    (K,'!slip.Closed && (under==slip','(under==slip'),(K,'        lock (gate) {\n            bool current','        if (found!=null) return found;\n        lock (gate) {\n            bool current'),(K,'        lock (gate) {\n            bool current','        {\n            bool current'),
    (K,'            wire.Waited();\n','            if (found!=null) return found;\n            wire.Waited();\n'),(K,'            wire.Waited();\n            waited=true;','            waited=true;\n            wire.Waited();'),(K,'waited=false;','waited=true;'),
    (K,'            slip.Closed=true;\n',''),(K,'if (slip.Changes) lost=true;\n','\n'),(K,'if (under==slip) under=null;','under=null;'),(K,'slip.Dropped && !slip.Changes','slip.Dropped'),
    (K,'under.Dropped=true;\n','under.Dropped=true; under.Dropped=false;\n'),(K,'                under.Dropped=true;\n',''),(K,'                if (under.Changes) lost=true;\n',''),(K,'                _=under.Cut.CancelAsync();\n',''),
    (K,'            ending=new("stop"','            Task.Delay(100).Wait();\n            ending=new("stop"'),
    (K,'Act.Clear=>"clear"','Act.Clear=>"resume"'),(K,'_=>null };','_=>"resume" };'),(K,'if (Verb(act) is not {} verb) return Unsent();','string verb=Verb(act) ?? "resume";'),(K,'if (Verb(offer.Act) is not {} verb) return Unsent();','string verb=Verb(offer.Act) ?? "resume";'),
    (K,'Waited() { }','Waited() { Thread.Sleep(1); }'),
    (K,'Changes => Verb!="look"','Changes => Verb is "clear" or "resume"'),(K,'|| slip.Changes && lost)',')'),(K,'if (stop!=null) return stop;',''),
    (K,'part[1]!=slip.Number','false'),(K,'"5000"','_'),(K,'Digits(challenge) && Print(mark) ?','true ?'),(K,'Most=2048','Most=65536'),(K,'if (length is <1 or >Most) throw new IOException();',''),
    (K,'("clear","cleared")','(_,"cleared")'),(K,'("look","paused")','(_,"paused")'),(K,'|PipeOptions.CurrentUserOnly',''),(K,'==258','!=0'),(K,'LimitMs=2500','LimitMs=25000'),
    (H,'0x00101000','0x001FFFFF'),(H,'"windir="+windows]','"windir="+windows,"PATH="+Environment.GetEnvironmentVariable("PATH")]'),
    (T,'(hand:false)) s.Refuses(8);','(hand:false)) { }'),(T,'"Other.exe"),8u)','"Other.exe"),40u)'),(T,' && t.Wire.Writes==0',''),(T,'t.Present(clear)==Word.Void','t.Present(clear)!=Word.Cleared'),(T,'return failed==0 ? 0 : 1;','return 0;'),
    (T,' && s.Wire.Writes==writes+1',''),(T,'(Knock.LimitMs,Word.Unknown)','(Knock.LimitMs+1,Word.Unknown)'),(T,'Of("12","answer-of-another-time"','Of("12","stop-goes-first"'),(T,'            s.Clean();\n            Check(s.Knock.Unsure);','            s.Clean();'),
    (R,"        if ($admin) { throw 'Owned cases would run as administrator' }\n",''),(R,"    if ($Result.Left -ne 0) { 'left processes behind' }\n",''),(R,"    if ($named -ne 0) { $wrong+='left processes by name' }\n",''),(R,'-ne 25 -or','-lt 1 -or'),(R,'$limit=240000','$limit=900000'),
    (R,"elseif ($line -cne '') { $withheld++ }",''),(R,"if ($wrong.Count -ne 0) { throw 'Owned cases did not pass' }",''),
    (B,'if (found!="absent") return found;',''),(B,'or DirectoryNotFoundException) { return "absent"; }','or IOException) { return "absent"; }'),(B,'CreateFileW(place,0x80000000,3,0,1,0x80,0)','CreateFileW(place,0x80000000,3,0,4,0x80,0)'),(B,'CreateFileW(place,0x80000000,3,0,1,0x80,0)','CreateFileW(place,0x80000000,7,0,1,0x80,0)'),(T,'            return 9;\n',''),
    (T,'First(line)==Word.Paused && ','First(line)!=Word.Unknown && '),(T,' && clear.Mark==Book.Mark(opened!)',''),(T,'            Check(book.Holds(opened));\n            using var t','            using var t'),(T,'Check(book.Written() && book.Holds(opened) && clear','Check(clear'),(T,'Check(book.Written() && s.Count==2 && Book.Opened(before,opened));','Check(Book.Opened(before,opened));'),
    (T,'            Check(book.Holds(opened));\n            using var t','            opened=book.Read();\n            Check(Book.Opened(before,opened));\n            using var t'),(T,'Check(book.Written() && Book.Quiet(before));',''),
    # The ledger: what is settled, how much is read, what is the same file, and what is removed.
    (B,'before.Length+" "+Convert','"0"+before.Length+" "+Convert'),(B,'last.SequenceEqual(Seal(before,"stopped"))','last.StartsWith("seal stopped "u8)'),(B,'last.SequenceEqual(Seal(before,"stopped"))','true'),(B,"if (all[^1]!=(byte)'\\n') return false;",''),(B,'last.SequenceEqual(Seal(before,"cleared"))','last.SequenceEqual(Seal(before,"cleared")) || last.SequenceEqual(Seal(before,"halted"))'),
    (B,'            if (size>Most-Room) return null;\n'.replace('            ','        ',1),''),(B,'if (size>Most-Room) return null;','if (size>Most) return null;'),(B,'new byte[1].AsSpan(),size)==0 ? all : null','new byte[1].AsSpan(),size)==0 ? all : all'),(B,'all.Length<=Most-Room && Settled(all)','Settled(all)'),(B,'Most=4*1024*1024, Room=1024','Most=64*1024*1024, Room=1024'),
    (B,'all!=null && Leads() && Read()','all!=null && Read()'),(B,'now.AsSpan().SequenceEqual(all);','now.Length==all.Length;'),(B,'return !seen.IsInvalid && Identity(seen)==mine;','return !seen.IsInvalid;'),(B,' && error==32',''),
    (B,'if (!clean) return "kept after-a-failure";',''),(T,'Drop(Book.Begun,failed==0)','Drop(Book.Begun,true)'),(B,'if (!Leads()) return "kept another-file";',''),(B,'if (all==null || !Quiet(all)) return "kept with-alarm";','if (all==null) return "kept with-alarm";'),(B,'if (!all.AsSpan().SequenceEqual(known)) return "kept changed-since";',''),
    (B,'using (var last=ReOpenFile(bridge,0x80010000,1,0))','using (var last=CreateFileW(Place,0x80010000,1,0,3,0x00200000,0))'),(B,'ReOpenFile(bridge,0x80010000,1,0)','ReOpenFile(bridge,0x80010000,7,0)'),(T,'Check(Book.Real.Still()); body();','body();'),(T,'if (!noted && result=="OK") result="FAIL type=Ledger hr=00000000";\n','\n'),
    (T,'            Put(place,other);\n',''),(T,'            book.Place=copy;\n',''),(T,'string place=Apart();\n            Check(Book.Make(place,out var made)==null && ','string place=Book.Real.Place;\n            Check(Book.Make(place,out var made)==null && '),(T,'good.Replace(length," 0"+open.Length+" "),',''),(T,'foreach (int more in new[]{0,1})','foreach (int more in new[]{0})'),
    # A refusal that touches the file, and a case that would not see it.
    (B,'if (!Leads()) return "kept another-file";','if (!Leads()) { using (new FileStream(Place,FileMode.Truncate)) { } return "kept another-file"; }'),
    (B,'if (!Leads()) return "kept another-file";','if (!Leads()) { Cut(Place); return "kept another-file"; }'),
    (B,'return "kept with-alarm";','{ File.WriteAllBytes(Place,[]); return "kept with-alarm"; }'),
    (B,'.Count!=begun) return "kept with-other-runs";','.Count!=begun) { Cut(Place); return "kept with-other-runs"; }'),
    (B,'return "kept changed-since";','{ Cut(Place); return "kept changed-since"; }'),
    (B,'if (!clean) return "kept after-a-failure";','if (!clean) { Cut(Place); return "kept after-a-failure"; }'),
    (B,'catch (Exception) { return "kept unclear"; }','catch (Exception) { Cut(Place); return "kept unclear"; }'),
    (B,'                bridge.Dispose();\n','                bridge.Dispose(); Cut(Place);\n'),
    (T,'            Check(Intact(place,opened) && Intact(copy,opened));\n',''),(T,'Intact(place,opened) && Intact(copy,opened)','Intact(place,opened)'),(T,'Intact(place,opened) && Intact(copy,opened)','Intact(copy,opened)'),
    (T,'        Check(said=="removed" ? !File.Exists(place) : Intact(place,later ?? all));\n',''),(T,'!File.Exists(place) : Intact(place,later ?? all)','!File.Exists(place) : File.Exists(place)'),(T,'later ?? all));','all));'),
    (T,'File.Exists(place) && File.ReadAllBytes(place).AsSpan().SequenceEqual(all);','File.Exists(place);'),(T,'said=="removed" ? !File','said!="kept with-other-runs" ? !File'),
    (T,'Dropped(fine,0)=="kept with-other-runs" && ',''),(T,' && Dropped(fine,2)=="kept with-other-runs"',''),(B,'{ file.Dispose(); throw; }','{ throw; }'),(B,'if (second.IsInvalid && error!=32) Odd=error;','if (second.IsInvalid && error!=32) { Odd=error; return true; }'),
    (L,'last.SequenceEqual(Seal(before,"unstarted"))','last.SequenceEqual(Seal(before,"paused"))'),(L,'Room=1024','Room=4096'),
    (T,'("dead-before",Word.Unknown),',''),(T,'("badly-closed",Word.Unknown),',''),(T,'("late",Word.Unknown),',''),(T,'verb=="stop" ? Word.Accepted : Word.Unknown','verb=="look" ? Word.Unknown : Word.Accepted'),(T,'Until(()=>s.Cage.Ended.IsCompleted); dead=true;','s.End(); dead=true;'),
    (T,'                Check(!asked.IsCompleted);\n                go.Set();','                go.Set();'),(T,'                Until(()=>Volatile.Read(ref s.Wire.Taken)==part);\n',''),(T,'Check(over.WaitOne(5000));','Thread.Sleep(100);'),(T,'{-1,2,int.MinValue,int.MaxValue}','{2}'),
    (T,'                Check(latched==change && knock.Unsure==change);\n',''),(T,'if (closing) wire.Closed=_=>Move(); else wire.Behind=Move;','wire.Behind=Move;'),(T,' && dead && held.Unsure',''),
    (T,'            Check(Volatile.Read(ref closes)==1);'.replace(';','; // and its line is closed, that one alone'),''),(T,'            Check(Volatile.Read(ref closes)==2);\n',''),(T,'            wire.Closed=_=>Interlocked.Increment(ref closes);\n',''),
    (B,'byte[] known=[]; ','byte[] known=[]; internal void Cut() => held.Dispose(); '),(B,'if (seen.IsInvalid) Tell();','Tell();'),(B,'facts[2]:X8','facts[3]:X8'),
    (R,'|not-removable)(?:','|not-removable|[a-z-]{1,20})(?:'),(R,'(?:present|unclear)(?:','[a-z-]{1,20}(?:'),(R,'with-alarm|',''),
    (E,'        Check(Book.Take()==null);\n',''),(E,'book.Drop(0,true)=="removed"','book.Drop(0,true)!=""'),(E,'book.Note() && ',''),(E,'word=="paused" && book.Written()','word=="paused"'),(E,'            Check(Launches==launched && Same(State(home),before));\n','            Check(Launches==launched);\n'),(E,'            Check(entry.ExitCode==8);\n',''),(P,'Link="Book.cs"/>','Link="Book.cs"/><Compile Include="../LinkTests/Owned.cs"/>'),
    (R,' -or $lines[-3] -cnotmatch $ledger',''),(R,'(?:removed|kept (?:after','(?:removed|(?:kept|refused) (?:present|after'),(R,'adjust=0x80,luaToken=4','adjust=0x80,luaToken=0'),
    (D,"if (!$ownedOK) { throw 'Owned suite failure' }\n",''),(D,'$ownedOK = $false','$ownedOK = $true'),(M,'["--owned"]','["--owned",..]'),
]
missed=[]
for name,old,new in MUTATIONS:
    assert files[name].count(old)>=1,(name,old)
    try: checks(dict(files,**{name:files[name].replace(old,new,1)}))
    except (AssertionError,IndexError): continue
    missed.append((name,old,new))
if missed: raise SystemExit('Not caught: '+'\n'.join(map(repr,missed)))
print(f'Owned audit passed: both sides of the door say the same, {len(MUTATIONS)} mutations caught, {COUNT} cases listed')
