"""Offline source invariants and synthetic commit interleavings. Does not execute C#."""
from pathlib import Path
from itertools import permutations
import re
root=Path(__file__).resolve().parent
planner,windows,panel,tests=[(root/name).read_text() for name in
                            ('Planner.cs','WindowsDesk.cs','Program.cs','Regression.cs')]
observer=(root/'ObserverHost.cs').read_text()
job=(root/'ContainedProcess.cs').read_text()
channel=(root/'Round.cs').read_text()
lifecycle=(root/'Lifecycle.cs').read_text()
assert 'SetForegroundWindow' not in windows+observer and '.SetValue(' not in windows+observer
assert 'System.Windows.Automation' not in windows
assert 'AutomationElement.IsPasswordProperty' in observer and 'GetCurrentPropertyValue(password,true)) is false' in observer
assert observer.count('info.Value')==1 and observer.index('fence.Invoke(()=>pattern.Current)') < observer.index('fence.Invoke(()=>info.Value)')
assert observer.count('fence.Invoke(')*2+2<=64
assert 'finally { check(); }' in planner and 'desk.Read(role,Guard,checked(issued+limit))' in planner
assert 'desk.Revoke();' in planner and planner.count('if (!desk.Cleared) throw')==2
assert 'AssignProcessToJobObject' not in observer+job
assert job.index('UpdateProcThreadAttribute(attributes,0,JobList') < job.index('CreateProcessW(exe,command,0,0,Heir!=null,Suspended|Extended|DetachedProcess') < job.index('IsProcessInJob(process,job') < job.index('ResumeThread(thread)')
assert 'actual.Flags==limits.Flags' in job and 'Active()==0' in job
assert 'GetExitCodeProcess(process!,out var code)' in job and 'if (code!=0) throw new PeerFailure(code);' in job
assert 'if (!Cleared) throw' in observer and 'if (!Cleared) throw' in channel
assert 'GetNamedPipeServerProcessId(pipe.SafePipeHandle' in channel and 'peer!=child.Id' in channel
assert 'token.Register(Trigger)' in channel and 'CancellationTokenSource.CreateLinkedTokenSource' not in channel and 'current?.Stop()' in observer
assert 'ReadLine(' not in observer+channel and 'Maximum=2048' in channel and 'ReadExactlyAsync' in channel
assert 'Task.Run' not in lifecycle and 'WindowsDesk' not in lifecycle and 'ObserverHost' not in lifecycle
assert 'round.Cleared' in lifecycle and 'WaitForSingleObject(handle,0)==0' in job
assert tests.count('desk.Counters!=atStop')==2
assert 'if (count!=45)' in tests and 'desk.Values!=0' in tests and 'cell.Serialized' in tests
assert 'ObserverHost' not in tests+planner
assert panel.index('if (args is ["--test"])') < panel.index('if (args is ["--observe",')

fill=windows.split('public void Fill(',1)[1]
assert 'throw new Rejected(Failure.Unproven)' in fill and 'submit()' not in fill
assert panel.index('if (args is ["--test"])') < panel.index('WindowsIdentity.GetCurrent')
assert 'goal.SelectionChanged' in panel and 'Scope(Goal Task,WindowsDesk.Pin A,WindowsDesk.Pin B)' in panel
assert 'scope!=bound' in panel and 'Bind(null)' in panel and 'grant=null;' in panel
assert 'e.Cancel=true' not in panel and 'Dispatcher.Invoke(' not in panel
for term in ['GetProp(Handle,Birth)!=WindowId','GetProp(Handle,Control)!=ControlId',
             'GetProp(Handle,Version)!=Revision','Owner.StartTime.ToFileTimeUtc()!=Born',
             'GetForegroundWindow()!=windows[Role.Panel].Handle']:
    assert term in windows,term
for term in ['TaskCreationOptions.LongRunning','worker.WaitAsync(life.Token)','model.CancelAsync()',
             'Interlocked.CompareExchange(ref state,1,0)','prior==1 ? Failure.Unknown',
             'if (Inspect(Role.Orders)!=order || Inspect(Role.Draft)!=draft)',
             'case "fill" when goal==Goal.Prepare','if (provider is not Synthetic) throw']:
    assert term in planner,term
