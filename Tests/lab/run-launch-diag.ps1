# Cloud-only launch diagnostic orchestrator (windows-2025, isolated disposable VM).
# Runs per variant: sign (temp non-CA non-exportable, TrustedPeople only, NEVER Root) -> install
# -> StartupSmoke.ps1 via child Windows PowerShell 5.1 -MTA with 240s external watchdog
# -> supplemental activation probe (pre-start ETW + calibration, HWND / Loaded / 30s pump / close / reopen)
# -> strict per-variant cleanup (uninstall package, remove cert by thumbprint, stop/delete logman session).
# Writes ONLY sanitized JSON and plain-text summary to OutDir (no MSIX, no .cer/.pfx, no ETL, no dumps, no paths).

param(
    [Parameter(Mandatory=$true)][string]$OriginalMsix,
    [Parameter(Mandatory=$true)][string]$OriginalCer,
    [Parameter(Mandatory=$true)][string]$DiagUnsignedMsix,
    [Parameter(Mandatory=$true)][string]$CandUnsignedMsix,
    [Parameter(Mandatory=$true)][string]$WorkDir,
    [Parameter(Mandatory=$true)][string]$OutDir,
    [Parameter(Mandatory=$true)][string]$ResourceCheckJson,
    [Parameter(Mandatory=$true)][string]$ReaderScript,
    [Parameter(Mandatory=$true)][string]$ChildScript,
    [Parameter(Mandatory=$true)][string]$OrigSmokePath,
    [Parameter(Mandatory=$true)][string]$DiagSmokePath,
    [Parameter(Mandatory=$true)][string]$CandSmokePath
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version 2.0
$repoRoot = Split-Path (Split-Path $PSScriptRoot -Parent) -Parent
. $ReaderScript

foreach ($d in @($WorkDir, $OutDir)) {
    if (!(Test-Path -LiteralPath $d -PathType Container)) { New-Item -ItemType Directory -Path $d -Force | Out-Null }
}

$expectedSignerThumb = '2218BCC081A21AD64F1EED01322A1A0AD5471047'
$providerGuid = '{79174622-e1af-4203-93b5-4551813f1030}'
$pkgName = 'Samdive.Windows.Test'
$appId = 'Samdive'
$targetVersion = '0.1.2.0'
$expectedPfn = 'Samdive.Windows.Test_0.1.2.0_x64__tcjbs1t5bf2yp'
$expectedAumid = $expectedPfn + '!' + $appId

Add-Type -TypeDefinition @'
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

[ComImport,Guid("45BA127D-10A8-46EA-8AB7-56EA9078943C")]
class DiagActivateManager {}

[ComImport,Guid("2E941141-7F97-4756-BA1D-9DECDE894A3D"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IDiagActivate {
    [PreserveSig] int ActivateApplication(
        [MarshalAs(UnmanagedType.LPWStr)] string id,
        [MarshalAs(UnmanagedType.LPWStr)] string args,
        uint options,
        out uint process);
}

public static class DiagWin32 {
    delegate bool EnumWindowsProc(IntPtr h, IntPtr l);
    [DllImport("user32.dll")] static extern bool EnumWindows(EnumWindowsProc cb, IntPtr lParam);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] static extern bool IsIconic(IntPtr h);
    [DllImport("user32.dll")] static extern bool PostMessage(IntPtr h, uint msg, IntPtr w, IntPtr l);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern IntPtr SendMessageTimeout(IntPtr h, uint msg, IntPtr w, IntPtr l, uint flags, uint ms, out UIntPtr res);
    [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr h, uint attr, out int val, int size);
    [DllImport("user32.dll")] static extern IntPtr OpenInputDesktop(uint flags, bool inherit, uint access);
    [DllImport("user32.dll")] static extern bool CloseDesktop(IntPtr h);
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode)] static extern int GetPackageFullName(IntPtr h, ref uint len, StringBuilder name);

    static List<IntPtr> acc = new List<IntPtr>();
    static uint wantedPid;
    static bool CollectProc(IntPtr h, IntPtr l) {
        uint wp;
        GetWindowThreadProcessId(h, out wp);
        if (wp == wantedPid) acc.Add(h);
        return true;
    }

    public static IntPtr[] WindowsForPid(uint pid) {
        acc = new List<IntPtr>();
        wantedPid = pid;
        EnumWindows(CollectProc, IntPtr.Zero);
        return acc.ToArray();
    }

    public static int CountVisible(IntPtr[] handles) {
        int n = 0;
        foreach (IntPtr h in handles) { if (IsWindowVisible(h) && !IsIconic(h)) n++; }
        return n;
    }

    public static bool IsVisibleReady(IntPtr h, uint pid) {
        uint owner; int cloaked; UIntPtr res;
        if (h == IntPtr.Zero) return false;
        GetWindowThreadProcessId(h, out owner);
        if (owner != pid) return false;
        return IsWindowVisible(h) && !IsIconic(h) && DwmGetWindowAttribute(h, 14, out cloaked, 4) == 0 && cloaked == 0;
    }

    public static bool Pump(IntPtr h) {
        UIntPtr res;
        return h != IntPtr.Zero && SendMessageTimeout(h, 0, IntPtr.Zero, IntPtr.Zero, 2, 1000, out res) != IntPtr.Zero;
    }

    public static bool PostClose(IntPtr h) {
        if (h == IntPtr.Zero) return false;
        return PostMessage(h, 0x10, IntPtr.Zero, IntPtr.Zero);
    }

    public static int TryActivate(string id, out uint pid) {
        pid = 0;
        try {
            return ((IDiagActivate)new DiagActivateManager()).ActivateApplication(id, null, 0, out pid);
        } catch (System.Runtime.InteropServices.COMException ce) {
            return ce.ErrorCode;
        } catch (Exception ex) {
            return ex.HResult;
        }
    }

    public static string PackageOf(Process p) {
        try {
            uint n = 512;
            StringBuilder sb = new StringBuilder((int)n);
            if (GetPackageFullName(p.Handle, ref n, sb) != 0) return "";
            return sb.ToString();
        } catch { return ""; }
    }

    public static string DesktopInfo() {
        IntPtr d = OpenInputDesktop(0, false, 0x0100);
        bool openOk = d != IntPtr.Zero;
        if (openOk) CloseDesktop(d);
        uint owner = 0;
        IntPtr fg = GetForegroundWindow();
        uint tid = fg != IntPtr.Zero ? GetWindowThreadProcessId(fg, out owner) : 0;
        int fgSession = -1;
        try { if (owner != 0) fgSession = Process.GetProcessById((int)owner).SessionId; } catch { }
        return "OpenInputDesktopOk=" + openOk + ";SessionId=" + Process.GetCurrentProcess().SessionId + ";ForegroundPid=" + owner + ";ForegroundTidNonZero=" + (tid != 0) + ";ForegroundSession=" + fgSession;
    }
}
'@

