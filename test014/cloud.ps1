param([Parameter(Mandatory)][string]$Work)
$ErrorActionPreference='Stop'
$phase='guard'
$target='candidate.msix'
$externalExit=$null
try {
if ($env:GITHUB_ACTIONS -cne 'true' -or $env:GITHUB_REF -cne 'refs/heads/dev/windows-v1-test-014-1' -or $env:GITHUB_RUN_ATTEMPT -ne '1') {throw 'Signing disabled'}
$phase='selection'
$selection=Get-Content -Raw "$Work/selection.json" | ConvertFrom-Json
$r=Get-Content -Raw "$Work/report.json" | ConvertFrom-Json
if ($selection.selected -cne 'mainline' -or $selection.version -cne '0.1.4.0' -or $r.tree -ne $selection.selected -or $r.testPackage.mainPRI -ne $selection.reference.mainPRI -or $selection.head -ne $env:GITHUB_SHA -or $selection.run -ne $env:GITHUB_RUN_ID) {throw 'Rebuild mismatch'}
$src="$Work/candidate.msix"
$sha=(Get-FileHash -LiteralPath $src).Hash
if ($sha -ne $r.testPackage.sha256 -or !$r.finished -or $r.failures.Count) {throw 'Build not eligible'}
$phase='sdk-tools'
$tools=(Get-Content "$Work/sdk" -Raw).Trim()
$tool=Join-Path $tools 'signtool.exe'
$appx=Join-Path $tools 'MakeAppx.exe'
if (!(Test-Path -LiteralPath $appx -PathType Leaf) -or !(Test-Path -LiteralPath $tool -PathType Leaf)) {throw 'SDK SignTool unavailable'}
. "$PSScriptRoot/../PackageChecks.ps1"
function Inspect-Payload($file,$folder) {
 & $appx unpack /p $file /d $folder *> $null
 $code=$LASTEXITCODE
 if ($code -ne 0) {$script:externalExit=$code}
 if ($code -ne 0) {throw "Unpack $code"}
 $map=[hashtable]::new([StringComparer]::Ordinal)
 foreach ($f in Get-ChildItem $folder -Recurse -File -Force) {
  $rel=[IO.Path]::GetRelativePath($folder,$f.FullName)
  $map.Add($rel.Replace('\','/'),(Get-FileHash -LiteralPath $f.FullName).Hash)
 }
 return $map
}
function Assert-Identity($folder) {
 Assert-Payload $folder
 [xml]$xml=Get-Content "$folder/AppxManifest.xml" -Raw
 $id=$xml.Package.Identity
 if ($id.Name -cne 'Samdive.Windows.Test' -or $id.Version -cne '0.1.4.0' -or $id.ProcessorArchitecture -cne 'x64' -or $id.Publisher -cne 'CN=Samdive Test') {throw 'Identity mismatch'}
 }
function Check-Signing($request,$field) {
 $json=$request | ConvertTo-Json -Depth 6 -Compress | python -B "$PSScriptRoot/sign_checks.py"
 $rc=$LASTEXITCODE
 if ($rc -ne 0 -or !$json) {throw 'No signing check result'}
 $check=$json | ConvertFrom-Json -AsHashtable
 $report=Get-Content -LiteralPath "$Work/report.json" -Raw | ConvertFrom-Json -AsHashtable
 $report[$field]=$check
 $report | ConvertTo-Json -Depth 64 | Set-Content -LiteralPath "$Work/report.json" -Encoding utf8NoBOM
 Write-Host "$field $json"
 if ($check.ok -isnot [bool] -or !$check.ok) {throw "Failed $field"}
}
$phase='unsigned-unpack'
$before=Inspect-Payload $src "$Work/pre"
Assert-Identity "$Work/pre"
if ($before['resources.pri'] -ne $selection.reference.mainPRI -or (Test-Path "$Work/pre/AppxSignature.p7x")) {throw 'Invalid unsigned package'}
$phase='copy'
$out=(New-Item -ItemType Directory "$Work/public").FullName
$pkg="$out/UNVERIFIED.msix"
$cer="$out/UNVERIFIED.cer"
Copy-Item $src $pkg
$trusted=$false
$cert=$null
try {
 $phase='certificate-create'
 $target='UNVERIFIED.cer'
 $cert=New-SelfSignedCertificate -Type Custom -Subject 'CN=Samdive Test' -KeyUsage DigitalSignature -KeyAlgorithm RSA -KeyLength 3072 -HashAlgorithm SHA256 -CertStoreLocation 'Cert:\CurrentUser\My' -NotBefore (Get-Date).AddMinutes(-10) -NotAfter (Get-Date).AddDays(7) -KeyExportPolicy NonExportable -Provider 'Microsoft Software Key Storage Provider' -TextExtension @('2.5.29.37={text}1.3.6.1.5.5.7.3.3','2.5.29.19={text}ca=false')
 $phase='certificate-policy'
 $thumb=$cert.Thumbprint
 $bc=$cert.Extensions | Where-Object {$_.Oid.Value -eq '2.5.29.19'}
 if ($bc -isnot [Security.Cryptography.X509Certificates.X509BasicConstraintsExtension]) {throw 'Missing basic constraints'}
 if (!$bc -or $bc.CertificateAuthority -or $cert.Subject -cne 'CN=Samdive Test' -or $cert.EnhancedKeyUsageList.ObjectId -notcontains '1.3.6.1.5.5.7.3.3') {throw 'Certificate policy'}
 $phase='non-exportable-key'
 $rsa=[Security.Cryptography.X509Certificates.RSACertificateExtensions]::GetRSAPrivateKey($cert)
 try {
  if ($rsa.KeySize -ne 3072 -or $rsa.Key.ExportPolicy -ne 0) {throw 'Key policy'}
 } finally {$rsa.Dispose()}
 $phase='export-public-certificate'
 Export-Certificate -Cert $cert -FilePath $cer -Type CERT | Out-Null
 if ((Get-FileHash -LiteralPath $cer -Algorithm SHA1).Hash -ne $thumb -or (Get-FileHash -LiteralPath $pkg).Hash -ne $sha) {throw 'Wrong certificate or input'}
 $phase='sign'
 $target='UNVERIFIED.msix'
 & $tool sign /fd SHA256 /sha1 $thumb /s My $pkg *> $null
 $code=$LASTEXITCODE
 if ($code -ne 0) {$script:externalExit=$code}
 if ($code -ne 0 -or (Get-FileHash -LiteralPath $src).Hash -ne $sha) {throw "Signing failed $code"}
 $signedHash=(Get-FileHash -LiteralPath $pkg).Hash
 $phase='signed-unpack'
 $after=Inspect-Payload $pkg "$Work/post"
 $phase='payload-compare'
 Check-Signing @{before=$before;after=$after} 'signedPayload'
 Assert-Identity "$Work/post"
 $phase='temporary-trust'
 $target='UNVERIFIED.cer'
 $store="Cert:\LocalMachine\TrustedPeople\$thumb"
 if ((Test-Path $store) -or (Test-Path "Cert:\LocalMachine\Root\$thumb") -or (Test-Path "Cert:\CurrentUser\Root\$thumb")) {throw 'Trust collision'}
 Import-Certificate -FilePath $cer -CertStoreLocation 'Cert:\LocalMachine\TrustedPeople' | Out-Null
 $trusted=$true
 $phase='signer'
 $target='UNVERIFIED.msix'
 $sig=Get-AuthenticodeSignature -LiteralPath $pkg
 if ($sig.SignerCertificate.Thumbprint -ne $thumb -or $sig.SignerCertificate.Subject -cne 'CN=Samdive Test') {throw 'Signer mismatch'}
 $phase='verify'
 $start=[Diagnostics.ProcessStartInfo]::new()
 $start.FileName=$tool
 $start.UseShellExecute=$false
 $start.RedirectStandardOutput=$true
 $start.RedirectStandardError=$true
 foreach ($arg in @('verify','/pa',$pkg)) {$start.ArgumentList.Add($arg)}
 $proc=[Diagnostics.Process]::Start($start)
 try {
  $outTask=$proc.StandardOutput.ReadToEndAsync()
  $errTask=$proc.StandardError.ReadToEndAsync()
  $proc.WaitForExit()
  $code=$proc.ExitCode
  if ($code -ne 0) {$script:externalExit=$code}
  $stdout=$outTask.GetAwaiter().GetResult()
  $stderr=$errTask.GetAwaiter().GetResult()
 } finally {$proc.Dispose()}
 $stdout=$stdout.Replace($pkg,'<package>').Replace([IO.Path]::GetFullPath($pkg),'<package>')
 $stderr=$stderr.Replace($pkg,'<package>').Replace([IO.Path]::GetFullPath($pkg),'<package>')
 Check-Signing @{code=$code;stdout=$stdout;stderr=$stderr;status=[string]$sig.Status;message=[string]$sig.StatusMessage} 'signToolVerify'
 $externalExit=$null
 if ((Get-FileHash -LiteralPath $pkg).Hash -ne $signedHash) {throw 'Signed package changed'}
 $selection.signed=$true
 $selection | Add-Member -NotePropertyMembers @{thumbprint=$thumb;unsigned=$sha;package=(Get-FileHash -LiteralPath $pkg).Hash;dll=(Get-FileHash -LiteralPath "$Work/post/Samdive.dll").Hash;certificate=(Get-FileHash -LiteralPath $cer).Hash;expiry=$cert.NotAfter.ToUniversalTime().ToString('o')}
} finally {
 try {if ($trusted) {Remove-Item -LiteralPath $store -ErrorAction Stop}}
 catch {$phase='cleanup-trust';throw}
 finally {
  try {if ($cert) {Remove-Item -LiteralPath "Cert:\CurrentUser\My\$($cert.Thumbprint)" -DeleteKey -ErrorAction Stop}}
  catch {$phase='cleanup-key';throw}
 }
}
$phase='public-manifest'
$target='SHA256SUMS.txt'
Set-Content "$out/README-zh-CN.txt" "UNVERIFIED 测试包，未经真机验证。版本 0.1.4.0，来源 $($selection.selected)。仅在主人另行授权并核验摘要后安装。"
$names=@('UNVERIFIED.msix','UNVERIFIED.cer','README-zh-CN.txt')
$lines=foreach ($n in $names) {"$((Get-FileHash -LiteralPath "$out/$n").Hash)  $n"}
Set-Content "$out/SHA256SUMS.txt" $lines -Encoding ascii
if (@(Get-ChildItem $out -Force).Count -ne 4) {throw 'Unexpected public files'}
$selection | Add-Member -NotePropertyName sums -NotePropertyValue (Get-FileHash -LiteralPath "$out/SHA256SUMS.txt").Hash
$selection | ConvertTo-Json -Depth 8 | Set-Content "$Work/selection.json"

} catch {
 $detail=@{label='cloud';stage=$phase;type=$_.Exception.GetType().Name;path=$target;
           reason=$phase;line=$_.InvocationInfo.ScriptLineNumber;hresult=$_.Exception.HResult;exit=$externalExit}
 Write-Host ('CLOUD_FAILURE '+($detail | ConvertTo-Json -Compress))
 $report=Get-Content -LiteralPath "$Work/report.json" -Raw | ConvertFrom-Json -AsHashtable
 $report['failures']=@($report['failures'])+@('cloud-'+$phase)
 $report['failureDetails']=@($report['failureDetails'])+@($detail)
 $report | ConvertTo-Json -Depth 64 | Set-Content -LiteralPath "$Work/report.json" -Encoding utf8NoBOM
 throw "Cloud signing stopped at $phase"
}
