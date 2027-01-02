import io,zipfile
from sign_checks import summary
from package import inventory,ASSETS,name_rule
assert __debug__ and len(ASSETS)==179
assert all(not name_rule(n) for n in ASSETS)
for path in ['secret.key','data.pfx','a.cer','x.pdb','something.cs','app.py','unknown.json','app.xml.dll','../a.dll']:
    assert name_rule(path)
f={'AppxManifest.xml':'1','AppxBlockMap.xml':'2','[Content_Types].xml':'3'}
sig={'AppxSignature.p7x':'sig'}
cat={'AppxMetadata/CodeIntegrity.cat':'cat'}
for extra in [{},cat,sig,{**sig,**cat}]:
    assert summary(dict(before=f,after={**f,**extra}))['ok']==('AppxSignature.p7x' in extra)
for key in [*f,'AppxMetadata/Other.cat','appxsignature.p7x','hidden']:
    assert not summary(dict(before=f,after={**f,**sig,key:'bad'}))['ok']
for rc,status in [(0,'Valid'),(0,'HashMismatch'),(1,'Valid'),(2,'Valid'),(1,'UnknownError')]:
    r=summary(dict(code=rc,status=status,message='',stdout='out',stderr='err'))
    assert r['stdout']=='out' and r['stderr']=='err' and r['ok']==(rc==0 and status=='Valid')

assert not summary(dict(before={**f,**sig},after={**f,**sig}))['ok']
