"""Source checks by default. --package-pri additionally validates a local unpacked MSIX."""
from pathlib import Path
import re, xml.etree.ElementTree as ET
for ext in ('*.props','*.csproj','*.xaml','*.xml'):
    for path in Path('.').rglob(ext):
        if 'build' not in path.parts and 'obj' not in path.parts:
            ET.parse(path)
view=Path('App/Desk.xaml').read_text()
code=Path('App/Desk.xaml.cs').read_text()
# WinUI generates a field for each x:Name and connector members on the same partial class.
names=re.findall(r'x:Name="(\w+)"',view)
generated={'Connect','InitializeComponent','GetBindingConnector','Bindings','_contentLoaded'}
assert len(names)==len(set(names)) and not generated.intersection(names),generated.intersection(names)
assert 'x:Name="CheckServiceButton" Click="Probe"' in view
assert 'CheckServiceButton.IsEnabled=s.Editable && s.Target!=Service.Compatible;' in code
handlers=re.findall(r'(?:Click|KeyDown|TextChanged|PasswordChanged)="(\w+)"',view)
assert len(handlers)>=15
for name in handlers:
    assert re.search(r'void '+name+r'\(',code),name
source='\n'.join(p.read_text() for root in ['Core','App','Pilot'] for p in Path(root).glob('*.cs'))
for symbol in ['SendInput','mouse_event','keybd_event','CreateForMonitor','FromPrimaryMonitor','GetDesktopWindow','Console.Write','File.Write','Trace.Write','WebView','Clipboard','SENSITIVE-TEST-987']:
    assert symbol not in source,symbol
assert re.findall(r'https?://[^"]+',source)==['https://api.deepseek.com/']
assert 'AllowAutoRedirect=false' in source
assert source.count('session.StartCapture()')==1 and source.count('engine.SetInputToDefaultAudioDevice()')==1
assert 'GetWindowDisplayAffinity' in source and 'GetForegroundWindow()!=owner' in source
assert 'Trial.IsChecked==true' in source
assert 'shell_environment_policy.inherit' in source
implementation=re.sub(r'//[^\n]*','',source)
assert 'policy?.Verify()' in implementation and 'Isolation.Unavailable' in implementation
assert 'd.ExtraNetwork' in implementation and 'd.Hooks' in implementation and 'd.Mcp' in implementation
# The key is held only as a system credential reference, inside the locker class.
core='\n'.join(p.read_text() for p in Path('Core').glob('*.cs'))
desktop=Path('App/Desktop.cs').read_text()
locker=desktop[desktop.index('public sealed class Locker'):desktop.index('public sealed class Dictation')]
assert 'PasswordVault' not in core and 'PasswordVault' not in code and 'PasswordVault' not in desktop.replace(locker,'')
assert source.count('LocalSettings')==1 and 'LocalSettings' in locker and 'Guid.NewGuid()' in locker
for symbol in ['File.Create','File.Append','File.Open(','StreamWriter','Registry','SetEnvironmentVariable','LocalFolder','RoamingSettings','Debug.Write','ToastNotification']:
    assert symbol not in source,symbol
assert code.count('Key.Password')==3 and code.count('keys.Save(')==1 and code.count('keys.Take()')==2 and code.count('keys.Remove()')==1
assert 'Password' not in core and code.count('TakeKey()')==2
ring=Path('Core/Keyring.cs').read_text()
assert 'x.User==owner' in ring and ring.count('vault.Reveal(')==1 and ring.count('vault.Remove(')==2 and 'Revision++' in ring
# Exact static event table. Dynamic subscriptions are listed separately.
table=sorted(re.findall(r'(Click|PreviewKeyDown|KeyDown|TextChanged|PasswordChanged)="(\w+)"',view))
assert table==sorted([('PreviewKeyDown','Takeover'),('KeyDown','Keys'),('TextChanged','Edited'),('PasswordChanged','KeyEdited')]+[('Click',n) for n in
    'ChangeKey Startup Fold Example Talk Submit LaunchPilot Reject Approve Probe SaveKey ForgetKey DiscardKey Enumerate Preview Arm Unshare Toggle Stop Quit'.split()]),table
# No other static event attribute exists, and the credential controls are bound by identity.
assert len(re.findall(r' (\w+)="(\w+)"',view))>=len(table) and sorted(set(re.findall(r' (\w*(?:Click|Changed|Down|Up|Pressed|Tapped|Focus|Loaded|Checked|Closed|Opened))="',view)))==['Click','KeyDown','PasswordChanged','PreviewKeyDown','TextChanged']
for control in ['x:Name="Save" Click="SaveKey"','x:Name="Forget" Click="ForgetKey"','x:Name="Abandon" Click="DiscardKey"','x:Name="CheckServiceButton" Click="Probe"']:
    assert view.count(control)==1,control
assert re.search(r'<PasswordBox x:Name="Key" [^>]*PasswordChanged="KeyEdited"/>',view) and view.count('<PasswordBox')==1
for dynamic in ['Model.SelectionChanged+=Switch','WindowsList.SelectionChanged+=','Draft.PreviewKeyDown+=Keys','UIElement.PointerPressedEvent','Trial.Unchecked+=','timer.Tick+=','SystemEvents.SessionSwitch+=Lock','tray.DoubleClick+=']:
    assert code.count(dynamic)==1,dynamic