apply=planner.split('public void Apply(',1)[1].split('sealed class Mission')[0]
assert apply.index('lock(gate)') < apply.index('checkedBarrier?.Invoke()') < apply.rindex('lock(gate)') < apply.index('intent.Expected!=current()') < apply.index('intent.Target.Stamp.Revision!=revision') < apply.index('value!=""') < apply.index('submit();') < apply.index('Edit(intent.Source.Value)')
assert tests.count('if (count!=20)')==tests.count('if (count!=34)')==1
assert not re.search(r'WindowsDesk|System.Windows|Process.Start|HttpClient|new (Codex|DeepSeek)|DllImport|File\.',tests+planner)
for case in ['normal','draft first','already done','compare','conflict','injection','readback','replay','budget',
             'wrong','stop','input','expire','fill','finish','send','delete','pay','shell','password',
             'occupied','empty ABA','source','source ABA','control','focus','input epoch','compare at fill',
             'sync next','late next','read','submitted','timeout next','timeout read','real draft corruption','metadata','value',
             'focus race','input race','control race','source race','draft race','stop race','no isolation','cleanup not proven']:
    assert '"'+case+'"' in tests,case
print('CrossApp source invariants passed')
# Independent model. Only one ordering permits a write before both change and stop.
checked=0
for change in ('source','target','input','focus','birth','control'):
    for mode in ('compare','prepare'):
        for events in permutations(('change','stop','submit','ack')):
            epoch=0
            state='open'
            writes=0
            for event in events:
                if event=='change': epoch+=1
                if event=='stop' and state in ('open','submitted'):
                    state='unknown' if state=='submitted' else 'revoked'
                if event=='submit' and mode=='prepare' and not epoch and state=='open':
                    state='submitted'
                    writes+=1
                if event=='ack' and state=='submitted': state='verified'
            allowed=mode=='prepare' and events.index('submit')<min(events.index('stop'),events.index('change'))
            assert writes==int(allowed)
            if writes and not events.index('submit')<events.index('ack')<events.index('stop'):
                assert state=='unknown'
            checked+=1
print('Independent model:',checked,'event orderings passed')

# Independent model of process creation, cancellation and cleanup. A stale
# timeout can only refer to its own invocation, never to its replacement.
assert 'PASS {count} lifecycle cases' in lifecycle and 'count==12' in lifecycle
assert 'scenario is "nonzero" or "after-ack" or "wrong" or "generic" ? 3u : null' in lifecycle
assert 'Interlocked.Exchange(ref started,1)' in channel and 'cutoff=end-750' in channel
assert 'PipeOptions.CurrentUserOnly' in channel and 'ConnectAsync(Remaining(cutoff)' in channel
assert 'GetNamedPipeClientProcessId(pipe.SafePipeHandle' in channel and 'peer!=child.Id' in channel
assert channel.index('length is <1 or >Maximum',channel.index('Task<string> Receive')) < channel.index('byte[] body=new byte[length]')
assert 'using var kill=token.Register(Trigger);' in channel
assert 'child.VerifyExit(cutoff,token)' in channel and 'if (!Cleared) throw' in channel
assert 'Console.ReadLine' not in observer
for phase in range(6):
    grants=reads=0
    for checkpoint in range(6):
        if checkpoint==phase: break
        grants+=1
        if checkpoint==0: reads+=1
    assert grants==phase and reads==int(phase>0)
from itertools import product
attempts=0
for launch,member,live,reply,zero,empty,in_time in product([False,True],repeat=7):
    jobs={1:0,2:1}
    if launch:jobs[1]=1
    resumed=launch and member and live
    if empty:jobs[1]=0
    success=resumed and reply and zero and jobs[1]==0 and in_time
    assert success==all((launch,member,live,reply,zero,empty,in_time))
    jobs[1]=0
    assert jobs[2]==1
    attempts+=1
print('Independent lifecycle model:',attempts,'combinations and 6 stop boundaries passed')

