# Windows 11 x64 interactive startup gate

Status **unverified** until exercised on Windows. The source manifest is
a template. Repackaging preview4 at 0.1.2.0 is expected. Retain the original
signed bytes as the reference. Successful registration alone cannot pass.

## Reproduce before changing variables

Use separate, identically configured offline VM snapshots with the packages
already provisioned and trusted by the test owner. Require a fresh disposable
local account, unlocked interactive foreground desktop, no other Samdive
process, no real credentials, no other user apps and no startup task. Record
OS build, language, theme, DPI, package SHA-256 and verified signing identity.
Without an interactive session or exact original bytes report the corresponding
check unverified. Do not change trust, install tools or use a service session.

1. On the original snapshot check Get-AppxPackage -Name Samdive.Windows.Test
   returns exactly Samdive.Windows.Test_0.1.2.0_x64__tcjbs1t5bf2yp. Verify
   application Id Samdive and executable Samdive.exe from its installed manifest.
   Bookmark Application log record ID and time. Use the activation manager in the harness. For a separate manual
   reproduction only, the equivalent shell command is

       Start-Process explorer.exe -ArgumentList 'shell:AppsFolder\Samdive.Windows.Test_tcjbs1t5bf2yp!Samdive'

2. Correlate process start time, session, package full name and executable
   under InstallLocation. Explorer's PID is not the app PID. Observe from
   activation, including early exits. Repeat on a clean snapshot. Compare
   Application Error 1000, WER 1001 and .NET Runtime 1026 using only time,
   matching package/process, module version, offset, exception code and P8.
   Reference signature is Microsoft.UI.Xaml.dll 3.1.8.0, 0x3a6d95, 0xc000027b,
   P8 802b000a. These fields do not identify the failing element. Do not
   export raw events, dumps, screenshots, stacks, exception messages or paths.
3. For attribution compare a trace-only build on the same release inputs
   (retain the old selection and registration code) with the patched build.
   Pin all other inputs including SDK, runtime, build flags, manifest identity
   and assets. Record each distinct digest and version. Verify family and
   application Id before using the same command. Original has no custom
   Loaded marker. Never infer Loaded from process survival.

## Observe instrumented builds

Use an already approved ETW reader in the lab, enabled before activation
for provider 79174622-e1af-4203-93b5-4551813f1030 only, informational and
errors, all keywords, no stacks or rundown. Correlate by PID within a trial.
Retain only relative time, step, event ID and numeric HRESULTs. Decode signed
values as 32-bit hex. Event 1 marks the step entered, event 2 gives last step,
outer and immediate inner HRESULT (0 if absent). Duplicate reports may occur
during propagation. Event 3 comes only from the first Root.Loaded callback,
which may run before or after Show returns. The last step is a boundary,
not an assertion of causality. No events can mean missing collection,
native failure or failure before the App constructor. Check provider capture
against a known successful instrumented run before drawing conclusions.

- 1 App.InitializeComponent, 2 returned, 3 instance coordination, 4 Desk
  construction including field initializers, 5 Desk.InitializeComponent,
  18 Desk XAML returned, 6 Hot and 14 Model defaults (candidate only),
  7 HWND/subclass/resize, 8 tray, 9 subscriptions, 10 hotkey registration,
  15 initial Render, 11 wake watcher, 12 show/activation/focus, 13 show
  returned, 16 after Loaded, 17 first subsequent LayoutUpdated. This last
  event bounds layout work without proving every deferred template loaded.
- Event 4 records step, ordinal and HRESULT for at most eight first-chance
  exceptions on the loading thread per synchronous InitializeComponent.
  A handled exception may be harmless. Native XAML failures can bypass
  managed hooks. Event 5 reports whether the sole merged dictionary was
  XamlControlsResources after App initialization. A positive value cannot
  prove resolution of each style. The diagnostic build keeps the original
  inline defaults inside step 5. It cannot separate the two XBF assignments.
  If failure is at 5, move just Hot initialization after XAML in one trial,
  just Model in another, holding registration constant. At 10 change only
  index validation. Never infer causality from the combined candidate.
