"""Checks shared by the signing runner and offline regression tests."""
import json,re,sys

ADDED={'AppxSignature.p7x','AppxMetadata/CodeIntegrity.cat'}
ROOT='A certificate chain processed, but terminated in a root certificate which is not trusted by the trust provider.'
CODE=r'(?:0x800B0109|CERT_E_UNTRUSTEDROOT)'
MESSAGE=rf'(?:{re.escape(ROOT)}|{CODE}(?:\s*[:()-]?\s*(?:{re.escape(ROOT)}|{CODE})\)?)?)'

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

def root_only(text):
    # Consume the full diagnostic, including possible word wrap and numeric summaries.
    lines=[]
    for line in text.splitlines():
        line=line.strip()
        if not line or re.fullmatch(r'(?i)(?:(?:File|Verifying): <package>|Number of (?:errors: 1|warnings: 0|files successfully Verified: 0))',line):continue
        lines.append(line)
    return bool(re.fullmatch(rf'(?:SignTool Error:\s*)?(?:WinVerifyTrust returned error:\s*)?{MESSAGE}',
                             ' '.join(' '.join(lines).split()),re.I))

def tool_root_only(text):
    # Only skip known single-file presentation lines. Never skip arbitrary
    # preamble text: it might describe another error or warning.
    flat=' '.join(text.split())
    if any(c.lower()!='0x800b0109' for c in re.findall(r'0x[0-9a-f]{8}',flat,re.I)):return False
    if re.findall(r'Number of errors:\s*(\d+)',flat,re.I) not in ([],['1']):return False
    parts=re.split(r'SignTool Error:\s*',flat,flags=re.I)
    if len(parts)!=2:return False
    prefix,body=parts
    preamble=(r'(?:(?:File|Verifying): <package> )?'
              r'(?:Index Algorithm Timestamp ={3,} '
              r'(?:0 sha-?256 (?:None |Not timestamped |No timestamp |N/A |<none> )?)?)?')
    if not re.fullmatch(preamble,prefix,re.I):return False
    body=re.sub(r'(?: Number of (?:errors: 1|warnings: 0|files successfully Verified: 0))+$','',body,flags=re.I)
    return bool(re.fullmatch(rf'(?:WinVerifyTrust returned error:\s*)?{MESSAGE}',body,re.I))

def verify(code,text,status,message):
    if status not in ('Valid','NotTrusted','UnknownError'):return False
    if status!='Valid' and not root_only(message):return False
    if code==0:return status=='Valid'
    return code==1 and tool_root_only(text)

def summary(data):
    if 'before' in data:
        diff=differences(data['before'],data['after'])
        if 'AppxSignature.p7x' not in data['after'] and 'AppxSignature.p7x' not in data['before']:
            diff.append(dict(path='AppxSignature.p7x',reason='missing'))
        return dict(ok=not diff,differences=diff)
    text=data['text']
    ok=verify(data['code'],text,data['status'],data['message'])
    # Don't serialize tool paths, private logs or localized machine details.
    def clean(s):
        return '\n'.join('[path omitted]' if any(c in line for c in ('\\','/')) else line
                         for line in s.splitlines())[:2048]
    return dict(ok=ok,exit=data['code'],reason='verified' if ok and not data['code'] else
                'CERT_E_UNTRUSTEDROOT' if ok else 'verification-failed',
                status=data['status'],text=clean(text),statusMessage=clean(data['message']))

if __name__=='__main__':
    print(json.dumps(summary(json.loads(sys.stdin.buffer.read().decode('utf-8-sig'))),ensure_ascii=True))