def check_lifecycle(job, channel, lifecycle):
    abort=job.split('public void Abort(')[1].split('public async Task Witness(')[0]
    assert abort.index('long registration=registered ?? Environment.TickCount64')<abort.index('long invoked=Environment.TickCount64;')<abort.index('bool accepted=TerminateJobObject(job,Forced);')<abort.index('long returned=Environment.TickCount64;')<abort.index('Trigger=new(source,registration,invoked,returned,live,accepted)')
    assert 'proof.Invoked<proof.Registered || proof.Returned<proof.Invoked || proof.Returned>=end' in channel
    assert 'proof.Registered<cutoff || proof.Invoked<cutoff' in channel
    assert 'trigger.Invoked<round.Cutoff && trigger.Returned>=trigger.Invoked && trigger.Returned<round.Cutoff' in lifecycle
    assert 'trigger.Registered<round.Cutoff && rejected && !expired' in lifecycle
    assert 'trigger.Registered>=round.Cutoff && expired && !rejected' in lifecycle
    assert 'trigger.Invoked>=round.Cutoff+100' in lifecycle and 'beforeAbort:Barrier' in lifecycle
    receipt=lifecycle.split('await pipe.Send("send-limit:2049");',1)[1].split('catch (EndOfStreamException)',1)[0]
    assert ' '.join(receipt.split())=='if (command=="after-ack") throw new InvalidDataException(); string received; try { received=await pipe.Receive(); }'
    assert 'catch (EndOfStreamException) when (command=="missing") { throw new ConfirmationEof(); }' in lifecycle
    assert 'catch (ConfirmationEof) { return ConfirmationEof.Code; }' in channel
    assert 'Require((nonzero==42)==(scenario=="missing"))' in lifecycle and 'if (scenario=="missing") failure=ConfirmationEof.Code;' in lifecycle
    assert 'await Protocol(end,"after-ack")' in lifecycle and 'if (command=="after-ack") throw new InvalidDataException();' in lifecycle
    assert 'watch.Attempts==3 && !watch.Accepted && ContainedProcess.Outstanding && watch.RetainedExit' in lifecycle
    assert 'retained.ContainsKey(this) && !owned.IsClosed' in job and 'WaitForSingleObject(owned,1000)==0' in job
    assert 'await PersistentDenial(end)' in lifecycle and 'count==30' in lifecycle
    # WPF finds its fonts through windir. Without it no window with text opens.
    assert 'SystemRoot={root}\\0windir={root}\\0\\0"' in job
    # No console for anybody: its host would be one more process in the job.
    assert 'DetachedProcess=0x00000008;' in job and 'NoWindow' not in job and '0x08000000' not in job
    assert 'Heir!=null,Suspended|Extended|DetachedProcess|0x400,environment' in job and 'Require(outer || Heir==null);' in job
    assert 'Environment.GetEnvironment' not in job and 'Marshal.StringToHGlobalUni(block)' in job
    assert job.index('if (!member || failMembership)') < job.index('SuspendThread(thread)==1') < job.index('throw new MembershipFailure()') < job.index('ResumeCalls++;') < job.index('return ResumeThread(thread)==1;') < job.index('Require(release==null ? Supervisor.Release(leased,Thaw) : release(Thaw));')
    assert 'child.ResumeCalls==0' in lifecycle and 'child.SuspendedProof' in lifecycle
    assert 'byte[] header={1,8,0,0}' in channel and 'await pipe.SendBadHeader()' in lifecycle
    assert 'if (length is <1 or >Maximum) throw new FrameLength(length);' in channel
    assert 'catch (FrameLength ex) when (scenario=="raw" && ex.Length==2049)' in lifecycle
    assert 'catch (EndOfStreamException) when (scenario=="oversize")' in lifecycle
    assert 'await pipe.Receive()=="length rejected"' in lifecycle
    assert 'expired==expected && nonzero==failure' in lifecycle
    assert 'child.ExitCode==(expected!=null ? ContainedProcess.Forced : (failure ?? 0u))' in lifecycle
    assert '"timeout"=>Expiry.Exchange, "stop"=>Expiry.Stop, "done-hang"=>Expiry.Exit' in lifecycle
    assert 'exchanged ? Expiry.Exit : Expiry.Exchange' in channel
    assert 'onSuspended:command=="startup" ? Suspended : null' in lifecycle
    assert 'new[]{"parent","startup","running"}' in lifecycle
    assert 'outer.Child.Witnessed && outer.Child.Aborts==0 && outer.Cleared' in lifecycle
    witness=job.split('public async Task Witness(')[1].split('public void VerifyExit(')[0]
    assert 'Abort();' not in witness and 'TerminateJobObject' not in witness
    assert 'Math.Min(cutoff,long.Parse(evidence[1]))-250' in witness
    ordered=['OpenProcess(0x00101000,false,id)','IsProcessInJob(handle,job,out var inside) && inside',
             'Active()==2 && !Exited && WaitForSingleObject(handle,0)==258','TerminateProcess(process!,Crash)',
             'code==(crash ? Crash : 0u)','WaitForSingleObject(handle,0)==0',
             'GetExitCodeProcess(handle,out var descendant)','Active()==0 && Aborts==0','Witnessed=true']
    offsets=[witness.index(x) for x in ordered]
    assert offsets==sorted(offsets)
    assert 'bool terminated=!deferFirst && TerminateProcess(process,Forced)' in job
    assert 'DirectConfirmed=terminated && probe!=MembershipProbe.RejectResult' in job
    assert 'signaled && exitVerified && Environment.TickCount64<end' in job
    assert 'WaitForSingleObject(process,(uint)remaining)==0 && probe!=MembershipProbe.RejectWait' in job
    assert 'GetExitCodeProcess(process,out var actualCode) && actualCode==Forced' in job
    direct=job.split('if (DirectAttempt)')[1].split('}',1)[0]
    assert 'Cleared=DirectConfirmed && Exited && ExitCode==Forced' in direct and 'return;' in direct
    assert 'Active()' not in direct and 'Abort(' not in direct
    assert 'evidence[2]==stage' in witness and 'stage=="startup" ? "suspended" : "ready"' in witness
    assert 'parentExit>0 && parentExit<childExit' in witness
    assert 'while (Environment.TickCount64<cutoff)' in channel
    assert 'proof.Source is AbortSource.Cleanup or AbortSource.Early' in channel
    assert 'trigger.Invoked>=round.Cutoff &&' in lifecycle and 'trigger.Returned<round.Cutoff+750' in lifecycle
    assert 'trigger.Source==AbortSource.Stop && trigger.Registered>=stopAt' in lifecycle
    assert 'Abort(AbortSource.Cleanup,end)' in job
    assert 'ack && receipt && eof && failure==null' in lifecycle
    assert 'catch (SendLength error) when (error.Length==2049)' in lifecycle
    assert 'SenderProof(ack,receipt,eof,nonzero)==(scenario=="oversize")' in lifecycle
    assert 'RequireExitOrder(stage,parentExit,childExit);' in witness and 'if (!gotParent || !gotChild)' in witness
    assert 'parent FILETIME=' in job and 'descendant FILETIME=' in job
    assert 'new[]{100L,99L}' in lifecycle and 'count==26' in lifecycle
    assert 'if (DirectAttempt && !Cleared && process!=null)' in job
    assert 'new ExitWatch(process,job,deferFirst,denyAll)' in job and 'Require(!ExitWatch.Outstanding' in job
    watch=job.split('sealed class ExitWatch(')[1]
    assert 'OpenProcess' not in watch and 'GetProcessById' not in watch
    assert 'Attempts<3 && Environment.TickCount64<until' in watch and 'TerminateProcess(owned,Forced)' in watch
    assert 'verified=WaitForSingleObject(owned,0)==0 &&' in watch and 'GetExitCodeProcess(owned,out var code) && code==Forced' in watch
    assert watch.index('retained.TryAdd(this,0)')<watch.index('if (verified)')<watch.index('owned.Dispose()')<watch.index('retained.TryRemove')
    assert 'await NonMember(end,MembershipProbe.DelayedTermination)' in lifecycle and 'watch.Attempts==2 && watch.Accepted' in lifecycle
    assert 'public bool Stop() => Publish(AbortSource.Stop)' in channel and 'public bool Deadline() => Publish(AbortSource.Deadline)' in channel
    publish=channel.split('bool Publish(')[1].split('public void Dispose()')[0]
    assert publish.index('lock(gate)')<publish.index('closed || first!=null')<publish.index('long tick=clock()')<publish.index('tick<cutoff')<publish.index('Volatile.Write(ref first,new CancellationStamp(source,tick))')<publish.index('budget.CancelAsync()')
    assert 'source=AbortSource.' not in publish and 'proof.Source==AbortSource.Stop && (proof.Registered>=cutoff || proof.Invoked>=cutoff || proof.Returned>=cutoff)' in channel
    assert 'child.Abort(cause.Source,cutoff,cause.Tick)' in channel and 'registered ?? Environment.TickCount64' in job
    assert 'round.First==new CancellationStamp(trigger.Source,trigger.Registered)' in lifecycle
    assert 'entered.Wait(2000) && signals.First==expected' in lifecycle and 'observed==expected && signals.First==expected' in lifecycle
    assert lifecycle.index('received=await pipe.Receive()')<lifecycle.index('Require(received=="confirmed")')<lifecycle.index('await pipe.Send($"received:{received}:2049")')
    assert 'Require(await pipe.Receive()=="received:confirmed:2049")' in lifecycle
    assert 'new[]{"missing","wrong","eof","generic"}' in lifecycle and 'receipt==(scenario is "oversize" or "generic")' in lifecycle
    assert 'await Protocol(end,"early");' in lifecycle and 'count==17' in lifecycle

