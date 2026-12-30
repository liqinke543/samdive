"""Reintroduce each reviewed defect in memory and require the static audit to reject it.

Nothing is written: Path.read_text is patched for one file at a time. Run from the repository
root with `python3 -B Tests/mutate.py`. This checks source structure only, not C# behaviour.
"""
import contextlib, io, pathlib, runpy
real=pathlib.Path.read_text
cases=[
 ('App/Samdive.csproj',r'SourceFiles="$(_PriWork)\resources.pri"',r'SourceFiles="$(TargetDir)Microsoft.UI.Xaml.pri"','dependency PRI copied to publish'),
 ('App/Samdive.csproj','AfterTargets="Publish"','AfterTargets="Build"','resource index missing from publish'),
 ('App/Samdive.csproj','<_AppXbf Include="Desk.xbf"/>','','desk resource excluded'),
 ('App/Samdive.csproj','MakePri.exe new /pr','MakePri.exe dump /pr','application PRI not generated'),
 ('App/Samdive.csproj','$(PublishDir)resources.pri','$(PublishDir)Microsoft.UI.Xaml.pri','dependency PRI accepted'),
 ('App/Desk.xaml.cs','            if(!s.Current(at)) return;\n            s.Dictated(id,text)','            s.Dictated(id,text)','late dictation writes without a stamp check'),
 ('App/Desk.xaml.cs','if(s.Current(at)){s.Checked(id,caps); Render("已核对能力。更换或移除密钥后须重新检查");}','{s.Checked(id,caps); Render("已核对能力。更换或移除密钥后须重新检查");}','late probe note without a stamp check'),
 ('App/Desk.xaml.cs','if(!s.Resolve(at,null,caps).Current) { Render(); return; }','s.Settle(id,Session.Result.Completed);\n            if(id!=s.Epoch) { if(s.Last==id) Render("上轮已完成，不再重试"); return; }','old receipt overwrites the new note (40e9bf57 behaviour)'),
 ('Core/Session.cs','if(!Current(at)) return new(false,"");','','resolve ignores request, conversation and draft version'),
 ('Core/Session.cs','if(entered && Outcome(Epoch)!=Result.Rejected && Revision==sent) Draft="";','if(entered && Outcome(Epoch)!=Result.Rejected) Draft="";','halt clears a newer draft'),
 ('Core/Session.cs','if(error is ServiceError {Code:Fault.Login or Fault.Model} && used!=null && ReferenceEquals(used,Capabilities)) {','if(error is ServiceError {Code:Fault.Login or Fault.Model}) {','old refusal clears a newer capability'),
 ('Core/DeepSeek.cs','await Peek(result.Content,token)','await result.Content.ReadAsStringAsync(token)','400/422 refusal depends on reading the body'),
 ('build.ps1','Assert-OfflineFeed $OfflineFeed\n','','offline feed not validated before tools'),
 ('build.ps1','    return\n}\nNew-Item','}\nNew-Item','PrepareLocks falls through to compile and execute'),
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
]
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
