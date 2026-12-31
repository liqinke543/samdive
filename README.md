# Samdive Windows x64 build check

Create dev/owner-cage-1 once. After its first run passes review, fast-forward dev/windows-v1 to the same commit and check its own run. The workflow pins the single parent commit, its tree and all 73 other files. Update those pins for each future candidate.

Every run compiles the cross-app test program and runs its three suites: 45 synthetic, 30 lifecycle and 102 supervisor cases. The program is not part of the package, and the Samdive application does not use it yet.

Link holds the outer cage: the job the application will put around the supervisor, and the watch that orders its end by force at one absolute deadline, eight seconds after the first request to stop or the first sign that something is wrong. It cannot promise that Windows carries the order out. It then says that the end is unproven, and nothing more is started. LinkTests runs 50 cases of it in the same run, on the runner's own account, which is an administrator. A failure ends the run. What the cage reports is evidence about processes only. It never says that a request was received or carried out. Neither project is part of the package, and nothing uses the cage yet.

The runner needs .NET 10 x64, MSVC, a Windows SDK with MakeAppx, Python 3 and PowerShell 7. ci.ps1 uses NuGet.org for initial dependency discovery and auditing. It verifies package signatures, records license metadata and repeats restore in locked mode from a local feed. First-run locks are provisional. Check package licenses, versions and hashes before trusting or distributing any build.

Only synthetic tests run. The Samdive application is never launched. The supervisor cases do launch the cross-app test program, its panel and its sample windows, as the runner's user without administrator rights. Real writes and real models stay off. The unsigned intermediate uses version 0.1.4.0. It stays on the runner. Only lock files, license metadata and an unsigned package digest are retained after success. This check does not validate signing, deployment, device access, service integration or upgrade safety.


The offline packager takes -PreviousVersion 0.1.3.0 for this build. It needs Python 3 and MakePri from the same x64 SDK as MakeAppx. CI and the offline build check the unpacked resource map against a separate merge of three hash-pinned framework indexes extracted from restored NuGet archives. The expected framework path digest comes from run 52764346926. A two-page map without the framework must fail. SignTool verification must exit zero. Its two output streams stay separate in the local build directory.

The window subclass exposes a read-only readiness query for ordinary interactive smoke testing. Only Root.Loaded sets the in-memory flag. The response contains no user data and has no authorization role.