check_lifecycle(job,channel,lifecycle)
mutations=[
    (2,'if (command=="after-ack") throw','if (command is "after-ack" or "missing") throw'),
    (0,'long invoked=Environment.TickCount64;', 'long invoked=registration;'),
    (0,'long returned=Environment.TickCount64;', 'long returned=registration;'),
    (0,'source,registration,invoked,returned','source,registration,registration,returned'),
    (1,'proof.Invoked>=cutoff || ',''),
    (1,' || proof.Returned>=cutoff',''),
    (1,'proof.Invoked<cutoff','false'),
    (2,'trigger.Invoked<round.Cutoff && ',''),
    (2,'trigger.Invoked>=round.Cutoff+100','true'),
    (2,'rejected && !expired','true'),
    (2,'expired && !rejected','true'),
    (2,'throw new ConfirmationEof();','throw new InvalidDataException();'),
    (1,'return ConfirmationEof.Code;', 'return 3;'),
    (2,'nonzero==42','nonzero==3'),
    (2,'await Protocol(end,"after-ack");',''),
    (0,'!owned.IsClosed','true'),
    (2,' && watch.RetainedExit',''),
    (2,'await PersistentDenial(end);',''),
    (1,'long tick=clock();','long tick=clock(); source=AbortSource.Stop;'),
    (1,'proof.Registered>=cutoff','false'),
    (0,'RequireExitOrder(stage,parentExit,childExit);',''),
    (0,'!gotParent || !gotChild','false'),
    (0,'parent FILETIME=',''),
    (0,'descendant FILETIME=',''),
    (0,'!ExitWatch.Outstanding','true'),
    (0,'DirectAttempt && !Cleared && process!=null','false'),
    (0,'retained.TryAdd(this,0)',''),
    (0,'if (verified)','if (true)'),
    (0,'TerminateProcess(owned,Forced)','true'),
    (0,'verified=WaitForSingleObject(owned,0)==0','verified=true'),
    (0,'GetExitCodeProcess(owned,out var code) && code==Forced','true'),
    (0,'Attempts<3','true'),
    (0,'registered ?? Environment.TickCount64','Environment.TickCount64'),
    (1,'closed || first!=null','closed'),
    (1,'Publish(AbortSource.Stop)','Publish(AbortSource.Deadline)'),
    (1,'new CancellationStamp(source,tick)','new CancellationStamp(source,0)'),
    (1,'child.Abort(cause.Source,cutoff,cause.Tick)','child.Abort(cause.Source,cutoff)'),
    (2,'entered.Wait(2000)','true'),
    (2,'observed==expected','true'),
    (2,'Require(received=="confirmed");',''),
    (2,'received=await pipe.Receive()','var received="confirmed"'),
    (2,'Require(await pipe.Receive()=="received:confirmed:2049");',''),
    (2,'receipt && eof','eof'),
    (2,'failure==null','true'),
    (2,'watch.Attempts==2 && watch.Accepted','true'),
    (0,'signaled && exitVerified &&','true &&'),
    (0,'DirectConfirmed=terminated &&','DirectConfirmed=true &&'),
    (0,'WaitForSingleObject(process,(uint)remaining)==0','true'),
    (0,'actualCode==Forced','true'),
    (0,'Cleared=DirectConfirmed &&','Cleared=true &&'),
    (0,'evidence[2]==stage','true'),
    (0,'parentExit<childExit','true'),
    (1,'while (Environment.TickCount64<cutoff)','if (false)'),
    (1,'AbortSource.Cleanup or AbortSource.Early','AbortSource.Early'),
    (2,'trigger.Invoked>=round.Cutoff','true'),
    (2,'trigger.Registered>=stopAt','true'),
    (0,'Abort(AbortSource.Cleanup,end)','Abort(AbortSource.Deadline,end)'),
    (2,'ack && receipt && eof && failure==null','eof && failure==3'),
    (2,'catch (SendLength error)','catch (Exception error)'),
    (2,'await Protocol(end,"early");',''),
    (0,'DetachedProcess|0x400,environment','DetachedProcess,0'),
    (0,'DetachedProcess=0x00000008','DetachedProcess=0x08000000'),
    (0,'windir={root}\\0',''),
    (0,'Heir!=null,Suspended|Extended','true,Suspended|Extended'),
    (0,'if (!member || failMembership)','if (!member)'),
    (0,'SuspendThread(thread)==1','true'),
    (2,'child.ResumeCalls==0','true'),
    (1,'header={1,8,0,0}','header={0,8,0,0}'),
    (1,'throw new FrameLength(length)','throw new EndOfStreamException()'),
    (2,'ex.Length==2049','true'),
    (2,'scenario=="oversize") {','true) {'),
    (2,'nonzero==failure','true'),
    (2,'child.ExitCode==(expected','child.ExitCode!=(expected'),
    (1,'exchanged ? Expiry.Exit','exchanged ? Expiry.Exchange'),
    (2,'onSuspended:command=="startup"','onSuspended:false'),
    (0,'IsProcessInJob(handle,job,out var inside) && inside','true'),
    (0,'WaitForSingleObject(handle,0)==258','true'),
    (0,'TerminateProcess(process!,Crash)','true'),
    (0,'code==(crash ? Crash : 0u)','true'),
    (0,'WaitForSingleObject(handle,0)==0','true'),
    (0,'Active()==0 && Aborts==0','true'),
    (0,'Witnessed=true;','Abort(); Witnessed=true;'),
    (2,'outer.Child.Aborts==0','true'),
    (0,'Math.Min(cutoff,long.Parse(evidence[1]))-250','cutoff')
]
for index,old,new in mutations:
    files=[job,channel,lifecycle]
    assert old in files[index],old
    files[index]=files[index].replace(old,new)
    try: check_lifecycle(*files)
    except (AssertionError,ValueError): continue
    raise AssertionError(old)