# One identity for every asynchronous interface update: request round, conversation, draft version.
for stale in ['s.Epoch==id','id!=s.Epoch','id==s.Epoch','s.Last==','before==s.Epoch','Failure(','timeout.Token.ThrowIfCancellationRequested']:
    assert stale not in code,stale
methods=re.split(r'\n    (?=async void )',code)[1:]
assert len(methods)==6
for body in methods:
    body=body[:body.index('\n    }')]
    assert 's.Mark()' in body,body[:40]
    guarded=False
    for line in body[body.index('await '):].split('\n'):
        # After each await the stamp must be checked again before a note or a state change.
        if 'await ' in line: guarded=False
        if ('Render("' in line or 'Reset(Phase' in line or 'Render(s.State' in line) and 'Render(); return;' not in line:
            assert guarded or 's.Current(at)' in line or line.strip().startswith('s.Switch(choice)'),line
        if 'if(!s.Current(at)) return;' in line or ').Current) { Render(); return; }' in line or 'if(!s.Current(at)) { Finish(at,null,caps); return; }' in line: guarded=True
session=Path('Core/Session.cs').read_text()
assert 'if(!Current(at)) return new(false,late);' in session and 'string late=quiet && was==Result.Unknown && ' in session and session.count('Revision==sent')==2 and 'ReferenceEquals(used,Capabilities)' in session
assert 'History.Text=s.Ledger' in code and 'x:Name="History"' in view
# A definite HTTP refusal never depends on reading its body.
api=Path('Core/DeepSeek.cs').read_text()
assert 'ReadAsStringAsync(token)).Contains' not in api and 'await Peek(result.Content,token)' in api and 'catch { return ""; }' in api
# The sending identity is the saved and checked key: a key that was typed but
# not saved blocks checking and sending, and the stored key is not read meanwhile.
def member(text,head):
    start=text.index(head)
    return text[start:text.index('\n    }',start)]
