param([Parameter(Mandatory)][string]$Work)
$ErrorActionPreference='Stop'
if ($env:GITHUB_ACTIONS -cne 'true' -or $env:GITHUB_REF -cne 'refs/heads/dev/windows-v1-preview5-test2' -or $env:GITHUB_RUN_ATTEMPT -ne '1') {throw 'Signing disabled'}
$selection=Get-Content -Raw "$Work/selection.json" | ConvertFrom-Json
$r=Get-Content -Raw "$Work/report.json" | ConvertFrom-Json
if ($selection.selected -notin 'sdk','controls' -or $r.tree -ne $selection.selected -or $r.testPackage.mainPRI -ne $selection.reference.mainPRI -or $selection.head -ne $env:GITHUB_SHA -or $selection.run -ne $env:GITHUB_RUN_ID) {throw 'Rebuild mismatch'}
$src="$Work/Preview5.msix"
$sha=(Get-FileHash $src).Hash
if ($sha -ne $r.testPackage.sha256 -or !$r.finished -or $r.failures.Count) {throw 'Build not eligible'}
$tools=(Get-Content "$Work/sdk" -Raw).Trim()
$tool=Join-Path $tools 'signtool.exe'
$appx=Join-Path $tools 'MakeAppx.exe'
if (!(Test-Path $tool -PathType Leaf)) {throw 'SDK SignTool unavailable'}
. "$PSScriptRoot/../PackageChecks.ps1"
function Inspect-Payload($file,$folder) {
 & $appx unpack /p $file /d $folder *> $null
 $code=$LASTEXITCODE
 if ($code -ne 0) {throw "Unpack $code"}
 Assert-Payload $folder
 [xml]$xml=Get-Content "$folder/AppxManifest.xml" -Raw
 $id=$xml.Package.Identity
 if ($id.Name -cne 'Samdive.Windows.Test' -or $id.Version -cne '0.1.3.0' -or $id.ProcessorArchitecture -cne 'x64' -or $id.Publisher -cne 'CN=Samdive Test') {throw 'Identity mismatch'}
 $map=@{}
 foreach ($f in Get-ChildItem $folder -Recurse -File -Force) {
  $rel=[IO.Path]::GetRelativePath($folder,$f.FullName)
  if ($rel -ne 'AppxSignature.p7x') {$map.Add($rel,(Get-FileHash $f.FullName).Hash)}
 }
 return $map
}
$before=Inspect-Payload $src "$Work/pre"
if ($before['resources.pri'] -ne $selection.reference.mainPRI -or (Test-Path "$Work/pre/AppxSignature.p7x")) {throw 'Invalid unsigned package'}
$out=New-Item -ItemType Directory "$Work/public"
$pkg="$out/UNVERIFIED.msix"
$cer="$out/UNVERIFIED.cer"
Copy-Item $src $pkg
$trusted=$false
$cert=$null
try {
 $cert=New-SelfSignedCertificate -Type Custom -Subject 'CN=Samdive Test' -KeyUsage DigitalSignature -KeyAlgorithm RSA -KeyLength 3072 -HashAlgorithm SHA256 -CertStoreLocation 'Cert:\CurrentUser\My' -NotBefore (Get-Date).AddMinutes(-10) -NotAfter (Get-Date).AddDays(7) -KeyExportPolicy NonExportable -Provider 'Microsoft Software Key Storage Provider' -TextExtension @('2.5.29.37={text}1.3.6.1.5.5.7.3.3','2.5.29.19={text}ca=false')
 $thumb=$cert.Thumbprint
 $bc=$cert.Extensions | Where-Object {$_.Oid.Value -eq '2.5.29.19'}
 if ($bc -isnot [Security.Cryptography.X509Certificates.X509BasicConstraintsExtension]) {throw 'Missing basic constraints'}
 if (!$bc -or $bc.CertificateAuthority -or $cert.Subject -cne 'CN=Samdive Test' -or $cert.EnhancedKeyUsageList.ObjectId -notcontains '1.3.6.1.5.5.7.3.3') {throw 'Certificate policy'}
 $rsa=[Security.Cryptography.X509Certificates.RSACertificateExtensions]::GetRSAPrivateKey($cert)
 try {
  if ($rsa.KeySize -ne 3072 -or $rsa.Key.ExportPolicy -ne 0) {throw 'Key policy'}
 } finally {$rsa.Dispose()}
 Export-Certificate -Cert $cert -FilePath $cer -Type CERT | Out-Null
 if ((Get-FileHash $cer -Algorithm SHA1).Hash -ne $thumb -or (Get-FileHash $pkg).Hash -ne $sha) {throw 'Wrong certificate or input'}
 & $tool sign /fd SHA256 /sha1 $thumb /s My $pkg *> $null
 $code=$LASTEXITCODE
 if ($code -ne 0 -or (Get-FileHash $src).Hash -ne $sha) {throw "Signing failed $code"}
 $signedHash=(Get-FileHash $pkg).Hash
 $after=Inspect-Payload $pkg "$Work/post"
 if ($before.Count -ne $after.Count -or !(Test-Path "$Work/post/AppxSignature.p7x")) {throw 'Output inventory'}
 foreach ($k in $before.Keys) {if ($after[$k] -ne $before[$k]) {throw 'Signed payload changed'}}
 $store="Cert:\LocalMachine\TrustedPeople\$thumb"
 if ((Test-Path $store) -or (Test-Path "Cert:\LocalMachine\Root\$thumb") -or (Test-Path "Cert:\CurrentUser\Root\$thumb")) {throw 'Trust collision'}
 Import-Certificate -FilePath $cer -CertStoreLocation 'Cert:\LocalMachine\TrustedPeople' | Out-Null
 $trusted=$true
 $sig=Get-AuthenticodeSignature $pkg
 if ($sig.SignerCertificate.Thumbprint -ne $thumb -or $sig.SignerCertificate.Subject -cne 'CN=Samdive Test') {throw 'Signer mismatch'}
 & $tool verify /pa /v $pkg *> $null
 $code=$LASTEXITCODE
 if ($code -ne 0) {throw "Verification failed $code"}
 if ((Get-FileHash $pkg).Hash -ne $signedHash) {throw 'Signed package changed'}
 $selection.signed=$true
 $selection | Add-Member -NotePropertyMembers @{thumbprint=$thumb;unsigned=$sha;package=(Get-FileHash $pkg).Hash;dll=(Get-FileHash "$Work/post/Samdive.dll").Hash;certificate=(Get-FileHash $cer).Hash;expiry=$cert.NotAfter.ToUniversalTime().ToString('o')}
} finally {
 try {if ($trusted) {Remove-Item -LiteralPath $store -ErrorAction Stop}}
 finally {if ($cert) {Remove-Item -LiteralPath "Cert:\CurrentUser\My\$($cert.Thumbprint)" -DeleteKey -ErrorAction Stop}}
}
Set-Content "$out/README-zh-CN.txt" "UNVERIFIED 测试包，未经真机验证。版本 0.1.3.0，来源 $($selection.selected)。仅在主人另行授权并核验摘要后安装。"
$names=@('UNVERIFIED.msix','UNVERIFIED.cer','README-zh-CN.txt')
$lines=foreach ($n in $names) {"$((Get-FileHash "$out/$n").Hash)  $n"}
Set-Content "$out/SHA256SUMS.txt" $lines -Encoding ascii
if (@(Get-ChildItem $out -Force).Count -ne 4) {throw 'Unexpected public files'}
$selection | Add-Member -NotePropertyName sums -NotePropertyValue (Get-FileHash "$out/SHA256SUMS.txt").Hash
$selection | ConvertTo-Json -Depth 8 | Set-Content "$Work/selection.json"