print('Lifecycle source mutations rejected:',len(mutations))

# Independently anchor each report at its own failure exit. A redundant second
# call elsewhere is not evidence that the overflow path reports anything.
def diagnostic_exits(script):
    normalized=' '.join(script.split())
    report='if (lifecycle && errorLog.Count!=0) { try { Log(errorLog.LifecycleFault()); } catch(Exception) { } }'
    assert 'else if (errorLog.Count>256) stage="C43 stderr overflow";' in normalized
    assert 'reason=Snapshot(failure); '+report+' if (failureStage==ExitCheck)' in normalized
    assert 'Snapshot(new CheckFailure(0)); '+report+' } return result;' in normalized
    assert 'while (pipe.Read(discard,0,discard.Length)>0) { } throw new InvalidDataException();' in normalized
    assert '[CrossCheck]::OverflowProbe()' in normalized
if not (root.parent/'ci.ps1').exists():
    # A working copy without the cloud check. The cloud check itself pins this file.
    print('SKIPPED: no ci.ps1 here, so its diagnostics were not checked')
    raise SystemExit(0)
script=(root.parent/'ci.ps1').read_text()
diagnostic_exits(script)
for token,replacement in [('Log(errorLog.LifecycleFault());',''),('if (lifecycle && errorLog.Count!=0)','if (false)')]:
    hits=[m.start() for m in re.finditer(re.escape(token),script)]
    assert len(hits)==2
    for pos in hits:
        try: diagnostic_exits(script[:pos]+replacement+script[pos+len(token):])
        except AssertionError: continue
        raise AssertionError('missed diagnostic exit')