assert member(code,'async void Probe(').index('if(Unsaved) { Render(UnsavedNote); return; }')<member(code,'async void Probe(').index('s.Begin(')
assert member(code,'async void Submit(').index('if(Unsaved) { if(s.Editable) Render(UnsavedNote); return; }')<member(code,'async void Submit(').index('s.Submit(')
assert '&& !Unsaved;' in code[code.index('void UpdateSend()'):code.index('bool Unsaved=>')] and 'if(Unsaved) CheckServiceButton.IsEnabled=false;' in code
assert 'bool Unsaved=>s.Target==Service.DeepSeek && keys.Pending;' in code and code.count('keys.Typed()')==1 and code.count('keys.Discard()')==1
assert 'keys.Discard()' in member(code,'void DiscardKey(') and code.count('.Password')==4 and 'box.Password.Length>0' in code
assert ring.index('if(!Pending && !Doubt) {')<ring.index('vault.Reveal(') and ring.count('Pending=false')==2 and ring.count('Pending=true')==1
# A save writes and confirms the new entry and switches the pointer before any older entry is
# removed. The failure path withdraws only the entry it created.
save=ring[ring.index('public Saved Save('):ring.index('public int Remove(')]
assert save.index('vault.Add(fresh,value)')<save.index('.Count(x=>x==fresh)!=1')<save.index('vault.Activate(fresh.User)')<save.index('vault.Active!=fresh.User')<save.index('Sweep(older,')<save.rindex('Commit();')<save.index('Pending=false')
failed=save[save.index('} catch {'):save.index('        // The new key is in use.')]
assert save.count('Sweep(')==1 and 'vault.Remove(fresh)' in failed and 'older' not in failed and 'vault.Activate(previous)' in failed and ring.count('vault.Add(')==1
assert 'Slot(x.User,owner)' in ring and 'Slot(slot,owner)' in ring and ring.index('vault.Activate(null)')<ring.index('if(vault.Active!=null) throw')<ring.index('Sweep(mine,')
# Ownership needs the exact name form and the private record. A lookalike name is foreign.
assert 'static bool Hex(string text)=>text.Length==32 && text.All(c=>c is >=\'0\' and <=\'9\' or >=\'a\' and <=\'f\');' in ring
assert 'Hex(owner) && user.Length==65 &&\n        user.StartsWith(owner+".",StringComparison.Ordinal) && Hex(user[33..]);' in ring
assert 'Slot(x.User,owner) && enlisted.Contains(x.User))' in ring and 'bool known=owner!=null && Hex(owner);' in ring and ring.count('.StartsWith(')==1
assert save.index('if(!Hex(owner)) throw')<save.index('vault.Enlist(name);')<save.index('if(!vault.Enlisted.Contains(name)) throw')<save.index('vault.Add(fresh,value)')
# The new entry is withdrawn only on proof that the pointer does not name it, and its record
# only once the entry is gone. Without that proof nothing is deleted and nothing is read.
assert failed.index('bool restored=!switching;')<failed.index('try { restored=vault.Active==previous; } catch { }')<failed.index('if(!restored) Doubt=true;\n            else if(fresh!=null) {')<failed.index('vault.Remove(fresh)')<failed.index('if(!vault.List().Any(x=>x==fresh)) vault.Delist(fresh.User);')
assert ring.count('Doubt=true')==1 and ring.count('blocked=false')==1 and ring.count('Commit();')==3 and 'return Doubt ? State.Ambiguous :' in ring and ring.count('vault.Delist(')==2
begin=member(ring,'bool BeginChange(')
commit=member(ring,'void Commit(')
remove=member(ring,'public int Remove(')
assert begin.index('prior |= vault.Unresolved;')<begin.index('vault.Unresolved=true;')<begin.index('if(!vault.Unresolved) throw')
assert commit.index('vault.Unresolved=false;')<commit.index('if(vault.Unresolved) throw')<commit.index('vault.Unresolved=true;')<commit.index('blocked=false;')
assert ring.count('vault.Unresolved=false;')==1 and 'return blocked || vault.Unresolved;' in ring
assert save.index('BeginChange();')<save.index('vault.Claim()')<save.index('Prune(owner,older)')<save.index('vault.Enlisted.Count>=Capacity')<save.index('vault.Enlist(name)')
assert 'if(restored && !prior) Commit();' in failed
assert remove.index('BeginChange();')<remove.index('Mine(owner)')<remove.index('vault.Activate(null)')<remove.index('Sweep(mine,')<remove.index('Prune(owner,remaining)')<remove.index('Commit();')
assert 'if(vault.List().Any(x=>x.Resource==Resource && x.User==user)) throw' in ring
assert 'public const int Capacity=16;' in ring and 'list.Count>Keyring.Capacity' in locker
assert 'Settings()[Journal]=value;' in locker and 'marker is bool flag ? flag : throw' in locker
assert 'catch' not in locker and 'store.ContainsKey(Pointer) || store.ContainsKey(Record)' in locker
assert code.count('keys.CanDeliver()')==2 and 'Current(Mine(owner),owner)?.User==readSlot && !Doubt' in ring
assert 'try { vault.Remove(entry); removed++; } catch { complete=false; continue; }' in ring
assert 'store[Pointer]=user' in locker and 'if(!Keyring.Slot(user,Owner) || !Enlisted.Contains(user)) throw' in locker and locker.count('store[')==3
assert locker.count('Keyring.Slot(')==3 and 'store[Record]=string.Join' in locker and 'Uri.IsHexDigit' not in source
# Only the locker touches the system credential API, in every desktop project.
for path in [p for root in ['App','Pilot','Core'] for p in Path(root).rglob('*.cs') if 'obj' not in p.parts and 'bin' not in p.parts]:
    text=path.read_text()
    for symbol in ['PasswordVault','PasswordCredential','RetrievePassword','CredRead','CredWrite']:
        assert symbol not in (text.replace(locker,'') if path.name=='Desktop.cs' else text),(path,symbol)
