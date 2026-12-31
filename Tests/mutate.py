"""Reintroduce each known defect in memory and require the static audit to reject it.

Nothing is written: Path.read_text is patched for one file at a time. Run from the repository
root with `python3 -B Tests/mutate.py`. This checks source structure only, not C# behaviour.
"""
import contextlib, io, pathlib, runpy
real=pathlib.Path.read_text
cases=[
 ('App/Desk.xaml.cs','Root.Loaded+=(_,_)=>rootLoaded=true;','rootLoaded=true;','false readiness before Loaded'),
 ('App/Desk.xaml.cs','rootLoaded ? 0x4C44 : 0','0x4C44','unconditional ready response'),
 ('build.ps1','1> $stdout 2> $stderr','*> $stdout','combined verify streams'),
 ('build.ps1','--package-pri','--wrong','offline package gate omitted'),
 ('ci.ps1','--package-pri','--wrong','CI package gate omitted'),
 ('ci.ps1','-cne \'0.1.4.0\'','-cne \'0.1.3.0\'','wrong CI version'),
 ('Core/Keyring.cs','return blocked || vault.Unresolved;','return blocked;','restart forgets pending save'),
 ('Core/Keyring.cs','if(!vault.Unresolved) throw','if(false) throw','unverified pending mark'),
 ('Core/Keyring.cs','if(restored && !prior) Commit();','if(restored) Commit();','failed recovery trusts old pointer'),
 ('Core/Keyring.cs','if(vault.Unresolved) throw','if(false) throw','unverified mark clear'),
 ('Core/Keyring.cs','        BeginChange();','        Revision++;','remove lacks journal'),
 ('Core/Keyring.cs','Prune(owner,older);','','abandoned slots exhaust registry'),
 ('Core/Keyring.cs','vault.Enlisted.Count>=Capacity','vault.Enlisted.Count>Capacity','seventeenth slot allowed'),
 ('App/Desktop.cs','marker is bool flag ? flag : throw new ServiceError(Fault.Login)','marker is bool flag && flag','malformed marker treated as clean'),
 ('App/Desk.xaml.cs','keys.CanDeliver()','true','queued DeepSeek handoff ignores pending mark'),
 ('App/Samdive.csproj',r'SourceFiles="$(_PriWork)\resources.pri"',r'SourceFiles="$(TargetDir)Microsoft.UI.Xaml.pri"','dependency PRI copied to publish'),
 ('App/Samdive.csproj','AfterTargets="Publish"','AfterTargets="Build"','resource index missing from publish'),
 ('App/Samdive.csproj','<_AppXbf Include="Desk.xbf"/>','','desk resource excluded'),
 ('App/Samdive.csproj','MakePri.exe new /pr','MakePri.exe dump /pr','application PRI not generated'),
 ('App/Samdive.csproj','$(PublishDir)resources.pri','$(PublishDir)Microsoft.UI.Xaml.pri','dependency PRI accepted'),
 ('App/Desk.xaml.cs','            if(!s.Current(at)) return;\n            s.Dictated(id,text)','            s.Dictated(id,text)','late dictation writes without a stamp check'),
 ('App/Desk.xaml.cs','if(s.Current(at)){s.Checked(id,caps); Render("已核对能力。更换或移除密钥后须重新检查");}','{s.Checked(id,caps); Render("已核对能力。更换或移除密钥后须重新检查");}','late probe note without a stamp check'),
 ('App/Desk.xaml.cs','if(!s.Current(at)) { Finish(at,null,caps); return; }\n            s.Resolve(at,null,caps);','s.Settle(id,Session.Result.Completed);\n            if(id!=s.Epoch) { if(s.Last==id) Render("上轮已完成，不再重试"); return; }','old receipt overwrites the new note'),
 ('Core/Session.cs','if(!Current(at)) return new(false,late);','','resolve ignores request, conversation and draft version'),
 ('Core/Session.cs','if(entered && Outcome(Epoch)!=Result.Rejected && Revision==sent) {','if(entered && Outcome(Epoch)!=Result.Rejected) {','halt clears a newer draft'),
 ('Core/Session.cs','if(error is ServiceError {Code:Fault.Login or Fault.Model} && used!=null && ReferenceEquals(used,Capabilities)) {','if(error is ServiceError {Code:Fault.Login or Fault.Model}) {','old refusal clears a newer capability'),
 ('Core/DeepSeek.cs','await Peek(result.Content,token)','await result.Content.ReadAsStringAsync(token)','400/422 refusal depends on reading the body'),
 ('build.ps1','Assert-OfflineFeed $OfflineFeed\n','','offline feed not validated before tools'),
 ('build.ps1','    return\n}\n# Windows SDK tools:','}\n# Windows SDK tools:','PrepareLocks falls through to compile and execute'),
 ('build.ps1','$projects=@(',"Invoke-Checked cl @('/nologo','Native/test.cpp')\n$projects=@(",'compiler starts before the PrepareLocks branch'),
 ('Core/Gate.cs','if(!Acceptable(image,digest ?? Recorded())) return null;','','gate DLL mapped without verification'),
 ('Core/Session.cs','return accepted && Gate.Redeem(ref ticket,in current,now,1)==1;','return accepted && redeem(ref ticket,in current,now,1)==1;\n    }\n    [System.Runtime.InteropServices.DllImport("SamdiveGate")] static extern int redeem(ref Ticket a,in Ticket b,long c,int d);\n    void Unused() {','gate found by name again'),
 ('App/Desk.xaml','<Button Click="Stop">停止 · Esc</Button>','','stop handler removed'),
 ('App/Desk.xaml','<Button x:Name="Forget" Click="ForgetKey">移除已保存密钥</Button>','','credential removal missing'),
 ('App/Desk.xaml','IsEnabled="False" Content="动作试点','Content="动作试点','action trial selectable'),
 ('App/Desk.xaml.cs','Service.Codex=>new Codex(()=>new Stdio(),Isolation.Unavailable)','Service.Codex=>new Codex(()=>new Stdio(),null!)','Codex opened without isolation proof'),
 ('App/Desk.xaml.cs','try { keys.Save(value);','try { Windows.Storage.ApplicationData.Current.LocalSettings.Values["k"]=value; keys.Save(value);','key persisted in settings'),
 ('App/Desk.xaml.cs','try { keys.Save(value);','try { System.IO.File.WriteAllText("k",value); keys.Save(value);','key persisted in a file'),
 ('Core/Keyring.cs','x.Resource==Resource && x.User==owner','x.Resource==Resource','foreign entries treated as own'),
 # Build script.
 ('build.ps1',"'--source',$OfflineFeed)\n","'--source',$OfflineFeed)+$artifacts\n",'artifacts path passed twice'),
 ('build.ps1','    Assert-UniqueOptions $Arguments\n','','repeated options reach the tool'),
 ('build.ps1','Sort-Object { [version]$_.Name } -Descending','Sort-Object { [version]$_.Name }','oldest SDK chosen'),
 ('build.ps1',"(Test-SdkToolPaths $expected @($wrong, $expected)) -or",'','SDK path self-test weakened'),
 ('build.ps1','if (!(Test-SdkToolPaths $expected $paths)) {','if ($false) {','another MakePri or MakeAppx on the path accepted'),
 ('build.ps1','Assert-ResourceCandidates $resources "$PSScriptRoot/$run/artifacts"\n','','resource candidates not checked'),
 ('build.ps1','"$PSScriptRoot/$run/artifacts"\nif','"$run/artifacts"\nif','candidate paths resolved against the wrong directory'),
 ('build.ps1',"Invoke-Checked $signTool @('sign'","Invoke-Checked SignTool.exe @('sign'",'signing tool taken from the path'),
 ('build.ps1',"Invoke-Checked $signTool @('verify'","Invoke-Checked SignTool.exe @('verify'",'verifying tool taken from the path'),
 ('build.ps1',"$signTool=Join-Path $sdkBin 'SignTool.exe'","$signTool='SignTool.exe'",'signing tool not tied to the located SDK'),
 ('build.ps1',"foreach ($toolName in 'MakePri.exe','MakeAppx.exe') {","foreach ($toolName in @('MakeAppx.exe')) {",'MakePri not checked on the path'),
 ('PackageChecks.ps1','if (!$copied -and ','if (','copied-back page counted as an independent build output'),
 ('PackageChecks.ps1'," -and $segments[1] -eq 'Samdive') { $independent++ }",") { $independent++ }",'page from another project counted'),
 ('PackageChecks.ps1','if ($independent -eq 0) { throw "No independent build output for $name" }','','no independent build output required'),
 ('PackageChecks.ps1'," -and $segments[0] -eq 'obj' -and $segments[1] -eq 'Samdive' -and $segments[-2] -like 'pri-*' })"," })",'any resources.pri counted as generated'),
 ('PackageChecks.ps1'," -or '\\/'.IndexOf($full[$root.Length]) -lt 0)",')','sibling directory accepted as build output'),
 ('build.ps1',"Assert-SameResources $resources (Get-ResourceDigests $stage) 'before packing'\n",'','resources not compared before packing'),
 ('build.ps1','''Assert-SameResources $resources (Get-ResourceDigests "$run/check") 'after unpacking'\n''','','resources not compared after unpacking'),
 ('build.ps1',"    Invoke-Checked $signTool @('verify','/pa',\"$run/Samdive.msix\")\n",'','signature not verified'),
 ('build.ps1',"} else { throw 'Unsigned intermediate only. No deployment.' }",'}','unsigned package reported as final'),
 ('PackageChecks.ps1',"if ($PreviousVersion -lt [version]'0.1.0.0' -or ",'if (','version below the first release passes the early check'),
 ('PackageChecks.ps1','if ($Expected[$name] -ne $Actual[$name])','if ($false)','changed resource accepted'),
 # Unsaved key, save order, refusal before the body, frame ownership.
 ('App/Desk.xaml.cs','        if(Unsaved) { Render(UnsavedNote); return; }\n','','unsaved key still checked with the old account'),
 ('App/Desk.xaml.cs','        if(Unsaved) { if(s.Editable) Render(UnsavedNote); return; }\n','','unsaved key still sent with the old account'),
 ('App/Desk.xaml.cs',' && !Unsaved;',';','send button enabled while a key is unsaved'),
 ('App/Desk.xaml',' PasswordChanged="KeyEdited"','','typing a new key is not noticed'),
 ('App/Desk.xaml','<Button x:Name="Abandon" Click="DiscardKey">放弃未保存的输入</Button>','','no explicit discard'),
 ('App/Desk.xaml','x:Name="Abandon" Click="DiscardKey"','x:Name="Abandon" Click="SaveKey"','discard button bound to save'),
 ('Core/Keyring.cs','if(!Pending && !Doubt) {','if(!Doubt) {','stored key read while a new one is unsaved'),
 ('Core/Keyring.cs','            vault.Add(fresh,value);','            Sweep(older,out _);\n            vault.Add(fresh,value);','old key deleted before the new one is written'),
 ('Core/Keyring.cs','            if(Mine(owner).Count(x=>x==fresh)!=1) throw new ServiceError(Fault.Login);\n','','new entry not confirmed before the switch'),
 ('Core/Keyring.cs','try { vault.Remove(fresh); } catch { }','Sweep(older,out _);','failed save removes the old key'),
 ('Core/DeepSeek.cs','            if(rejected) refuse?.Invoke();\n','','refusal recorded only after the body'),
 ('Core/DeepSeek.cs',',request.Delivery,request.Refuse);',',request.Delivery);','refusal never reaches the request'),
 ('Core/Session.cs','            if(active?.Refused==true) Settle(Epoch,Result.Rejected);\n','','halt ignores a received refusal'),
 ('Core/Session.cs','string late=quiet && was==Result.Unknown && ','string late=','late note replaces a newer note'),
 ('Core/Session.cs','kept.Revision==Revision && draft.Length==0 &&','draft.Length>=0 &&','late refusal overwrites a newer draft'),
 ('App/Freeze.cs','        return owned.Pass();','        owned.Transfer();\n        return bytes;','frame returned as a bare array'),
 ('App/Desk.xaml.cs','        finally { FrameLease.Sweep(true); }\n','','frames not swept on close'),
 ('App/Desk.xaml.cs','finally { FrameLease.Sweep(true); }','finally { FrameLease.Sweep(); }','frames arriving after the close keep an owner'),
 ('App/Desk.xaml.cs','        try { timer.Stop(); Clear(); }\n        finally { FrameLease.Sweep(true); }','        timer.Stop(); Clear(); tray.Dispose(); FrameLease.Sweep(true);','sweep skipped when closing fails earlier'),
 ('App/Desk.xaml.cs','            if(!owned.Transfer()) throw new InvalidOperationException();\n            s.Preview(id,selected.H,png);','            s.Preview(id,selected.H,png); owned.Transfer();','session takes a frame the lease no longer holds'),
 ('Core/Isolation.cs','if(late) { released=1; Array.Clear(bytes); }','if(late) { released=1; }','frame after the close not cleared'),
 ('Core/Isolation.cs','if(final) shut=true; ','','closing does not refuse later frames'),
 # Ownership by exact form and private record; deletion only on proof.
 ('Core/Keyring.cs','Slot(x.User,owner) && enlisted.Contains(x.User))','Slot(x.User,owner))','unrecorded lookalike treated as own'),
 ('Core/Keyring.cs',' && Hex(user[33..]);',';','same prefix and length accepted as own'),
 ('Core/Keyring.cs','bool known=owner!=null && Hex(owner);','bool known=owner!=null;','malformed owner tag accepted'),
 ('Core/Keyring.cs','            if(!vault.Enlisted.Contains(name)) throw new ServiceError(Fault.Login);\n','','entry written without a confirmed record'),
 ('Core/Keyring.cs','            vault.Enlist(name);\n','','entry written unrecorded'),
 ('Core/Keyring.cs','if(!restored) Doubt=true;\n            else if(fresh!=null) {','if(fresh!=null) {','new entry deleted although the rollback is unproven'),
 ('Core/Keyring.cs','try { restored=vault.Active==previous; } catch { }','restored=true;','rollback assumed instead of read back'),
 ('Core/Keyring.cs','if(!vault.List().Any(x=>x==fresh)) vault.Delist(fresh.User);','vault.Delist(fresh.User);','record dropped while the entry may still exist'),
 ('Core/Keyring.cs','return Doubt ? State.Ambiguous : ','return ','state reported as stored while in doubt'),
 ('Core/Keyring.cs','            if(vault.Active!=null) throw new ServiceError(Fault.Login);\n','','removal without a confirmed cleared pointer'),
 ('App/Desktop.cs','if(!Keyring.Slot(user,Owner) || !Enlisted.Contains(user)) throw','if(!Keyring.Slot(user,Owner)) throw','pointer set to an unrecorded name'),
 # One account generation from issue to completion.
 ('Core/Session.cs','bool quiet=closed is {} last && last.Id==at.Epoch && last.Epoch==Epoch && last.Revision==Revision && last.Account==Account && at.Account==Account && at.Conversation==Conversation;','bool quiet=true;','quiet always true'),
 ('Core/Session.cs',' && last.Account==Account && at.Account==Account','','late note crosses an account change'),
 ('Core/Session.cs',' && last.Epoch==Epoch && last.Revision==Revision','','late note although something newer happened'),
 ('Core/Session.cs','kept.Account==Account && kept.Service==Target &&\n               row.Service==Target && ','','draft of account A returned under account B'),
 ('Core/Session.cs','public void Rekey() { Account++; Capabilities=null; withdrawn=null; closed=null; }','public void Rekey() { Capabilities=null; }','key change is not a new account generation'),
 ('Core/Session.cs',' && at.Draft==Revision && at.Account==Account;',' && at.Draft==Revision;','stamp ignores the account generation'),
 ('Core/Session.cs','Halt(Phase.Stopped);\n        Account++; withdrawn=null; closed=null;','Halt(Phase.Stopped);','service change keeps the account generation'),
 ('App/Desk.xaml.cs','        s.Rekey();\n        string note;\n        try { note=keys.Remove()','        s.Invalidate();\n        string note;\n        try { note=keys.Remove()','removing the key keeps the account generation'),
 ('App/Desk.xaml.cs','        s.Rekey();\n        string note;\n        try { keys.Save(value);','        s.Invalidate();\n        string note;\n        try { keys.Save(value);','saving a key keeps the account generation'),
 ('App/Desktop.cs','store[Pointer]=user;','store[Pointer]=user; new PasswordVault();\n    }\n}\npublic sealed class Extra { void M() { new Windows.Security.Credentials.PasswordVault();','credential API used outside the locker'),
]
cases.extend(('App/Samdive.csproj','$(PublishDir)'+name,'$(PublishDir)missing.pri','framework input removed: '+name)
             for name in ('Microsoft.UI.Xaml.Controls.pri','Microsoft.UI.pri','Microsoft.WindowsAppRuntime.pri'))
def run(path=None,old=None,new=None):
    def patched(self,*args,**kwargs):
        text=real(self,*args,**kwargs)
        if path and str(self)==path:
            assert old in text,('stale mutation',path,old)
            return text.replace(old,new)
        return text
    pathlib.Path.read_text=patched
    try:
        with contextlib.redirect_stdout(io.StringIO()): runpy.run_path('Tests/audit.py')
        return True
    except (AssertionError,ValueError) as error:
        if error.args and isinstance(error.args[0],tuple) and error.args[0][:1]==('stale mutation',): raise
        return False
    finally: pathlib.Path.read_text=real
assert run(),'audit must pass on the unmodified tree'
missed=[label for path,old,new,label in cases if run(path,old,new)]
assert not missed,missed
print('unmodified tree passes;',len(cases),'reintroduced defects rejected by the static audit')