assert 'ReportOnce(error); Console.Error.WriteLine(error.Message); return 4;' in ' '.join(panel.split())
assert 'fault?.Remember(first)' in channel and 'finally { fault?.Collect(); }' in channel
assert 'FixtureFault.Publish(name,error);' in channel and '},fixture:true);' in lifecycle
assert 'FixtureFault.Publish(fixturePipe,failure); throw;' in panel
assert "name.Replace('|','_')" in panel and 'value.Length>(type ? 44 : 32)' in panel
print('Four independent diagnostic exit mutations rejected')

# Fail independently of delivery-only checks. Lock each live assertion, not just its tokens.
def gates(round_src, cases, ci, app):
    r,l,c,p=[' '.join(x.split()) for x in (round_src,cases,ci,app)]
    assert 'internal bool Remember(Exception error) { first??=error; return false; }' in r
    assert 'try { map=MemoryMappedFile.CreateNew(Key(name),Capacity); } catch (Exception error) { Record("Create",error); }' in r
    assert 'int n=view.ReadInt32(0); if (n is <1 or >250) { Record(n==0 ? "NoRecord" : "BadLength"); return; }' in r
    assert 'if (probe.Success) { var g=probe.Groups; Log($"FixtureProbe case=' in c
    assert 'internal FixtureFault(string name) { Reset();' in r
    assert 'void Reset() { first=null; remote=null; mapError=null; }' in r
    assert 'catch (Exception failure) { if (fixture) FixtureFault.Publish(name,failure); if (Refused==Refusal.None) Refused=Refusal.Exchange; return 3; }' in r
    assert r'return System.Text.RegularExpressions.Regex.IsMatch(name,@"\A[A-Za-z0-9_]{1,28}\z") ? name : "Unknown";' in r
    assert r'@"\AP\|([A-Za-z0-9_]{1,28})\|([A-Za-z0-9_]{1,28})\r\n"' in c
    for name in ('InvalidOperationException','OperationCanceledException'):
        assert f'Require(FixtureFault.Label(typeof({name}).FullName)=="{name}");' in l
    assert 'FixtureFault.ReportProbe(scenario,packet); throw;' in l
    assert r"var fields=packet.Split('\r')[0].Split('|');" in r
    assert r'|{fields[4]}|{fields[5]}' in r
    assert 'FixtureProbe case={g[1].Value} map={g[2].Value} hr=0x{g[3].Value} method={g[4].Value} caller={g[5].Value}' in c
    assert r.count('catch (Exception error) { Record(stage,error); }')==2
    assert 'string primary=Program.Packet(failure);' in r
    assert 'string fixture=Label(remote?.Split(\'|\')[1]);' in r
    assert r'return primary+"\r\nP|"+earlier+"|"+fixture;' in r
    assert 'Console.Error.WriteLine(FixtureFault.PacketFor(error));' in p
    assert 'value.Length>(type ? 44 : 32)' in p and 'value.Length<=16 ? value : "Unknown"' in p
    assert 'X8|Order|{error.HResult:X8}|Order|' in p and 'string name=type[' in r
    assert 'FixtureFault.Reset(); count++;' in l and l.count('FixtureFault.Reset();')==13
    assert l.count('FixtureFault.Reset(); count++;')==l.count('count++;')==12
    assert 'if (scenario is "nonzero" or "ok") {' in l
    assert 'Require(!injected.Remember(new PeerFailure(3)));' in l
    assert 'FixtureFault.Publish(id,new InvalidDataException()); injected.Collect();' in l
    assert 'Require(packet.StartsWith("X8|System.InvalidOperationException|",StringComparison.Ordinal) &&' in l
    assert r'packet.EndsWith("|Lifecycle.Require|Protocol.MoveNext\r\nP|PeerFailure|InvalidDataException",StringComparison.Ordinal));' in l
    assert 'previousRound={prior.Groups[1].Value} previousFixture={prior.Groups[2].Value}' in c
    assert 'first=counts.Active+"/"+counts.Total; Check(ExitCheck,counts.Active==0 && counts.Total==(lifecycle ? 30u : 1u)); Remaining("C47 completion budget");' in c
    assert 'if (!write.IsCompletedSuccessfully || !read.IsFaulted || read.Exception.InnerExceptions.Count!=1 || !(read.Exception.InnerException is InvalidDataException) || log.Count!=257) throw new InvalidOperationException("Pipe overflow probe failed");' in c
    assert 'if (!Task.WaitAll(new Task[]{read,write},5000)) throw new TimeoutException();' in c
    assert 'LifecycleTiming elapsedMs={elapsed} budgetMs=45000 remainingMs={45000-elapsed}' in c