assert locker.count('RetrievePassword')==1 and locker.count('.Password')==1 and source.count('Windows.Security.Credentials')==1 and 'using Windows.Security.Credentials;' in desktop
# A refusal is recorded on the request before its body is read, and a halt honours it.
assert api.index('if(rejected) refuse?.Invoke();')<api.index('await Peek(result.Content,token)') and api.count('request.Refuse')==1
halt=session[session.index('public void Halt('):session.index('public void Switch(')]
assert halt.index('if(active?.Refused==true) Settle(Epoch,Result.Rejected);')<halt.index('history[Epoch]=(Target,entered?Result.Unknown:Result.Unsent)')<halt.index('Draft="";')
assert 'kept.Revision==Revision && draft.Length==0' in session and 'kept.Conversation==Conversation' in session and 'withdrawn=null;\n        Reply=""' in session
# One account generation from issue to completion. A key or service change starts a new one;
# nothing issued before is current afterwards and no withdrawn text crosses over.
assert 'record struct Stamp(long Conversation,long Epoch,long Draft,long Account);' in session and 'public Stamp Mark()=>new(Conversation,Epoch,Revision,Account);' in session
assert 'at.Conversation==Conversation && at.Epoch==Epoch && at.Draft==Revision && at.Account==Account;' in session
assert 'kept.Conversation==Conversation && kept.Account==Account && kept.Service==Target &&\n               row.Service==Target && kept.Revision==Revision' in session
assert 'public void Rekey() { Account++; Capabilities=null; withdrawn=null; closed=null; }' in session and session.count('Account++')==2
assert 'Halt(Phase.Stopped);\n        Account++; withdrawn=null; closed=null;' in session
assert 'bool quiet=closed is {} last && last.Id==at.Epoch && last.Epoch==Epoch && last.Revision==Revision && last.Account==Account && at.Account==Account && at.Conversation==Conversation;' in session
assert session.count('quiet')==3 and 'withdrawn=Outcome(Epoch)==Result.Unknown ? (Epoch,text,Revision,Conversation,Account,Target) : null;' in session
assert code.count('s.Rekey();')==2 and 's.Invalidate()' not in code and 's.Rekey();' in member(code,'void SaveKey(') and 's.Rekey();' in member(code,'void ForgetKey(')
assert member(code,'void SaveKey(').index('s.Rekey();')<member(code,'void SaveKey(').index('keys.Save(value)') and member(code,'void ForgetKey(').index('s.Rekey();')<member(code,'void ForgetKey(').index('keys.Remove()')
assert code.count('keys.Revision==version')==2 and 'keys.Doubt?' in member(code,'void SaveKey(')
# A frame buffer always travels inside its lease and is swept when the window closes.
freeze=Path('App/Freeze.cs').read_text()
assert 'Task<FrameLease> One(' in freeze and 'return owned.Pass();' in freeze and 'byte[]> One(' not in freeze and 'return bytes' not in freeze
assert 'using var owned=await Freeze.One(selected,token);' in code and code.count('owned.Transfer()')==1
leave=member(code,'void Leave(')
# Closing sweeps the frames whatever else fails, and refuses every frame that arrives later.
assert leave.index('try { timer.Stop(); Clear(); }\n        finally { FrameLease.Sweep(true); }')<leave.index('tray.Dispose()')<leave.index('Close();') and code.count('FrameLease.Sweep(')==1
lease=Path('Core/Isolation.cs').read_text()
assert 'new FrameLease(' not in code and 'lock(live) { late=shut; if(!late) live.Add(this); }' in lease and 'if(late) { released=1; Array.Clear(bytes); }' in lease
assert 'lock(live) { if(final) shut=true; pending=live.ToArray(); }' in lease and 'internal static void Reopen()' in lease and 'Reopen' not in source.replace(lease,'')
# The session takes a frame only from a lease that still holds it.
preview=member(code,'async void Preview(')
assert preview.index('if(!owned.Transfer()) throw new InvalidOperationException();')<preview.index('s.Preview(id,selected.H,png);')
# The gate DLL is verified before it is mapped and is never found by name.
gate=Path('Core/Gate.cs').read_text()
assert 'DllImport("SamdiveGate"' not in source and source.count('NativeLibrary.Load(')==1
assert gate.index('Acceptable(image,')<gate.index('NativeLibrary.Load(path)') and 'FileShare.Read' in gate and 'AppContext.BaseDirectory' in gate
assert 'GateHash' in Path('Core/Core.csproj').read_text() and "'$(GateHash)'==''" in Path('App/Samdive.csproj').read_text()
# Lock preparation and invalid input stop before any compiler, test program or DLL build.
script=Path('build.ps1').read_text()
first=script.index('Invoke-Checked cl')
assert script.index('Assert-PreviousVersion $PreviousVersion')<script.index('Assert-OfflineFeed $OfflineFeed')<script.index('if ($PrepareLocks) {')<first
prepare=script[script.index('if ($PrepareLocks) {'):first]
assert prepare.count('Invoke-Checked')==1 and "'restore'" in prepare and 'return' in prepare and script.count('$PrepareLocks')==2
assert script.index('--gate-default')<script.index("Invoke-Checked dotnet @($test,") and '--gate-refused' in script
# The Windows SDK tools are located after the lock-only branch and before anything is created
# or built. The block is found by its own first and last statements and must be the reviewed
# text, byte for byte.
import hashlib
opening='$pf86 = [Environment]::GetFolderPath([Environment+SpecialFolder]::ProgramFilesX86)\n'
closing='    Write-Output "Windows SDK tool: $expected ($($paths.Count) matching entries)"\n}\n'
assert script.count(opening)==1 and script.count(closing)==1
sdk=script[script.index(opening):script.index(closing)+len(closing)]
assert hashlib.sha256(sdk.encode()).hexdigest()=='58da5a8e51fba2775ca56518d76f4d55f48a7760193573e455d3b10e7394d640'
assert script.index('    return\n}\n')<script.index(opening)<script.index(closing)<script.index('New-Item -ItemType Directory')<first
assert script.count('$env:Path = "$sdkBin;$env:Path"')==1 and 'Invoke-Checked' not in sdk
# The same properties stated one by one, so they hold even if the reviewed text is replaced.
for part in ["[version]$_.Name -ge [version]'10.0.26100.0'",'Sort-Object { [version]$_.Name } -Descending',"$bin = Join-Path $versionDir.FullName 'x64'",
    "foreach ($toolName in 'MakePri.exe','MakeAppx.exe') {",'[StringComparer]::OrdinalIgnoreCase.Equals($canonical, $actual)',"if ($first.CommandType -ne 'Application') {",
    '$commands = @(Get-Command -Name $toolName -CommandType Application -All -ErrorAction Stop)','if (!(Test-SdkToolPaths $expected $paths)) {','(Test-SdkToolPaths $expected @($wrong, $expected)) -or']:
    assert sdk.count(part)==1,part
