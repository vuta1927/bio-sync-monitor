---
date: 2026-08-15
scope: .NET 10 parity rewrite phase 01
status: passed
---

# Phase 01 Test Verification

## Summary

- Windows locked restore, Release build, severity-info format, and MTP tests pass.
- Linux x64 locked restore, Release build, severity-info format, and MTP tests pass with the
  integrity-verified official Microsoft .NET SDK 10.0.203 archive in an isolated Docker volume.
- Python executable specification passes 229/229 against healthy test services.
- Phase acceptance: pass; no failed or skipped parity/scaffold tests.

## Results

| Gate | Platform | Result | Evidence |
|---|---|---|---|
| Locked restore | Windows | Pass | 3/3 projects |
| Release build, warnings as errors | Windows | Pass | 0 warnings, 0 errors |
| Severity-info format | Windows | Pass | no diagnostics |
| .NET 10 MTP | Windows | Pass | 5/5, 0 skipped |
| Python suite | Windows + Docker services | Pass | 229/229, 0 skipped |
| Locked restore | Linux x64 | Pass | 3/3 projects |
| Release build, warnings as errors | Linux x64 | Pass | 0 warnings, 0 errors |
| .NET 10 MTP | Linux x64 | Pass | 5/5, 0 skipped |
| Severity-info format | Linux x64 | Pass | no diagnostics |

## Linux SDK Evidence

- Source: official Microsoft archive
  `dotnet-sdk-10.0.203-linux-x64.tar.gz` from `builds.dotnet.microsoft.com`.
- Microsoft `Content-MD5`, decoded: `d62f6315bfff1b100d7c026c4764204f`.
- Downloaded archive MD5: `d62f6315bfff1b100d7c026c4764204f`.
- SDK runtime report: SDK `10.0.203`, OS `ubuntu 24.04`, RID `linux-x64`.
- Repository copied from a read-only bind mount into an isolated Docker volume with generated
  `bin/obj` directories excluded.
- Independent self-contained rerun performed locked restore, build, test, and format in the same
  fresh container so the NuGet cache was not assumed across containers.

## Commands

```powershell
dotnet restore BioQueueMonitor.slnx --locked-mode --force-evaluate
dotnet build BioQueueMonitor.slnx --no-restore --configuration Release --warnaserror
dotnet test --solution BioQueueMonitor.slnx --no-build --configuration Release
dotnet format BioQueueMonitor.slnx --verify-no-changes --no-restore --severity info
.venv/Scripts/python.exe -m pytest -q
```

Linux used the same `dotnet` arguments through `/sdk/dotnet` after a locked restore in the same
container process.

## Notes

- Python emitted one non-blocking Starlette/httpx deprecation warning.
- The SDK emitted a non-blocking workload-verification notice; this solution requires no workload.
- Test coverage instrumentation is deferred; Phase 1 tests cover scaffold composition and frozen
  contract/parity invariants.

## Unresolved Questions

- None.

STATUS: PASS — Phase 1 verification is green on Windows and Linux; Python remains green.
