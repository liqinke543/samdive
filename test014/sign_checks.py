"""Checks shared by the signing runner and offline regression tests."""
import json,re,sys

ADDED={'AppxSignature.p7x','AppxMetadata/CodeIntegrity.cat'}
def differences(before,after):
    result=[]
    for path in sorted(before.keys()|after.keys()):
        if path not in before:
            if path in ADDED:continue
            reason='added'
        elif path not in after:reason='missing'
        elif before[path]!=after[path]:reason='changed'
        else:continue
        result.append(dict(path=path,reason=reason))
    return result

def verify(code,text,status,message):
    return code==0 and status=='Valid'

def summary(data):
    if 'before' in data:
        diff=differences(data['before'],data['after'])
        if 'AppxSignature.p7x' not in data['after'] or 'AppxSignature.p7x' in data['before']:
            diff.append(dict(path='AppxSignature.p7x',reason='signature-transition'))
        return dict(ok=not diff,differences=diff)
    if 'stdout' in data or 'stderr' in data:
        text=data['stdout']+'\n'+data['stderr']
    else:text=data['text']
    ok=verify(data['code'],text,data['status'],data['message'])
    # Don't serialize tool paths, private logs or localized machine details.
    def clean(s):
        return '\n'.join('[path omitted]' if any(c in line for c in ('\\','/')) else line
                         for line in s.splitlines())[:2048]
    return dict(ok=ok,exit=data['code'],reason='verified' if ok else 'verification-failed',
                status=data['status'],text=clean(text),statusMessage=clean(data['message']),
                stdout=clean(data.get('stdout','')),stderr=clean(data.get('stderr','')))

if __name__=='__main__':
    print(json.dumps(summary(json.loads(sys.stdin.buffer.read().decode('utf-8-sig'))),ensure_ascii=True))