- For early failures compare installed files against the signed payload,
  runtimeconfig/deps, self-contained .NET and Windows App SDK x64 binaries,
  WinUI resource files and resolved runtime versions. Confirm effective
  Release trimming is off. For steps 1 or 5 inspect the existing SDK
  MakePri dump for the package identity, Files/App.xbf and Files/Desk.xbf
  and their file candidates. Compare both XBFs and resources.pri to publish
  digests. The project rebuilds the app index from just those two pages.
  File equality alone cannot prove XamlControlsResources or the title,
  subtitle and accent styles resolve. Check runtime dictionary availability
  and isolate styles and initial control callbacks one variable per build.
  For step 10 verify the selected index before registration in a lab debugger.
  Do not attribute the incident to an invalid index without that evidence.

## Pass criteria for each of two consecutive launches

Within 15 seconds require a fresh process, event 3 and step 13, visible
uncloaked non-minimized main window owned by that PID, with visible controls.
From the later of these signals observe continuously for at least 30 seconds.
Every second verify ownership, visibility and a successful WM_NULL via
SendMessageTimeout with SMTO_ABORTIFHUNG and a 1 second timeout. At start,
15 and 30 seconds use the visible pause/resume button and verify the label
changes to 恢复编辑 then 暂停 within two seconds each. Check Alt + S and Codex
defaults and all three shortcut choices on a disposable profile. No provider
checks, submissions, capture or credential interaction.

Click 退出 (window close hides to tray). Require process exit code zero within
10 seconds, then repeat shell activation without resetting the profile.
Require both runs to meet every condition, no event 2, and no new matching
1000/1001/1026 or Application Hang 1002 through 60 seconds after final exit.
Record pass/fail per trial and earliest failed condition. Missing observation
is unverified. A candidate pass alone cannot establish the original cause.

## Integration contract

Run Tests/startup_resources.py with five positional paths, in order
App.g.cs, Desk.g.cs (final generated files containing InitializeComponent),
the detailed MakePri dump from the exact packaged resources.pri, publish
root, and unpacked or installed package root. The trusted build harness must
bind the dump to that PRI by hash and retain the generated sources. Request
MakePri dump /dt detailed in a new evidence directory. The existing build
checks page names and copy equality only. This additional offline checker
expects ms-appx:///App.xaml and ms-appx:///Desk.xaml, root Path candidates
in the identity's Files subtree, and matching standalone Microsoft.UI.Xaml.pri
files. A different SDK schema, merged framework index or absent artifacts
requires review. Do not conclude from missing standalone evidence that the
runtime failed. Record the resource check independently of UI reproduction.

Use a fresh Windows PowerShell 5.1 x64 -NoProfile -MTA host per variant,
with a 240 s external watchdog. Treat timeout, missing completion or host
termination as failure. The harness must already have an approved real-time
ETW reader running in the disposable session. Pass its trusted script block
to the script in-process, for example

    & ./Tests/StartupSmoke.ps1 -IsolatedLab -Variant Diagnostic -Version 0.1.2.0 -ExpectedDllSha256 $trustedBuildDllHash -ReadTrace $reader

Use Original, Diagnostic and Candidate separately, pinning the exact
Samdive.dll hash from each independently verified payload. The adapter is
called with process ID and UTC lower bound. Return a cumulative snapshot
of tokens for that PID, provider GUID and time range only. Return one string
per event, with decimal integers, no header or event text.

| Event ID | Token |
|---|---|
| 1 | 1/step |
| 2 | 2 |
| 3 | 3 |
| 4 | retain numeric fields separately for diagnosis |
| 5 | 5/0 or 5/1 |
| 6 | 6/nonce |

Return LOSS on dropped events, provider errors or lost subscription. Keep
events through postflight. Decode by ID and signed Int32 payload, excluding
manifest records. The harness emits event 6 from its own PID before each
activation using the same GUID and a separate calibration manifest. Require
its fresh nonce back within five seconds. Confirm decoding of events 1-5
against a known instrumented build before the comparison. A reader that
merely reports an enabled provider cannot supply this evidence.

Exit 2 means unverified, 1 failed, 0 passed the instrumented UI check only.
An original that survives both trials still returns 2. Missing mandatory
events prevent a pass. Application log checks conservatively reject any of
the four IDs in the isolated VM. Preserve the external numeric trace on
early exit. The script neither manages ETW sessions nor kills processes.
Manually check shortcut choices separately to avoid changing the two runs.