# Signing runs the tool from that same SDK directory by absolute path, checked before any build.
signing="$signTool=Join-Path $sdkBin 'SignTool.exe'\nif ($Thumbprint -and !(Test-Path -LiteralPath $signTool -PathType Leaf)) { throw"
assert script.index(closing)<script.index(signing)<script.index('New-Item -ItemType Directory') and script.count('SignTool.exe')==2 and script.count('$signTool')==4
# One artifacts path per command line, and a repeated option is refused before the tool starts.
assert script.count('$artifacts')==3 and "'--source',$OfflineFeed)\n" in script and "(@('restore',$project)+$restore+$artifacts)" in script
assert '$common=@("-p:GateFile=$gate","-p:GateHash=$gateHash")+$artifacts' in script and "$restore+=$common+'--locked-mode'" in script
assert script.index('    Assert-UniqueOptions $Arguments\n')<script.index('    & $Tool @Arguments\n') and script.count('& $Tool @Arguments')==1
# Resource digests: taken after publish, checked against the build candidates, and compared
# again right before packing and after unpacking.
taken=script.index('$resources=Get-ResourceDigests $stage')
assert script.index('Assert-Payload $stage')<taken<script.index('Assert-ResourceCandidates $resources "$PSScriptRoot/$run/artifacts"')<script.index("Assert-SameResources $resources (Get-ResourceDigests $stage) 'before packing'")<script.index("Invoke-Checked MakeAppx.exe @('pack'")
assert script.index("Invoke-Checked MakeAppx.exe @('unpack'")<script.index('Assert-Payload "$run/check"')<script.index('''Assert-SameResources $resources (Get-ResourceDigests "$run/check") 'after unpacking''' )<script.index('if ($Thumbprint) {')
assert script.count('$resources=')==1
checks=Path('PackageChecks.ps1').read_text()
for function in ['Assert-Payload','Assert-OfflineFeed','Assert-PreviousVersion','Assert-UniqueOptions','Get-ResourceDigests','Assert-SameResources','Get-ArtifactSegments','Assert-ResourceCandidates']:
    assert checks.count('function '+function+'(')==1,function
assert "if ($PreviousVersion -lt [version]'0.1.0.0' -or $PreviousVersion.Major -gt 65535" in checks
assert '$generated.Count -ne 1' in checks and "-ne $Published[$name]" in checks and "-ne $Published['resources.pri']" in checks
# A page copied back into the pri work directory is compared but never counts as a build output.
# Only the application's own bin or obj directory does, by real path under the artifacts directory.
assert "$copied=@($segments | Where-Object { $_ -like 'pri-*' }).Count -ne 0" in checks and 'if ($independent -eq 0) { throw' in checks
assert "if (!$copied -and $segments.Count -ge 3 -and ($segments[0] -eq 'bin' -or $segments[0] -eq 'obj') -and $segments[1] -eq 'Samdive') { $independent++ }" in checks
assert "$segments.Count -ge 4 -and $segments[0] -eq 'obj' -and $segments[1] -eq 'Samdive' -and $segments[-2] -like 'pri-*' })" in checks
assert "!$full.StartsWith($root,[StringComparison]::OrdinalIgnoreCase) -or '\\/'.IndexOf($full[$root.Length]) -lt 0) { throw" in checks and checks.count('Get-ArtifactSegments $Artifacts ')==2
assert 'E3B0C44298FC1C149AFBF4C8996FB92427AE41E4649B934CA495991B7852B855' in checks and 'if ($Expected[$name] -ne $Actual[$name])' in checks
# Signing and every earlier packaging assertion are still in place.
for kept in ["Invoke-Checked $signTool @('sign','/fd','SHA256','/sha1',$Thumbprint,\"$run/Samdive.msix\")","Invoke-Checked $signTool @('verify','/pa',\"$run/Samdive.msix\")",
    "} else { throw 'Unsigned intermediate only. No deployment.' }","throw 'DLL hash mismatch'","throw 'Packed gate mismatch'",'throw "Wrong identity $field"',
    "if ($PreviousVersion -lt [version]'0.1.0.0' -or $PreviousVersion.Build -ge 65535) { throw 'Invalid previous version' }",'& "$PSScriptRoot/Tests/Package.Tests.ps1"',
    'Export-Csv "$run/files.csv" -NoTypeInformation','Get-FileHash "$run/Samdive.msix" -Algorithm SHA256',"foreach ($case in @('default','missing','altered')) {"]:
    assert script.count(kept)==1,kept
assert script.index('if ($Thumbprint) {')<script.index("@('sign'")<script.index("@('verify'")<script.index('Export-Csv')
tests=Path('Tests/Build.Tests.ps1').read_text()+Path('Tests/Package.Tests.ps1').read_text()
for case in ['only the copied-back','page only at','divergent copy','index generated elsewhere','sibling with the same prefix',"'0.0.0.0','0.0.9.0'","'--artifacts-path','--source','--use-lock-file'",'two generated indexes','index from another candidate path','divergent page candidate','changed after unpacking','changed before packing']:
    assert case in tests,case