sources=[channel,lifecycle,script,panel]
gates(*sources)
defects=[
 (0,'Record("Create",error);',''),
 (0,'Record(n==0 ? "NoRecord" : "BadLength");',''),
 (2,'if (probe.Success) {','if (false) {'),
 (0,'{1,28}','{1,24}'),
 (2,'{1,28}','{1,24}'),
 (1,'typeof(InvalidOperationException)','typeof(Exception)'),
 (1,'typeof(OperationCanceledException)','typeof(Exception)'),
 (1,'FixtureFault.ReportProbe(scenario,packet);',''),
 (0,'Record(stage,error);',''),
 (0,'fields[5]','fields[4]'),
 (0,'        Reset();',''),
 (0,'first??=error;\n        return false;','first??=error;\n        return true;'),
 (0,'if (fixture) FixtureFault.Publish(name,failure);',''),
 (0,'primary=Program.Packet(failure)','primary=remote ?? Program.Packet(first ?? failure)'),
 (0,'string fixture=Label(remote?.Split(\'|\')[1]);','string fixture="None";'),
 (1,'scenario is "nonzero" or "ok"','scenario=="ok"'),
 (1,'scenario is "nonzero" or "ok"','scenario=="nonzero"'),
 (1,'Require(packet.StartsWith','Require(true || packet.StartsWith'),
 (1,'injected.Collect();',''),
 (2,'if (!write.IsCompletedSuccessfully','if (false && !write.IsCompletedSuccessfully'),
 (2,'log.Count!=257','false'),
 (2,'counts.Active==0 && counts.Total','counts.Total'),
 (2,'counts.Total==(lifecycle ? 30u : 1u)','counts.Total>=(lifecycle ? 30u : 1u)'),
 (2,'counts.Total==(lifecycle ? 30u : 1u)','counts.Total==(lifecycle ? 31u : 2u)'),
 (2,'Check(ExitCheck,','if (false) Check(ExitCheck,'),
 (3,'FixtureFault.PacketFor(error)','Packet(error)')]
changes=0
for idx,old,new in defects+[(1,'FixtureFault.Reset();','')]:
    matches=list(re.finditer(re.escape(old),sources[idx]))
    assert matches,old
    for match in matches:
        altered=sources.copy()
        altered[idx]=sources[idx][:match.start()]+new+sources[idx][match.end():]
        try: gates(*altered)
        except AssertionError: changes+=1; continue
        raise AssertionError(old)
print('Additional diagnostic and accounting mutations rejected:',changes)
