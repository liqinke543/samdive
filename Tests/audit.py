"""Source-only checks, no operating system or provider calls."""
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
handlers=re.findall(r'(?:Click|KeyDown|TextChanged)="(\w+)"',view)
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
# Third review: the approved system credential reference is restored (the earlier assertion that
# no credential store exists encoded the unapproved manual-entry deviation and is replaced here).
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
table=sorted(re.findall(r'(Click|PreviewKeyDown|KeyDown|TextChanged)="(\w+)"',view))
assert table==sorted([('PreviewKeyDown','Takeover'),('KeyDown','Keys'),('TextChanged','Edited')]+[('Click',n) for n in
    'ChangeKey Startup Fold Example Talk Submit LaunchPilot Reject Approve Probe SaveKey ForgetKey Enumerate Preview Arm Unshare Toggle Stop Quit'.split()]),table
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
        if 'if(!s.Current(at)) return;' in line or ').Current) { Render(); return; }' in line: guarded=True
session=Path('Core/Session.cs').read_text()
assert 'if(!Current(at)) return new(false,"");' in session and session.count('Revision==sent')==2 and 'ReferenceEquals(used,Capabilities)' in session
assert 'History.Text=s.Ledger' in code and 'x:Name="History"' in view
# A definite HTTP refusal never depends on reading its body.
api=Path('Core/DeepSeek.cs').read_text()
assert 'ReadAsStringAsync(token)).Contains' not in api and 'await Peek(result.Content,token)' in api and 'catch { return ""; }' in api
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