# Codex and UI Automation stay closed in production.
assert code.count('Isolation.Unavailable')==1 and 'Inspect(' not in code and 'new Attempt(' not in source.replace(core,'') and 'Process.Start(' not in core
assert 'IsEnabled="False" Content="动作试点' in view and 'if(s.State==Phase.Approval) Reset(Phase.Ready,"动作执行未开放，请手动切页");' in code
assert 'throw new ServiceError(Fault.Isolation);\n    }\n    public Stdio(StringReader synthetic' in Path('Core/Codex.cs').read_text()
assert 'using var owned=new FrameLease' in implementation
assert 'accepted.Task.WaitAsync' not in implementation
manifest=ET.parse('AppxManifest.xml')
assert {x.attrib['Name'] for x in manifest.find('{*}Capabilities')}=={'microphone','runFullTrust'}

# CI and the offline packager both consume the App publish directory directly.
app=Path('App/Samdive.csproj').read_text()
pri=ET.fromstring(app).find("Target[@Name='PublishSamdiveResources']")
assert pri is not None and pri.get('AfterTargets')=='Publish'
assert [i.get('Include') for i in pri.findall('ItemGroup/_AppXbf')]==['App.xbf','Desk.xbf']
copies=[(i.get('SourceFiles'),i.get('DestinationFolder')) for i in pri.findall('Copy')]
assert ("@(_AppXbf->'$(PublishDir)%(Identity)')",r'$(_PriWork)\files') in copies
assert (r'$(_PriWork)\resources.pri','$(PublishDir)') in copies
commands=[i.get('Command') for i in pri.findall('Exec')]
assert len(commands)==3 and ' createconfig ' in commands[0]
assert ' new /pr "$(_PriWork)\\files"' in commands[1] and '/in "$(_PriIdentity)"' in commands[1]
assert ' dump /if "$(PublishDir)resources.pri"' in commands[2]
assert any('NamedResource' in i.get('Query','') for i in pri.findall('XmlPeek'))
assert any('_IndexedXbf' in i.get('Condition','') for i in pri.findall('Error'))
assert "'resources.pri','App.xbf','Desk.xbf'" in Path('PackageChecks.ps1').read_text()
print('XML parsed,',len(handlers),'UI handlers found, static boundary checks passed')

# Anchors from the independently signed runtime packages and test5 reference
# (run 52764346926). Never derive these from the package under test.
import io,json,subprocess,sys,zipfile
FRAMEWORK={
    'Microsoft.UI.Xaml.Controls.pri':(1258296,'70b313c42920a82e31abb988a4fdb3c5d9df55a17ac3d6f0c6e8c1994a66d46e'),
    'Microsoft.UI.pri':(101520,'41249d80516b70abb9d358f45b757aaa0bda48b2d3f203bb7153c3c306dac145'),
    'Microsoft.WindowsAppRuntime.pri':(8648,'5fb5d93875efaf28a5321483aa977598b72ea0f887c895fa30460f881ba9603e')}
PATHS='1edfe5a402b3ffdc90f6515a77132239fbf02a4b4a4ae884482552005534722a'
IDENTITY='Samdive.Windows.Test'
ROOTS=['Files','Microsoft.UI','Microsoft.UI.Xaml','Microsoft.WindowsAppRuntime']
PAGES={('Files','App.xbf'),('Files','Desk.xbf')}
assert manifest.find('{*}Identity').get('Version')=='0.1.4.0'
for filename in FRAMEWORK:
    assert copies.count(('$(PublishDir)'+filename,r'$(_PriWork)\files'))==1
