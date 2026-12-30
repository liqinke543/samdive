# Samdive Windows x64 build check

Use a new dev/windows-v1 branch in an empty test repository. A branch creation push runs the single Windows job. Later updates do not run the job. Recreating the branch can trigger it again.

The runner needs .NET 10 x64, MSVC, a Windows SDK with MakeAppx, Python 3 and PowerShell 7. ci.ps1 uses NuGet.org for initial dependency discovery and auditing. It verifies package signatures, records license metadata and repeats restore in locked mode from a local feed. First-run locks are provisional. Check package licenses, versions and hashes before trusting or distributing any build.

Only synthetic tests run. Neither application is launched. The unsigned intermediate uses a test version fixture. It stays on the runner. Only lock files, license metadata and an unsigned package digest are retained after success. This check does not validate signing, deployment, device access, service integration or upgrade safety.