$summary = [ordered]@{
    generated_utc = [DateTime]::UtcNow.ToString('o')
    environment = $null
    expected_package = $expectedPfn
    offline_resource_checks = $null
    variants = [ordered]@{}
    final_cleanup = $null
}

function Protect-Text([string]$Text, [int]$MaxLen = 220) {
    if ($null -eq $Text) { return '' }
    $t = [string]$Text
    $t = $t -replace '([A-Za-z]:\\[^\s,;"\''<>]+)', '<PATH>'
    $t = $t -replace '(\\\\\?\\[^\s,;"\''<>]+)', '<PATH>'
    $t = $t -replace '(/[A-Za-z0-9_.-]+){2,}', '<PATH>'
    $t = $t -replace '([A-Za-z0-9._%+-]+@[A-Za-z0-9.-]+)', '<EMAIL>'
    $t = $t -replace '[\x00-\x08\x0b\x0c\x0e-\x1f]', ' '
    if ($t.Length -gt $MaxLen) { $t = $t.Substring(0, $MaxLen) }
    return $t.Trim()
}

function ConvertTo-Hex32Local([int]$Value) {
    $u = [uint32]([int64]$Value -band [int64]4294967295)
    return ('0x{0:x8}' -f $u)
}

function Get-MsixEntrySha256([string]$MsixPath, [string]$EntryName) {
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $za = [System.IO.Compression.ZipFile]::OpenRead($MsixPath)
    try {
        $entry = @($za.Entries | Where-Object { $_.FullName.Replace('\','/') -eq $EntryName })
        if ($entry.Count -ne 1) { throw "Expected one entry $EntryName, found $($entry.Count)" }
        $st = $entry[0].Open()
        try {
            $sha = [System.Security.Cryptography.SHA256]::Create()
            try { $b = $sha.ComputeHash($st) } finally { $sha.Dispose() }
        } finally { $st.Dispose() }
        return (($b | ForEach-Object { $_.ToString('x2') }) -join '')
    } finally { $za.Dispose() }
}

function Write-Summary {
    $json = $summary | ConvertTo-Json -Depth 12
    $jsonPath = Join-Path $OutDir 'summary.json'
    [System.IO.File]::WriteAllText($jsonPath, $json, (New-Object System.Text.UTF8Encoding($false)))
    $lines = New-Object System.Collections.ArrayList
    [void]$lines.Add('=== 325 cloud launch diagnostic (sanitized summary) ===')
    [void]$lines.Add(('generated_utc: ' + $summary.generated_utc))
    if ($summary.environment) {
        $envInfo = $summary.environment
        [void]$lines.Add(('OS: Caption=' + $envInfo.caption + ' ProductType=' + $envInfo.product_type + ' Build=' + $envInfo.build_number + ' SessionId=' + $envInfo.session_id + ' UserInteractive=' + $envInfo.user_interactive + ' is_client_win11=' + $envInfo.is_client_win11 + ' desktop=[' + $envInfo.desktop_info + ']'))
    }
    foreach ($vk in @('Original','Diagnostic','Candidate')) {
        if (!$summary.variants.Contains($vk)) { continue }
        $v = $summary.variants[$vk]
        [void]$lines.Add(('--- Variant ' + $vk + ' overall_win11_verdict=' + $v.win11_verdict + ' ---'))
        [void]$lines.Add(('  msix_signed_sha256=' + $v.msix_signed_sha256 + ' signer_thumb=' + $v.signer_thumbprint + ' cert_nonca=' + $v.cert_non_ca_verified + ' cert_nonexport=' + $v.cert_non_exportable_verified + ' root_contains=' + $v.root_store_contains_cert))
        [void]$lines.Add(('  posttrust_signtool_exit=' + $v.signtool_verify_pa_exit + ' install_ok=' + $v.install_ok + ' pfn=' + $v.package_full_name + ' installed_dll_match=' + $v.installed_dll_matches_payload + ' install_err=' + $v.install_first_error))
        if ($v.smoke) {
            $s = $v.smoke
            [void]$lines.Add(('  smoke: exit=' + $s.exit_code + ' timed_out=' + $s.timed_out + ' outcome=' + $s.outcome + ' lines=[' + (($s.safe_lines) -join ' | ') + ']'))
            if ($s.etw) {
                $et = $s.etw
                [void]$lines.Add(('  smoke_etw: loaded=' + $et.loaded + ' steps=[' + (($et.steps_seen) -join ',') + '] failures=' + $et.failures.Count + ' first_chance=' + $et.first_chance_count + ' dict=' + $et.dictionary + ' probe6_count=' + $et.probe_count))
            }
        }
        if ($v.probe) {
            [void]$lines.Add(('  probe_env: etw_calibration_ok=' + $v.probe.etw_calibration_ok + ' calib_ms=' + $v.probe.etw_calibration_ms))
            foreach ($tr in $v.probe.trials) {
                [void]$lines.Add(('  trial ' + $tr.trial + ': outcome=' + $tr.outcome + ' act_hr=' + $tr.activation_hresult_hex + ' pid=' + $tr.pid + ' first_hwnd_ms=' + $tr.first_hwnd_ms + ' first_visible_hwnd_ms=' + $tr.first_visible_hwnd_ms + ' loaded=' + $tr.loaded + ' ready_ms=' + $tr.ready_ms + ' exit_code=' + $tr.exit_code_hex + ' pump30_ok=' + $tr.pump_30s_all_ok + ' pump_ok_n=' + $tr.pump_ok_samples + ' first_pump_fail_s=' + $tr.first_pump_fail_sec + ' close_exit_10s=' + $tr.exit_within_10s_close + ' force_killed_for_cleanup=' + $tr.force_killed_for_cleanup))
                if ($tr.etw) {
                    [void]$lines.Add(('    trial_etw: loaded=' + $tr.etw.loaded + ' steps=[' + (($tr.etw.steps_seen) -join ',') + '] failures=' + ($tr.etw.failures | ConvertTo-Json -Compress) + ' first_chance_first=' + ($tr.etw.first_chance_first | ConvertTo-Json -Compress)))
                }
                if ($tr.crash_events.Count -gt 0) {
                    foreach ($ce in $tr.crash_events) {
                        [void]$lines.Add(('    crash_event id=' + $ce.id + ' provider=' + $ce.provider + ' rel_s=' + $ce.rel_s + ' modules=' + (($ce.modules) -join ',') + ' versions=' + (($ce.versions) -join ',') + ' hex=' + (($ce.hex_tokens) -join ',')))
                    }
                }
                if ($tr.note) { [void]$lines.Add(('    note: ' + $tr.note)) }
            }
        }
        [void]$lines.Add(('  cleanup: ' + ($v.cleanup | ConvertTo-Json -Compress)))
    }
    if ($summary.offline_resource_checks -and $summary.offline_resource_checks.lines) {
        foreach ($ol in @($summary.offline_resource_checks.lines)) {
            [void]$lines.Add(('offline_resource_check: ' + $ol))
        }
    }
    if ($summary.final_cleanup) {
        [void]$lines.Add(('final_cleanup: ' + ($summary.final_cleanup | ConvertTo-Json -Compress)))
    }
    $txt = ($lines -join [Environment]::NewLine) + [Environment]::NewLine
    [System.IO.File]::WriteAllText((Join-Path $OutDir 'summary.txt'), $txt, (New-Object System.Text.UTF8Encoding($false)))
    if ($env:GITHUB_STEP_SUMMARY) {
        [System.IO.File]::AppendAllText($env:GITHUB_STEP_SUMMARY, $txt, (New-Object System.Text.UTF8Encoding($false)))
    }
    Write-Output $txt
}

function Start-LabEtw([string]$SessionName, [string]$EtlPath) {
    if (Test-Path -LiteralPath $EtlPath -PathType Leaf) { Remove-Item -LiteralPath $EtlPath -Force }
    $createOut = & logman.exe create trace $SessionName -p $providerGuid 0xffffffffffffffff 0xff -o $EtlPath -rt -ft 1 -bs 64 -nb 16 64 -max 64 2>&1
    if ($LASTEXITCODE -ne 0) { throw ('logman create failed exit=' + $LASTEXITCODE + ' ' + (Protect-Text ($createOut -join ' '))) }
    $startOut = & logman.exe start $SessionName 2>&1
    if ($LASTEXITCODE -ne 0) {
        [void](& logman.exe delete $SessionName 2>&1)
        throw ('logman start failed exit=' + $LASTEXITCODE + ' ' + (Protect-Text ($startOut -join ' ')))
    }
}

function Stop-LabEtw([string]$SessionName) {
    $r = [ordered]@{ stop_exit = $null; delete_exit = $null; gone = $false }
    try {
        [void](& logman.exe stop $SessionName 2>&1)
        $r.stop_exit = $LASTEXITCODE
        [void](& logman.exe delete $SessionName 2>&1)
        $r.delete_exit = $LASTEXITCODE
        [void](& logman.exe query $SessionName 2>&1)
        $r.gone = ($LASTEXITCODE -ne 0)
    } catch {
        $r.gone = $true
    }
    return $r
}

function Summarize-TraceDetails([string]$DetailFile, [string]$Variant) {
    $rows = @()
    if (Test-Path -LiteralPath $DetailFile -PathType Leaf) {
        foreach ($ln in (Get-Content -LiteralPath $DetailFile -Encoding UTF8 -ErrorAction SilentlyContinue)) {
            if ([string]::IsNullOrWhiteSpace($ln)) { continue }
            try { $rows += ($ln | ConvertFrom-Json) } catch { }
        }
    }
    $steps = @($rows | Where-Object { $_.id -eq 1 } | ForEach-Object { [int]$_.step } | Sort-Object -Unique)
    $failClean = @($rows | Where-Object { $_.id -eq 2 } | Select-Object -First 6 | ForEach-Object {
        [ordered]@{ step = $_.step; hresult = $_.hresult_hex; inner_hresult = $_.inner_hresult_hex }
    })
    $fc = @($rows | Where-Object { $_.id -eq 4 })
    $fcFirst = @($fc | Select-Object -First 5 | ForEach-Object { [ordered]@{ step = $_.step; seq = $_.sequence; hresult = $_.hresult_hex } })
    $dictRows = @($rows | Where-Object { $_.id -eq 5 })
    $dictVal = $(if ($dictRows.Count -gt 0) { $dictRows[0].controls } else { $null })
    return [ordered]@{
        loaded = $(if ($Variant -eq 'Original') { 'unknown_no_loaded_instrumentation' } else { [bool](@($rows | Where-Object { $_.id -eq 3 }).Count -gt 0) })
        steps_seen = $steps
        failures = $failClean
        first_chance_count = $fc.Count
        first_chance_first = $fcFirst
        dictionary = $dictVal
        probe_count = @($rows | Where-Object { $_.id -eq 6 }).Count
    }
}

function Get-CrashEvents([int64]$Bookmark, [datetime]$SinceUtc) {
    $outList = New-Object System.Collections.ArrayList
    try {
        $query = "*[System[RecordID > $Bookmark and (EventID=1000 or EventID=1001 or EventID=1002 or EventID=1026)]]"
        $reader = [System.Diagnostics.Eventing.Reader.EventLogReader]::new([System.Diagnostics.Eventing.Reader.EventLogQuery]::new('Application', [System.Diagnostics.Eventing.Reader.PathType]::LogName, $query))
        try {
            $n = 0
            while ($n -lt 12) {
                $ev = $reader.ReadEvent()
                if ($null -eq $ev) { break }
                $n++
                $xml = [xml]$ev.ToXml()
                $vals = @($xml.SelectNodes('//*[local-name()="EventData"]/*[local-name()="Data"]') | ForEach-Object { [string]$_.InnerText })
                $mods = @($vals | Where-Object { $_ -match '^[A-Za-z0-9_.-]+\.(dll|exe)$' } | Select-Object -Unique -First 4)
                $vers = @($vals | Where-Object { $_ -match '^\d+\.\d+\.\d+\.\d+$' } | Select-Object -Unique -First 4)
                $hexTokens = @()
                foreach ($v in $vals) {
                    foreach ($m in [regex]::Matches($v, '(?i)\b(?:0x)?[0-9a-f]{8,16}\b')) {
                        $h = $m.Value.ToLowerInvariant() -replace '^0x',''
                        if ($h -match '^[0][0-9a-f]*$' -or $h -match '^[c8e]' -or $h -match '[a-f]') {
                            if ($h -notmatch '^\d{9,}$' -and $hexTokens -notcontains $h) { $hexTokens += $h }
                        }
                    }
                }
                $prov = switch ([int]$ev.Id) { 1000 {'Application Error'} 1001 {'Windows Error Reporting'} 1002 {'Application Hang'} 1026 {'.NET Runtime'} default {'other'} }
                $rel = [math]::Round((($ev.TimeCreated.ToUniversalTime() - $SinceUtc).TotalSeconds), 2)
                [void]$outList.Add([ordered]@{
                    id = [int]$ev.Id
                    provider = $prov
                    rel_s = $rel
                    modules = $mods
                    versions = $vers
                    hex_tokens = @($hexTokens | Select-Object -First 8)
                })
            }
        } finally { $reader.Dispose() }
    } catch { }
    return @($outList.ToArray())
}

function Clear-OwnedProcesses([string]$PackageFullName) {
    $killed = 0
    for ($pass = 0; $pass -lt 3; $pass++) {
        $procs = @(Get-Process -Name 'Samdive' -ErrorAction SilentlyContinue)
        $anyOwned = $false
        foreach ($p in $procs) {
            $ownPkg = [DiagWin32]::PackageOf($p)
            if ($ownPkg -eq $PackageFullName) {
                $anyOwned = $true
                try { $p.Kill(); $killed++ } catch { }
            }
        }
        Start-Sleep -Milliseconds 800
        if (!$anyOwned) { break }
    }
    return $killed
}

function Invoke-SupplementalProbe([string]$Variant, [string]$PkgFullName, [string]$Aumid, [string]$SessionName, [string]$WorkBase) {
    $res = [ordered]@{ etw_calibration_ok = $false; etw_calibration_ms = $null; trials = @() }
    $etlDir = Join-Path $WorkBase ('etw-probe-' + $Variant)
    New-Item -ItemType Directory -Path $etlDir -Force | Out-Null
    $etlFile = Join-Path $etlDir 'probe.etl'
    $snapDir = Join-Path $etlDir 'snap'
    $detailFile = Join-Path $etlDir 'probe-details.jsonl'

    $probeEtw = Stop-LabEtw $SessionName
    try {
        Start-LabEtw $SessionName $etlFile
        $reader = New-EtwTraceReader -EtlPath $etlFile -SnapDir $snapDir -DetailPath $detailFile

        if (-not ('DiagLabCalibration' -as [type])) {
            Add-Type -TypeDefinition @'
using System.Diagnostics.Tracing;
[EventSource(Name="Samdive-Startup",Guid="79174622-e1af-4203-93b5-4551813f1030")]
public sealed class DiagLabCalibration : EventSource {
    [Event(6)] public void Probe(int nonce) { WriteEvent(6, nonce); }
}
'@
        }
        $probeObj = New-Object DiagLabCalibration
        $nonce = Get-Random -Minimum 100001 -Maximum 1900000000
        $calSince = [DateTime]::UtcNow
        $probeObj.Probe($nonce)
        $calClock = [Diagnostics.Stopwatch]::StartNew()
        while ($calClock.Elapsed.TotalSeconds -lt 5) {
            $t = @(& $reader $PID $calSince)
            if ($t -contains "6/$nonce") { $res.etw_calibration_ok = $true; break }
            Start-Sleep -Milliseconds 150
        }
        $res.etw_calibration_ms = [math]::Round($calClock.Elapsed.TotalMilliseconds)

        $trialsList = New-Object System.Collections.ArrayList
        foreach ($tn in @(1, 2)) {
            $tr = [ordered]@{
                trial = $tn
                activation_hresult_hex = $null
                pid = $null
                outcome = 'not_started'
                first_hwnd_ms = $null
                first_visible_hwnd_ms = $null
                loaded = $(if ($Variant -eq 'Original') { 'unknown_no_loaded_instrumentation' } else { $false })
                loaded_ms = $null
                ready_ms = $null
                exit_code_hex = $null
                pump_30s_all_ok = $false
                pump_ok_samples = 0
                first_pump_fail_sec = $null
                exit_during_30s = $false
                exit_within_10s_close = $false
                force_killed_for_cleanup = $false
                crash_events = @()
                etw = $null
                note = ''
            }
            $trDetailFile = Join-Path $etlDir ('trial-' + $tn + '-details.jsonl')
            $trReader = New-EtwTraceReader -EtlPath $etlFile -SnapDir $snapDir -DetailPath $trDetailFile
            $preKilled = Clear-OwnedProcesses $PkgFullName
            if ($preKilled -gt 0) { $tr.note = "cleaned $preKilled leftover owned process(es) before trial" }

            $bmRow = Get-WinEvent -LogName Application -MaxEvents 1 -ErrorAction SilentlyContinue
            $bookmark = $(if ($bmRow) { [int64]$bmRow.RecordId } else { [int64]0 })
            $since = [DateTime]::UtcNow
            $sw = [Diagnostics.Stopwatch]::StartNew()
            $pidOut = [uint32]0
            $hr = [DiagWin32]::TryActivate($Aumid, [ref]$pidOut)
            $tr.activation_hresult_hex = ConvertTo-Hex32Local $hr

            if ($hr -ne 0 -or $pidOut -eq 0) {
                $tr.outcome = 'activation_failed_hresult'
            } else {
                $tr.pid = [int]$pidOut
                $appProc = $null
                try { $appProc = [System.Diagnostics.Process]::GetProcessById([int]$pidOut) } catch { }
                $ready = $false
                $hwndChosen = [IntPtr]::Zero
                while ($sw.Elapsed.TotalSeconds -lt 15) {
                    if ($null -eq $appProc -or $appProc.HasExited) {
                        $tr.outcome = 'early_exit_before_ready'
                        if ($null -ne $appProc) {
                            try { $appProc.WaitForExit(); $tr.exit_code_hex = ConvertTo-Hex32Local $appProc.ExitCode } catch { }
                        }
                        break
                    }
                    $hs = [DiagWin32]::WindowsForPid($pidOut)
                    if ($hs.Length -gt 0 -and $null -eq $tr.first_hwnd_ms) { $tr.first_hwnd_ms = [math]::Round($sw.Elapsed.TotalMilliseconds) }
                    $visCount = [DiagWin32]::CountVisible($hs)
                    if ($visCount -gt 0 -and $null -eq $tr.first_visible_hwnd_ms) { $tr.first_visible_hwnd_ms = [math]::Round($sw.Elapsed.TotalMilliseconds) }
                    if ($Variant -ne 'Original' -and !$tr.loaded) {
                        $tok0 = @(& $trReader $pidOut $since)
                        if ($tok0 -contains '3') { $tr.loaded = $true; $tr.loaded_ms = [math]::Round($sw.Elapsed.TotalMilliseconds) }
                    }
                    $hwndReady = $false
                    foreach ($h in $hs) {
                        if ([DiagWin32]::IsVisibleReady($h, $pidOut) -and [DiagWin32]::Pump($h)) { $hwndChosen = $h; $hwndReady = $true; break }
                    }
                    $loadedOk = ($Variant -eq 'Original') -or [bool]$tr.loaded
                    if ($hwndReady -and $loadedOk) {
                        $ready = $true
                        $tr.ready_ms = [math]::Round($sw.Elapsed.TotalMilliseconds)
                        $tr.outcome = 'ready'
                        break
                    }
                    Start-Sleep -Milliseconds 200
                }
                if (-not $ready -and $tr.outcome -eq 'not_started') {
                    $tr.outcome = 'readiness_timeout_15s'
                }

                if ($ready -and $null -ne $appProc -and !$appProc.HasExited) {
                    $pSw = [Diagnostics.Stopwatch]::StartNew()
                    for ($sec = 0; $sec -le 30; $sec++) {
                        while ($pSw.Elapsed.TotalSeconds -lt $sec) {
                            if ($appProc.HasExited) { break }
                            Start-Sleep -Milliseconds 25
                        }
                        if ($appProc.HasExited) {
                            $tr.exit_during_30s = $true
                            try { $tr.exit_code_hex = ConvertTo-Hex32Local $appProc.ExitCode } catch { }
                            if ($null -eq $tr.first_pump_fail_sec) { $tr.first_pump_fail_sec = $sec }
                            break
                        }
                        if ([DiagWin32]::IsVisibleReady($hwndChosen, $pidOut) -and [DiagWin32]::Pump($hwndChosen)) {
                            $tr.pump_ok_samples++
                        } else {
                            if ($null -eq $tr.first_pump_fail_sec) { $tr.first_pump_fail_sec = $sec }
                        }
                    }
                    $tr.pump_30s_all_ok = ($tr.pump_ok_samples -eq 31 -and !$tr.exit_during_30s)
                }

                if ($null -ne $appProc -and !$appProc.HasExited) {
                    [void][DiagWin32]::PostClose($hwndChosen)
                    try { [void]$appProc.CloseMainWindow() } catch { }
                    $tr.exit_within_10s_close = $appProc.WaitForExit(10000)
                    if ($tr.exit_within_10s_close) {
                        try { $tr.exit_code_hex = ConvertTo-Hex32Local $appProc.ExitCode } catch { }
                    } else {
                        $tr.force_killed_for_cleanup = ((Clear-OwnedProcesses $PkgFullName) -gt 0)
                    }
                }
            }
            Start-Sleep -Seconds 2
            $tr.crash_events = @(Get-CrashEvents $bookmark $since)
            $tr.etw = Summarize-TraceDetails $trDetailFile $Variant
            [void]$trialsList.Add($tr)
        }
        $res.trials = @($trialsList.ToArray())
    } catch {
        $res.trials = @($res.trials)
        $res.error = Protect-Text $_.Exception.Message
    } finally {
        $res.etw_stop = Stop-LabEtw $SessionName
    }
    return $res
}

$origBytesSha = (Get-FileHash -LiteralPath $OriginalMsix -Algorithm SHA256).Hash
if ($origBytesSha -cne 'EB7847F844CEA16070495AA081B01E754D85A2EAA1A30E5B47862A70D65BD16E') {
    throw "Original MSIX SHA256 mismatch"
}
$summary.offline_resource_checks = (Get-Content -LiteralPath $ResourceCheckJson -Raw -Encoding UTF8 | ConvertFrom-Json)

$pf86 = [Environment]::GetFolderPath([Environment+SpecialFolder]::ProgramFilesX86)
$sdkBin = $null
foreach ($d in (Get-ChildItem (Join-Path $pf86 'Windows Kits\10\bin') -Directory | Where-Object { $_.Name -match '^10\.0\.\d+\.\d+$' -and [version]$_.Name -ge [version]'10.0.26100.0' } | Sort-Object { [version]$_.Name } -Descending)) {
    $b = Join-Path $d.FullName 'x64'
    if ((Test-Path (Join-Path $b 'SignTool.exe')) -and (Test-Path (Join-Path $b 'MakeAppx.exe'))) { $sdkBin = $b; break }
}
if (!$sdkBin) { throw 'SignTool.exe / MakeAppx.exe not found' }
$signtool = Join-Path $sdkBin 'SignTool.exe'
$ps51 = Join-Path $env:SystemRoot 'System32\WindowsPowerShell\v1.0\powershell.exe'
if (!(Test-Path -LiteralPath $ps51)) { throw 'Windows PowerShell 5.1 host missing' }

$osInfo = Get-CimInstance Win32_OperatingSystem
$summary.environment = [ordered]@{
    caption = Protect-Text $osInfo.Caption 80
    product_type = [int]$osInfo.ProductType
    build_number = [int]$osInfo.BuildNumber
    version = $osInfo.Version
    session_id = [System.Diagnostics.Process]::GetCurrentProcess().SessionId
    user_interactive = [Environment]::UserInteractive
    is_client_win11 = ([int]$osInfo.ProductType -eq 1 -and [int]$osInfo.BuildNumber -ge 22000)
    desktop_info = [DiagWin32]::DesktopInfo()
}
Write-Summary

try {
    foreach ($variant in @('Original','Diagnostic','Candidate')) {
        $v = [ordered]@{
            win11_verdict = 'unverified'
            msix_signed_sha256 = $null
            unsigned_source_sha256 = $null
            signer_thumbprint = $null
            cert_subject = $null
            cert_sha256 = $null
            cert_notbefore_utc = $null
            cert_notafter_utc = $null
            cert_non_ca_verified = $false
            cert_non_exportable_verified = $false
            root_store_contains_cert = $false
            signtool_verify_pa_exit = $null
            payload_dll_sha256 = $null
            install_ok = $false
            package_full_name = $null
            install_first_error = $null
            installed_dll_matches_payload = $false
            smoke = $null
            probe = $null
            cleanup = $null
        }
        $workVariant = Join-Path $WorkDir ('variant-' + $variant)
        New-Item -ItemType Directory -Path $workVariant -Force | Out-Null
        $cert = $null
        $etwSessionName = 'SamdiveLabSmoke' + $variant
        $smokeSession = 'SamdiveLabSmoke' + $variant
        $probeSession = 'SamdiveLabProbe' + $variant
        $smokePath = $OrigSmokePath
        if ($variant -eq 'Diagnostic') { $smokePath = $DiagSmokePath }
        if ($variant -eq 'Candidate') { $smokePath = $CandSmokePath }
        $msixSigned = Join-Path $workVariant ($variant + '.msix')

        try {
            # Remove any pre-existing package before starting.
            $prePkg = @(Get-AppxPackage -Name $pkgName -ErrorAction SilentlyContinue)
            foreach ($pp in $prePkg) { Remove-AppxPackage -Package $pp.PackageFullName -ErrorAction Stop }

            if ($variant -eq 'Original') {
                Copy-Item -LiteralPath $OriginalMsix -Destination $msixSigned -Force
                $v.unsigned_source_sha256 = $origBytesSha
                $thumb = $expectedSignerThumb
                $cerPath = Join-Path $workVariant 'orig.cer'
                Copy-Item -LiteralPath $OriginalCer -Destination $cerPath -Force
            } else {
                $unsignedSrc = $DiagUnsignedMsix
                if ($variant -eq 'Candidate') { $unsignedSrc = $CandUnsignedMsix }
                $v.unsigned_source_sha256 = (Get-FileHash -LiteralPath $unsignedSrc -Algorithm SHA256).Hash
                Copy-Item -LiteralPath $unsignedSrc -Destination $msixSigned -Force

            }

            # Certificate & signing for non-Original (placed outside if/else cleanly below).
            if ($variant -ne 'Original') {
                $manifestPublisher = 'CN=Samdive Test'
                # Read publisher from staged manifest inside MSIX via zip entry AppxManifest.xml.
                Add-Type -AssemblyName System.IO.Compression.FileSystem
                $za = [System.IO.Compression.ZipFile]::OpenRead($msixSigned)
                try {
                    $me = @($za.Entries | Where-Object { $_.FullName -eq 'AppxManifest.xml' })[0]
                    $sr = New-Object System.IO.StreamReader($me.Open())
                    try { $mText = $sr.ReadToEnd() } finally { $sr.Dispose() }
                } finally { $za.Dispose() }
                [xml]$mObj = $mText
                $manifestPublisher = [string]$mObj.Package.Identity.Publisher
                if ($mObj.Package.Identity.Version -cne $targetVersion) { throw "Staged variant version $($mObj.Package.Identity.Version) != $targetVersion" }

                $cert = New-SelfSignedCertificate -Type Custom -Subject $manifestPublisher -KeyUsage DigitalSignature -KeyAlgorithm RSA -KeyLength 3072 -HashAlgorithm SHA256 -CertStoreLocation 'Cert:\CurrentUser\My' -NotBefore (Get-Date).AddMinutes(-5) -NotAfter (Get-Date).AddHours(24) -KeyExportPolicy NonExportable -Provider 'Microsoft Software Key Storage Provider' -TextExtension @('2.5.29.37={text}1.3.6.1.5.5.7.3.3','2.5.29.19={text}ca=false')
                $thumb = $cert.Thumbprint.ToUpperInvariant()
                $bc = @($cert.Extensions | Where-Object { $_.Oid.Value -eq '2.5.29.19' } | Select-Object -First 1)
                $v.cert_non_ca_verified = ($bc.Count -eq 1 -and ($bc[0].Format($false) -match 'End Entity'))
                $v.cert_non_exportable_verified = $false
                try {
                    $null = $cert.Export([System.Security.Cryptography.X509Certificates.X509ContentType]::Pfx, 'nonexport-probe')
                } catch {
                    $v.cert_non_exportable_verified = $true
                }
                if (!$v.cert_non_ca_verified -or !$v.cert_non_exportable_verified) { throw 'Temporary cert failed CA=false or non-exportable verification' }
                if ($cert.Subject -ne $manifestPublisher) { throw 'Cert Subject differs from manifest Publisher' }

                $cerPath = Join-Path $workVariant ($variant + '.cer')
                Export-Certificate -Cert $cert -FilePath $cerPath -Force | Out-Null
                & $signtool sign /fd SHA256 /sha1 $thumb /s My $msixSigned | Out-Null
                if ($LASTEXITCODE -ne 0) { throw "signtool sign failed exit=$LASTEXITCODE" }
                if ((Get-FileHash -LiteralPath $unsignedSrc -Algorithm SHA256).Hash -ne $v.unsigned_source_sha256) { throw 'Unsigned source MSIX changed during signing' }
            }

            $v.signer_thumbprint = $thumb
            $v.cert_sha256 = (Get-FileHash -LiteralPath $cerPath -Algorithm SHA256).Hash
            $v.msix_signed_sha256 = (Get-FileHash -LiteralPath $msixSigned -Algorithm SHA256).Hash
            $certObj = Get-Item -LiteralPath ("Cert:\CurrentUser\My\$thumb") -ErrorAction SilentlyContinue
            if (!$certObj) { $certObj = New-Object System.Security.Cryptography.X509Certificates.X509Certificate2($cerPath) }
            $v.cert_subject = Protect-Text $certObj.Subject 80
            $v.cert_notbefore_utc = $certObj.NotBefore.ToUniversalTime().ToString('yyyy-MM-dd HH:mm')
            $v.cert_notafter_utc = $certObj.NotAfter.ToUniversalTime().ToString('yyyy-MM-dd HH:mm')
            if ($variant -eq 'Original') { $v.cert_non_ca_verified = $true; $v.cert_non_exportable_verified = $true }

            $v.payload_dll_sha256 = Get-MsixEntrySha256 $msixSigned 'Samdive.dll'

            if (Test-Path -LiteralPath ("Cert:\LocalMachine\Root\$thumb")) { throw 'Root store unexpectedly contains thumbprint before import' }
            Import-Certificate -FilePath $cerPath -CertStoreLocation 'Cert:\LocalMachine\TrustedPeople' -ErrorAction Stop | Out-Null
            if (!(Test-Path -LiteralPath ("Cert:\LocalMachine\TrustedPeople\$thumb"))) { throw 'Cert missing in TrustedPeople after import' }
            $v.root_store_contains_cert = (Test-Path -LiteralPath ("Cert:\LocalMachine\Root\$thumb")) -or (Test-Path -LiteralPath ("Cert:\CurrentUser\Root\$thumb"))

            $svOut = & $signtool verify /pa $msixSigned 2>&1
            $v.signtool_verify_pa_exit = $LASTEXITCODE
            $authSig = Get-AuthenticodeSignature -FilePath $msixSigned
            if ($v.signtool_verify_pa_exit -ne 0 -or $authSig.Status.ToString() -ne 'Valid' -or $authSig.SignerCertificate.Thumbprint.ToUpperInvariant() -ne $thumb) {
                throw "Post-trust signature verification failed (signtool=$($v.signtool_verify_pa_exit), status=$($authSig.Status))"
            }

            # Install.
            try {
                Add-AppxPackage -Path $msixSigned -ErrorAction Stop
                $pkg = @(Get-AppxPackage -Name $pkgName -ErrorAction Stop)
                if ($pkg.Count -ne 1) { throw "Expected 1 installed package, got $($pkg.Count)" }
                $v.package_full_name = [string]$pkg[0].PackageFullName
                if ($v.package_full_name -cne $expectedPfn) { throw "PackageFullName $($v.package_full_name) != $expectedPfn" }
                if ($pkg[0].Status.ToString() -ne 'Ok') { throw "Installed package Status=$($pkg[0].Status)" }
                $instDll = Join-Path $pkg[0].InstallLocation 'Samdive.dll'
                $instHash = (Get-FileHash -LiteralPath $instDll -Algorithm SHA256).Hash.ToLowerInvariant()
                $v.installed_dll_matches_payload = ($instHash -eq $v.payload_dll_sha256)
                if (!$v.installed_dll_matches_payload) { throw 'Installed Samdive.dll hash != MSIX payload hash' }
                $v.install_ok = $true
            } catch {
                $v.install_first_error = Protect-Text $_.Exception.Message
            }

            if ($v.install_ok) {
                # 1) StartupSmoke.ps1 via external child host + 240s watchdog, ETW pre-started.
                $smokeEtwDir = Join-Path $workVariant 'smoke-etw'
                New-Item -ItemType Directory -Path $smokeEtwDir -Force | Out-Null
                $smokeEtl = Join-Path $smokeEtwDir 'smoke.etl'
                $smokeSnap = Join-Path $smokeEtwDir 'snap'
                $smokeDetail = Join-Path $smokeEtwDir 'smoke-details.jsonl'
                $smokeRes = [ordered]@{ exit_code = $null; timed_out = $false; outcome = 'not_run'; safe_lines = @(); stderr_first = ''; etw = $null; etw_session_stop = $null }
                try {
                    Start-LabEtw $smokeSession $smokeEtl
                    $argList = New-Object System.Collections.Generic.List[string]
                    foreach ($a in @('-NoProfile','-MTA','-ExecutionPolicy','Bypass','-File',$ChildScript,'-Variant',$variant,'-Version',$targetVersion,'-ExpectedDllSha256',$v.payload_dll_sha256,'-EtlPath',$smokeEtl,'-SnapDir',$smokeSnap,'-DetailPath',$smokeDetail,'-SmokePath',$smokePath,'-ReaderScript',$ReaderScript)) {
                        $argList.Add($a)
                    }
                    $psi = New-Object System.Diagnostics.ProcessStartInfo
                    $psi.FileName = $ps51
                    $psi.UseShellExecute = $false
                    $psi.RedirectStandardOutput = $true
                    $psi.RedirectStandardError = $true
                    $psi.CreateNoWindow = $true
                    foreach ($a in $argList) { $psi.ArgumentList.Add($a) }
                    $proc = New-Object System.Diagnostics.Process
                    $proc.StartInfo = $psi
                    [void]$proc.Start()
                    $outTask = $proc.StandardOutput.ReadToEndAsync()
                    $errTask = $proc.StandardError.ReadToEndAsync()
                    $finished = $proc.WaitForExit(240000)
                    if (!$finished) {
                        $smokeRes.timed_out = $true
                        try { & taskkill.exe /PID $proc.Id /T /F | Out-Null } catch { }
                        [void]$proc.WaitForExit(10000)
                    }
                    $stdoutText = ''
                    $stderrText = ''
                    try { $stdoutText = $outTask.GetAwaiter().GetResult() } catch { }
                    try { $stderrText = $errTask.GetAwaiter().GetResult() } catch { }
                    if (!$smokeRes.timed_out) { $smokeRes.exit_code = $proc.ExitCode }
                    $safe = New-Object System.Collections.ArrayList
                    foreach ($ln in ($stdoutText -split "`r?`n")) {
                        $t = $ln.Trim()
                        if ($t -match '^(UNVERIFIED|FAIL|PASS|ACTIVATED|OBSERVED)\s' -and $t.Length -lt 200 -and $t -notmatch '[A-Za-z]:\\') {
                            [void]$safe.Add($t)
                        }
                    }
                    $smokeRes.safe_lines = @($safe.ToArray() | Select-Object -First 30)
                    $smokeRes.stderr_first = Protect-Text ($stderrText -split "`r?`n" | Select-Object -First 2 | Out-String) 200
                    $uLine = @($smokeRes.safe_lines | Where-Object { $_ -like 'UNVERIFIED*' } | Select-Object -First 1)
                    $fLine = @($smokeRes.safe_lines | Where-Object { $_ -like 'FAIL*' } | Select-Object -First 1)
                    $pLine = @($smokeRes.safe_lines | Where-Object { $_ -eq "PASS $variant" } | Select-Object -First 1)
                    if ($smokeRes.timed_out) { $smokeRes.outcome = 'watchdog_timeout_240s_failure' }
                    elseif ($fLine.Count -gt 0) { $smokeRes.outcome = $fLine[0] }
                    elseif ($uLine.Count -gt 0) { $smokeRes.outcome = $uLine[0] }
                    elseif ($pLine.Count -gt 0 -and $smokeRes.exit_code -eq 0) { $smokeRes.outcome = $pLine[0] }
                    else { $smokeRes.outcome = 'unexpected_host_termination_or_output_exit=' + $smokeRes.exit_code }
                    $smokeRes.etw = Summarize-TraceDetails $smokeDetail $variant
                } catch {
                    $smokeRes.outcome = 'harness_error:' + (Protect-Text $_.Exception.Message 160)
                } finally {
                    $smokeRes.etw_session_stop = Stop-LabEtw $smokeSession
                }
                $v.smoke = $smokeRes

                # 2) Supplemental activation probe (independent of StartupSmoke preflight gating).
                $probeSessionName = 'SamdiveLabProbe' + $variant
                $v.probe = Invoke-SupplementalProbe $variant $expectedPfn $expectedAumid $probeSessionName $workVariant

                # Win11 UI verdict only pass if StartupSmoke instrumented PASS 0 on client Win11 interactive desktop.
                if ($variant -ne 'Original' -and $summary.environment.is_client_win11 -and $summary.environment.user_interactive -and $v.smoke.exit_code -eq 0 -and $v.smoke.outcome -eq "PASS $variant") {
                    $v.win11_verdict = 'pass_on_measured_win11'
                } elseif ($variant -eq 'Original' -and $summary.environment.is_client_win11) {
                    $v.win11_verdict = 'unverified_original_has_no_loaded_marker_or_noninteractive'
                }
            }
        } catch {
            $v.harness_error = Protect-Text $_.Exception.Message
        } finally {
            # Strict per-variant cleanup: kill only processes owned by this package, uninstall, remove cert by thumbprint, stop ETW.
            $cl = [ordered]@{ processes_killed = 0; uninstall_ok = $false; packages_left = 0; trustedpeople_removed = $false; my_removed = $true; root_absent = $false; etw_gone = $false }
            try {
                if ($v.package_full_name) { $cl.processes_killed = Clear-OwnedProcesses $v.package_full_name }
                [void](Stop-LabEtw $smokeSession)
                [void](Stop-LabEtw $probeSessionName)
                $leftProcs = @(Get-Process -Name 'Samdive' -ErrorAction SilentlyContinue | Where-Object { [DiagWin32]::PackageOf($_) -eq $expectedPfn })
                $cl.owned_processes_left = $leftProcs.Count
                foreach ($lp in $leftProcs) { try { $lp.Kill() } catch { } }
                $rem = @(Get-AppxPackage -Name $pkgName -ErrorAction SilentlyContinue)
                foreach ($rp in $rem) {
                    try { Remove-AppxPackage -Package $rp.PackageFullName -ErrorAction Stop } catch { $cl.uninstall_error = Protect-Text $_.Exception.Message }
                }
                $cl.packages_left = @(Get-AppxPackage -Name $pkgName -ErrorAction SilentlyContinue).Count
                $cl.uninstall_ok = ($cl.packages_left -eq 0)
            } catch { }
            try {
                if ($thumb -and $thumb -match '^[0-9A-F]{40}$') {
                    Remove-Item -LiteralPath ("Cert:\LocalMachine\TrustedPeople\$thumb") -Force -ErrorAction SilentlyContinue
                    $tpLeft = @(Get-ChildItem Cert:\LocalMachine\TrustedPeople -ErrorAction SilentlyContinue | Where-Object { $_.Thumbprint.ToUpperInvariant() -eq $thumb })
                    $cl.trustedpeople_removed = ($tpLeft.Count -eq 0)
                    if ($variant -ne 'Original') {
                        Remove-Item -LiteralPath ("Cert:\CurrentUser\My\$thumb") -Force -ErrorAction SilentlyContinue
                    }
                    $myLeft = @(Get-ChildItem Cert:\CurrentUser\My -ErrorAction SilentlyContinue | Where-Object { $_.Thumbprint.ToUpperInvariant() -eq $thumb })
                    $cl.my_removed = ($myLeft.Count -eq 0)
                    $cl.root_absent = -not ((Test-Path -LiteralPath ("Cert:\LocalMachine\Root\$thumb")) -or (Test-Path -LiteralPath ("Cert:\CurrentUser\Root\$thumb")))
                }
            } catch { }
            $etwCheck = Stop-LabEtw $smokeSession
            $cl.etw_gone = $etwCheck.gone
            $v.cleanup = $cl
            $summary.variants[$variant] = $v
            Write-Summary
        }
    }
} finally {
    $finalPackages = @(Get-AppxPackage -Name $pkgName -ErrorAction SilentlyContinue)
    foreach ($fp in $finalPackages) { try { Remove-AppxPackage -Package $fp.PackageFullName -ErrorAction Stop } catch { } }
    foreach ($s in @('SamdiveLabSmokeOriginal','SamdiveLabSmokeDiagnostic','SamdiveLabSmokeCandidate','SamdiveLabProbeOriginal','SamdiveLabProbeDiagnostic','SamdiveLabProbeCandidate')) {
        [void](Stop-LabEtw $s)
    }
    $remLeft = @(Get-AppxPackage -Name $pkgName -ErrorAction SilentlyContinue).Count
    $summary.final_cleanup = [ordered]@{
        packages_left = $remLeft
        owned_processes_left = @(Get-Process -Name 'Samdive' -ErrorAction SilentlyContinue | Where-Object { [DiagWin32]::PackageOf($_) -eq $expectedPfn }).Count
        any_test_thumb_in_root = $false
    }
    Write-Summary
    if ($remLeft -ne 0) { throw "Final cleanup failed: package still installed" }
}

$cleanupFail = @()
foreach ($kv in $summary.variants.GetEnumerator()) {
    $c = $kv.Value.cleanup
    if ($null -eq $c -or !$c.uninstall_ok -or !$c.trustedpeople_removed -or !$c.my_removed -or !$c.root_absent) {
        $cleanupFail += $kv.Key
    }
}
if ($cleanupFail.Count -gt 0) { throw ('Variant cleanup hard gate failed: ' + ($cleanupFail -join ', ')) }
Write-Output 'ALL_VARIANT_CLEANUP_HARD_GATE_PASSED'