# The supervisor cases run once, whatever the two suites before them gave, and a failure stops the job.
check=Path('ci.ps1').read_text()
runner=Path('CrossApp/supervise.ps1').read_text()
assert check.count('CrossApp/supervise.ps1')==1
assert check.index('CrossCheck lifecycle FAILED')<check.index('CrossApp/supervise.ps1')<check.index("throw 'CrossApp suite failure'")
assert check.index('CrossApp/supervise.ps1')<check.index('$supervisorOK = $true')<check.index("if (!$supervisorOK) { throw 'Supervisor suite failure' }")
assert "if ($admin) { throw" in runner and '::Run($token,$Folder,$block,300000,[string[]]$cases,$PSScriptRoot)' in runner
assert 'catch { Write-Output "Supervisor cases FAILED" }' in check and 'Exception.Message' not in check[check.index('CrossApp/supervise.ps1'):]
gates=['$result.Late','$result.Code -ne 0','$result.ErrorBytes -ne 0','$result.Unread','$result.Left -ne 0','!$result.Story.Clean','$result.Story.WatchFailed','!$result.Story.Watched']
def runs(text):
    order=lambda *parts:[text.index(x) for x in parts]==sorted(text.index(x) for x in parts)
    for gate in gates: assert text.count('    if ('+gate+") { '")==1,gate
    # Late and left over are fixed once, before anything is cleared up.
    assert order('if ($result.Left -ne 0)',"if ($wrong.Count -ne 0) { throw 'Supervisor cases did not pass' }","    throw 'Supervisor cases did not pass'\n}\n")
    assert order('uint wait=rest<=0 ? 258u : WaitForSingleObject(process,(uint)rest);','result.Late=wait!=0 || result.Milliseconds>limit;',
                 'result.Left=Counts(job).Active;','TerminateJobObject(job,91)','read=Task.WaitAll(readers,5000);','result.Unread=!read;')
    assert text.count('result.Late=')==text.count('result.Left=')==text.count('Counts(job).Active;')==1 and 'grace' not in text
    # Every case once, in order, and nothing behind the count.
    assert 'passed && begun==cases.Length && ended==cases.Length && Failed==0 && Foreign==0 && Disordered==0 && !Cut && Watched;' in text
    # The watch behind the cases: a failure of it is kept by itself, and it is summed up once.
    assert 'public bool Watched => Sums==1 && counted && !WatchFailed;' in text and text.count('WatchFailed=true;')==1 and 'WatchFailed=false' not in text
    assert order('public void Take(string line) {','if (line=="WATCH FAIL") WatchFailed=true;','if (line.StartsWith("WATCH ",StringComparison.Ordinal) && Watch(line)) return;','if (passed) { Wrong(); return; }')
    assert order('if (passed) { Wrong(); return; }','if (begun!=ended || begun>=cases.Length || cases[begun]!=match.Groups[1].Value) { Wrong(); return; }',
                 'if (begun!=ended+1 || cases[ended]!=match.Groups[1].Value) { Wrong(); return; }','if (ended!=cases.Length || Failed!=0 ||','            Stray();\n        }')
    assert '$cases.Count -ne 104' in text
    # Nothing raw in the public log.
    assert '.Message' not in text and 'StackTrace' not in text and 'ReadLine(' not in text and 'ReadToEnd' not in text
    assert text.count('Console.WriteLine(')==3 and 'Console.WriteLine("SUP | "+text)' in text and 'result.ErrorBytes+=count;' in text
    assert 'const int longest=600,most=512*1024;' in text
runs(runner)
for old,new in [('uint wait=rest<=0 ? 258u : ','uint wait='),(' || result.Milliseconds>limit',''),('result.Left=Counts(job).Active;','Thread.Sleep(200); result.Left=Counts(job).Active; result.Left=0;'),
                ('    if ($result.Left -ne 0) {','    if ($false) {'),(' && Foreign==0',''),(' && !Cut && Watched;',' && !Cut;'),(' && !WatchFailed;',';'),('            if (line=="WATCH FAIL") WatchFailed=true;\n',''),
                ("    if ($result.Story.WatchFailed) { 'the watch failed' }\n",''),('Sums==1 && counted','counted'),(' && Disordered==0',''),('ended==cases.Length && Failed==0','Failed==0'),
                ('            Stray();\n        }','            Print(line);\n        }'),('if (passed) { Wrong(); return; }','')]:
    assert old in runner,old
    try: runs(runner.replace(old,new,1))
    except (AssertionError,ValueError): continue
    raise AssertionError((old,new))
listed=re.findall(r'Of\("(\w+)","([a-z0-9-]+)"',Path('CrossApp/Suite.cs').read_text())
assert len(listed)==104==len(set(listed)) and all(re.fullmatch('[0-9RS]{1,4}',x) and len(y)<=40 for x,y in listed)
for driver in [script,Path('ci.ps1').read_text()]:
    call="Invoke-Checked python @('-I','-B','-X','utf8','Tests/audit.py','--package-pri',$run,$sdkBin,$env:NUGET_PACKAGES)"
    assert driver.count(call)==1 and driver.index("'after unpacking'")<driver.index(call)<driver.index("throw 'Packed gate mismatch'")
    assert "if ($manifest.Package.Identity.Version -cne '0.1.4.0')" in driver
assert '$verifyTool=$Tool\n        & $verifyTool @Arguments 1> $stdout 2> $stderr\n        $exitCode=$LASTEXITCODE' in script
assert 'if ($null -eq $exitCode -or $exitCode -ne 0) { throw' in script
assert code.count('rootLoaded=true')==1 and 'Root.Loaded+=(_,_)=>rootLoaded=true;' in code
assert 'if(msg==0x84D5 && w==0x5344 && l==0x0104) return rootLoaded ? 0x4C44 : 0;' in code

def require(ok,reason):
    if not ok:raise ValueError(reason)

def graph(root,pages):
    for e in root.iter():e.tag=e.tag.split('}')[-1]
    app_map,=root.iter('ResourceMap')
    require(app_map.get('name')==IDENTITY,'map identity')
    require(sorted(x.get('name') for x in app_map.findall('ResourceMapSubtree'))==ROOTS,'top-level namespaces')
    result={}
    def walk(node,prefix):
        names=set()
        for item in node:
            if item.tag not in ('NamedResource','ResourceMapSubtree'):continue
            name=item.get('name')
            require(name and name not in names and '/' not in name and '\\' not in name,'invalid or duplicate key')
            names.add(name)
            key=prefix+(name,)
            if item.tag=='ResourceMapSubtree':
                walk(item,key)
                continue
            candidates=item.findall('Candidate')
            require(candidates,'empty candidate set')
            if key in PAGES:
                require(len(candidates)==1 and candidates[0].get('type','').lower()=='path'
                        and [v.text for v in candidates[0].findall('Value')]==[name],'XBF reference')
            result[key]=[canonical(c) for c in candidates]
    walk(app_map,())
    require(len(result)==len(list(app_map.iter('NamedResource')))==222+len(pages),'entry count')
    require(set(result)&PAGES==pages,'compiled pages')
    for page in pages:del result[page]
    require(sum(p[0]=='Microsoft.UI.Xaml' for p in result)==168,'XAML key count')
    require(hashlib.sha256(json.dumps(sorted(result)).encode()).hexdigest()==PATHS,'framework key paths')
    return result

