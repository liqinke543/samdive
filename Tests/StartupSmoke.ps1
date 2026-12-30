# Run from a dedicated 64-bit Windows PowerShell 5.1 -MTA process.
# The caller supplies a trusted, already running ETW adapter. See StartupSmoke.md.
param(
    [ValidateSet('Original','Diagnostic','Candidate')][string]$Variant='Original',
    [version]$Version='0.1.2.0',
    [string]$ExpectedDllSha256,
    [scriptblock]$ReadTrace,
    [switch]$IsolatedLab
)
$ErrorActionPreference='Stop'
Set-StrictMode -Version Latest
function Skip-Trial([string]$Reason) { Write-Output "UNVERIFIED $Reason"; exit 2 }
if (!$IsolatedLab -or $env:OS -ne 'Windows_NT' -or ![Environment]::UserInteractive -or
    ![Environment]::Is64BitProcess -or
    $PSVersionTable.PSEdition -ne 'Desktop' -or [Threading.Thread]::CurrentThread.GetApartmentState() -ne 'MTA') {
    Skip-Trial 'requires isolated interactive Windows 11 x64 and Windows PowerShell -MTA'
}
if (!$ReadTrace -or $ExpectedDllSha256 -notmatch '^[0-9a-f]{64}$') { Skip-Trial 'missing ETW adapter or build digest' }
$phase='preflight'
$trial=0
try {
Add-Type -AssemblyName UIAutomationClient,UIAutomationTypes
Add-Type -TypeDefinition @'
using System;
using System.Text;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Diagnostics.Tracing;
[ComImport,Guid("45BA127D-10A8-46EA-8AB7-56EA9078943C")]
class Manager {}
[ComImport,Guid("2E941141-7F97-4756-BA1D-9DECDE894A3D"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IActivate {
    [PreserveSig] int ActivateApplication([MarshalAs(UnmanagedType.LPWStr)] string id,
        [MarshalAs(UnmanagedType.LPWStr)] string args,uint options,out uint process);
}
[EventSource(Name="Samdive-Startup",Guid="79174622-e1af-4203-93b5-4551813f1030")]
public sealed class Calibration : EventSource {
    [Event(6)] public void Probe(int nonce) { WriteEvent(6,nonce); }
}
public static class LabWindow {
    [DllImport("kernel32",CharSet=CharSet.Unicode,ExactSpelling=true)]
    static extern int GetPackageFullName(IntPtr process,ref uint n,StringBuilder name);
    [DllImport("user32")] static extern IntPtr OpenInputDesktop(uint flags,bool inherit,uint access);
    [DllImport("user32")] static extern bool CloseDesktop(IntPtr desktop);
    [DllImport("user32")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32")] static extern uint GetWindowThreadProcessId(IntPtr h,out uint pid);
    [DllImport("user32")] static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32")] static extern bool IsIconic(IntPtr h);
    [DllImport("dwmapi")] static extern int DwmGetWindowAttribute(IntPtr h,uint key,out int value,int size);
    [DllImport("user32")] static extern IntPtr SendMessageTimeout(IntPtr h,uint msg,IntPtr w,IntPtr l,uint flags,uint ms,out UIntPtr result);
    public static bool Interactive() {
        IntPtr d=OpenInputDesktop(0,false,0x0100);
        if(d==IntPtr.Zero) return false;
        CloseDesktop(d);
        uint owner;
        int session=Process.GetCurrentProcess().SessionId;
        return session!=0 && GetWindowThreadProcessId(GetForegroundWindow(),out owner)!=0 &&
            Process.GetProcessById((int)owner).SessionId==session;
    }
    public static int Start(string id) {
        uint pid;
        int hr=((IActivate)new Manager()).ActivateApplication(id,null,0,out pid);
        Marshal.ThrowExceptionForHR(hr);
        return (int)pid;
    }
    public static bool Owns(Process p,string name) {
        uint n=256;
        var value=new StringBuilder((int)n);
        return p.SessionId==Process.GetCurrentProcess().SessionId &&
            GetPackageFullName(p.Handle,ref n,value)==0 && value.ToString()==name;
    }
    public static bool Visible(IntPtr h,int pid) {
        uint owner; int cloaked; UIntPtr result;
        return h!=IntPtr.Zero && GetWindowThreadProcessId(h,out owner)!=0 && owner==pid &&
            IsWindowVisible(h) && !IsIconic(h) && DwmGetWindowAttribute(h,14,out cloaked,4)==0 &&
            cloaked==0 && SendMessageTimeout(h,0,IntPtr.Zero,IntPtr.Zero,2,1000,out result)!=IntPtr.Zero;
    }
}
'@
function Assert-Desktop {
    if (![LabWindow]::Interactive()) { Skip-Trial 'no unlocked interactive desktop' }
}
function Get-Button([IntPtr]$Handle,[string]$Label) {
    $root=[Windows.Automation.AutomationElement]::FromHandle($Handle)
    $condition=[Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::NameProperty,$Label)
    $button=$root.FindFirst([Windows.Automation.TreeScope]::Descendants,$condition)
    if ($button -and $button.Current.ProcessId -eq $app.Id -and !$button.Current.IsOffscreen -and
        $button.Current.IsEnabled -and $button.Current.ControlType -eq [Windows.Automation.ControlType]::Button) {
        return $button
    }
}
function Invoke-Button($Button) {
    if (!$Button) { throw 'button unavailable' }
    $Button.GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke()
}
function Assert-Trace([int]$ProcessId,[datetime]$Since) {
    $events=@(& $ReadTrace $ProcessId $Since)
    if ($events -contains '5/0') { throw 'resource dictionary mismatch' }
    if ($events -contains '2' -or $events -contains 'LOSS') { throw 'fault or trace loss' }
    if ($Variant -eq 'Diagnostic' -and ($events -contains '1/6' -or $events -contains '1/14')) { throw 'wrong variant' }
    $steps=@(1,2,3,4,5,18,7,8,9,10,15,11,12,13,16,17)
    if ($Variant -eq 'Candidate') { $steps+=@(6,14) }
    foreach ($step in $steps) { if ($events -notcontains "1/$step") { return $false } }
    return ($events -contains '3' -and $events -contains '5/1')
}
function Assert-NoCrashes {
    $last=(Get-WinEvent -LogName Application -MaxEvents 1).RecordId
    if ($last -lt $bookmark) { throw 'log reset' }
    $query="*[System[EventRecordID > $bookmark and (EventID=1000 or EventID=1001 or EventID=1002 or EventID=1026)]]"
    $reader=[Diagnostics.Eventing.Reader.EventLogReader]::new([Diagnostics.Eventing.Reader.EventLogQuery]::new('Application',[Diagnostics.Eventing.Reader.PathType]::LogName,$query))
    try { if ($null -ne $reader.ReadEvent()) { throw 'new error in isolated lab' } }
    finally { $reader.Dispose() }
}
Assert-Desktop
$os=Get-CimInstance Win32_OperatingSystem
if ($os.ProductType -ne 1 -or [int]$os.BuildNumber -lt 22000) { Skip-Trial 'requires client OS' }
$package=@(Get-AppxPackage -Name Samdive.Windows.Test)
$expected="Samdive.Windows.Test_${Version}_x64__tcjbs1t5bf2yp"
if ($package.Count -ne 1 -or $package[0].PackageFullName -cne $expected -or
    ($Variant -eq 'Original' -and $Version -ne [version]'0.1.2.0')) { Skip-Trial 'wrong package identity' }
$pkg=$package[0]
$manifest=Get-AppxPackageManifest -Package $expected
$entry=$manifest.Package.Applications.Application
if ($entry.Id -cne 'Samdive' -or $entry.Executable -cne 'Samdive.exe') { Skip-Trial 'wrong entry' }
if ((Get-FileHash -LiteralPath (Join-Path $pkg.InstallLocation 'Samdive.dll')).Hash -ne $ExpectedDllSha256) { Skip-Trial 'wrong build' }
$pauseLabel=[string][char]0x6682+[char]0x505c
$resumeLabel=-join [char[]]@(0x6062,0x590d,0x7f16,0x8f91)
$quitLabel=[string][char]0x9000+[char]0x51fa
$bookmark=(Get-WinEvent -LogName Application -MaxEvents 1).RecordId
$probe=[Calibration]::new()
$trials=@()
foreach ($trial in 1,2) {
    $phase='calibration'
    Assert-Desktop
    if (Get-Process -Name Samdive -ErrorAction SilentlyContinue) { Skip-Trial 'existing instance' }
    $nonce=Get-Random -Minimum 1 -Maximum 2000000000
    $since=[datetime]::UtcNow
    $probe.Probe($nonce)
    $clock=[Diagnostics.Stopwatch]::StartNew()
    while (@(& $ReadTrace $PID $since) -notcontains "6/$nonce") {
        if ($clock.Elapsed.TotalSeconds -gt 5) { Skip-Trial 'ETW probe missing' }
        Start-Sleep -Milliseconds 200
    }
    $phase='activation'
    $since=[datetime]::UtcNow
    $clock.Restart()
    $appId=[LabWindow]::Start($pkg.PackageFamilyName+'!Samdive')
    Write-Output "ACTIVATED $Variant trial=$trial pid=$appId"
    $app=[Diagnostics.Process]::GetProcessById($appId)
    if (![LabWindow]::Owns($app,$expected) -or $app.StartTime.ToUniversalTime() -lt $since -or
        $app.MainModule.FileName -ne (Join-Path $pkg.InstallLocation 'Samdive.exe')) { throw 'unexpected process' }
    $phase='window'
    do {
        Assert-Desktop
        if ($app.HasExited) { throw 'early exit' }
        $app.Refresh()
        $h=$app.MainWindowHandle
        $ready=[LabWindow]::Visible($h,$app.Id) -and ($Variant -eq 'Original' -or (Assert-Trace $app.Id $since))
        if ($clock.Elapsed.TotalSeconds -gt 15) { throw 'readiness deadline' }
        if (!$ready) { Start-Sleep -Milliseconds 200 }
    } until ($ready)
    $phase='response'
    $clock.Restart()
    foreach ($sample in 0..30) {
        while ($clock.Elapsed.TotalSeconds -lt $sample) { Start-Sleep -Milliseconds 25 }
        Assert-Desktop
        if ($app.HasExited -or ![LabWindow]::Visible($h,$app.Id) -or $clock.Elapsed.TotalSeconds -gt ($sample+1.5)) { throw 'unresponsive' }
        if ($sample -in 0,15,30) {
            foreach ($label in $pauseLabel,$resumeLabel) {
                $next=if ($label -eq $pauseLabel) { $resumeLabel } else { $pauseLabel }
                $timer=[Diagnostics.Stopwatch]::StartNew()
                Invoke-Button (Get-Button $h $label)
                do {
                    Start-Sleep -Milliseconds 50
                    $changed=Get-Button $h $next
                    if ($timer.Elapsed.TotalSeconds -gt 2) { throw 'no state change' }
                } until ($changed)
            }
        }
    }
    $phase='quit'
    Invoke-Button (Get-Button $h $quitLabel)
    if (!$app.WaitForExit(10000) -or $app.ExitCode -ne 0) { throw 'abnormal exit' }
    $trials+=@{ProcessId=$app.Id;Since=$since}
    Assert-NoCrashes
    Write-Output "OBSERVED $Variant trial=$trial"
}
$phase='postflight'
Start-Sleep -Seconds 60
Assert-NoCrashes
if ($Variant -eq 'Original') { Skip-Trial 'original has no Loaded instrumentation' }
foreach ($run in $trials) {
    if (!(Assert-Trace $run.ProcessId $run.Since)) { Skip-Trial 'incomplete trace' }
}
Write-Output "PASS $Variant"
exit 0
} catch {
    Write-Output "FAIL $Variant trial=$trial phase=$phase HRESULT=$($_.Exception.HResult)"
    exit 1
}
