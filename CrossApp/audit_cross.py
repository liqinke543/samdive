"""Offline source invariants and synthetic commit interleavings. Does not execute C#."""
from pathlib import Path
from itertools import permutations
import re
root=Path(__file__).resolve().parent
planner,windows,panel,tests=[(root/name).read_text() for name in
                            ('Planner.cs','WindowsDesk.cs','Program.cs','Regression.cs')]
observer=(root/'ObserverHost.cs').read_text()
assert 'SetForegroundWindow' not in windows+observer and '.SetValue(' not in windows+observer
assert 'System.Windows.Automation' not in windows
assert 'AutomationElement.IsPasswordProperty' in observer and 'GetCurrentPropertyValue(password,true)) is false' in observer
assert observer.count('info.Value')==1 and observer.index('fence.Invoke(()=>pattern.Current)') < observer.index('fence.Invoke(()=>info.Value)')
assert observer.count('fence.Invoke(')*2+2<=64
assert 'finally { check(); }' in planner and 'desk.Read(role,Guard)' in planner
assert 'desk.Revoke();' in planner and planner.count('if (!desk.Cleared) throw')==2
assert observer.index('AssignProcessToJobObject(container,child.SafeHandle)') < observer.index('IsProcessInJob(child.SafeHandle,container') < observer.index('stdin.WriteLine(JsonSerializer.Serialize(request))')
assert 'actual.Flags==limit.Flags' in observer and 'child.WaitForExit(750) && child.ExitCode==0' in observer
assert 'if (!Cleared) throw' in observer and 'GetNamedPipeServerProcessId(GetStdHandle(-10)' in observer
assert 'if (count!=45)' in tests and 'desk.Values!=0' in tests and 'cell.Serialized' in tests
assert 'ObserverHost' not in tests+planner
assert panel.index('if (args is ["--test"])') < panel.index('if (args is ["--observe"])')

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