def canonical(node):
    # Retain ordering and all attributes, qualifiers and values inside each candidate.
    text=node.text or ''
    if len(node) and not text.strip():text=''
    return node.tag,sorted(node.attrib.items()),text,[canonical(c) for c in node]

def compare_candidates(expected,actual):
    require(expected.keys()==actual.keys(),'different framework key sets')
    changed=['/'.join(k) for k in sorted(expected) if actual[k]!=expected[k]]
    require(not changed,'framework candidates differ: '+json.dumps(changed))

def original_members(archive,folder,nested=False):
    for member in archive.infolist():
        name=member.filename.split('/')[-1]
        if name in FRAMEWORK and member.file_size==FRAMEWORK[name][0]:
            data=archive.read(member)
            if hashlib.sha256(data).hexdigest()==FRAMEWORK[name][1] and not (folder/name).exists():
                (folder/name).write_bytes(data)
        if not nested and name.lower().endswith(('.msix','.appx')):
            with zipfile.ZipFile(io.BytesIO(archive.read(member))) as child:
                original_members(child,folder,True)

def verify_package(run,sdk,cache):
    tool=sdk/'MakePri.exe'
    payload=run/'check'
    inputs=run/'reference-files'
    inputs.mkdir()
    # Restore used a new locked cache. Read original members, never stage/check.
    for pkg in cache.rglob('*.nupkg'):
        if 'windowsapp' not in pkg.name.lower():continue
        with zipfile.ZipFile(pkg) as archive:original_members(archive,inputs)
    require({p.name for p in inputs.iterdir()}==set(FRAMEWORK),'missing official framework source')
    for folder in (run/'package',payload):
        require({p.relative_to(folder).as_posix() for p in folder.rglob('*') if p.suffix.lower()=='.pri'}==
                set(FRAMEWORK)|{'resources.pri'},'PRI inventory')
        for name in FRAMEWORK:
            require((folder/name).read_bytes()==(inputs/name).read_bytes(),'framework mismatch '+name)
    config=run/'reference.xml'
    ref=run/'reference.pri'
    subprocess.run([tool,'createconfig','/cf',config,'/dq','zh-CN'],check=True)
    subprocess.run([tool,'new','/pr',inputs,'/cf',config,'/in',IDENTITY,'/of',ref],check=True)
    def inspect(path,output,pages):
        subprocess.run([tool,'dump','/if',path,'/of',output,'/dt','detailed'],check=True)
        return graph(ET.parse(output).getroot(),pages)
    expected=inspect(ref,run/'framework.xml',set())
    actual=inspect(payload/'resources.pri',run/'application.xml',PAGES)
    compare_candidates(expected,actual)
    print('Verified 224 application entries, 222 framework entries, 168 XAML keys and two compiled pages')

if __name__=='__main__':
    if not __debug__:raise RuntimeError('optimized Python refused')
    # A valid pair of pages without the framework must not satisfy the gate.
    empty=ET.fromstring('<ResourceMap name="Samdive.Windows.Test"><ResourceMapSubtree name="Files">'+
        ''.join(f'<NamedResource name="{x}"><Candidate type="Path"><Value>{x}</Value></Candidate></NamedResource>'
                for x in ('App.xbf','Desk.xbf'))+'</ResourceMapSubtree></ResourceMap>')
    for phase in ('top-level namespaces','entry count'):
        try:graph(empty,PAGES)
        except ValueError as exc:require(str(exc)==phase,phase)
        else:raise AssertionError('page-only PRI accepted')
        if phase=='top-level namespaces':
            for name in ROOTS[1:]:ET.SubElement(empty,'ResourceMapSubtree',name=name)
    sample=ET.fromstring('<Candidate type="String"><Qualifier name="Language" value="zh-CN"/><Value>abc</Value></Candidate>')
    key=('Microsoft.UI.Xaml','fixture')
    fixed={key:[canonical(sample)]}
    compare_candidates(fixed,fixed.copy())
    for change in ('abc','zh-CN'):
        altered=ET.fromstring(ET.tostring(sample,encoding='unicode').replace(change,'other'))
        try:compare_candidates(fixed,{key:[canonical(altered)]})
        except ValueError:pass
        else:raise AssertionError('candidate mutation ignored')
    if sys.argv[1:]:
        require(len(sys.argv)==5 and sys.argv[1]=='--package-pri','unexpected arguments')
        verify_package(*(Path(v).resolve(strict=True) for v in sys.argv[2:]))
