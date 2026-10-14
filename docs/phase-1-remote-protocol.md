# Phase 1 — Remote Protocol V0.3

Date: 2026-08-22

## Implemented

- Added a remote-only Data ID catalog for the current electromagnetic-meter release.
- Added official remote handshake-vector parsing coverage.
- Added reconnect coverage proving that the previous Session ID is invalidated.
- Added duplicate/replay and frame-number rollback coverage.
- Hardened `SessionManager.GenerateSessionId` so a new session removes stale reverse mappings and MID state.

## Current remote catalog

The catalog currently covers:

- `70F2H` — real-time telemetry
- `B05CH` — daily frozen data
- `B070H` — alarm status
- `70EEH` — terminal events
- `4304H` — upgrade status
- `4305H` — firmware information
- `4306H` — firmware segmentation
- `4307H` — firmware data
- `430CH` — firmware upgrade request

Local communication entries are intentionally not included.

## Verification

```text
dotnet test WaterMeterServer.Protocol.Tests/WaterMeterServer.Protocol.Tests.csproj --no-restore
Passed: 13
Failed: 0
Skipped: 0
```

## Phase 1 completion

- [x] Appendix B handshake request, handshake response, and periodic-reporting first-frame vectors are parsed as automated contract tests.
- [x] Explicit response builders are implemented for negative read/write/record responses.
- [x] A 30-minute inactivity TTL policy has deterministic expiry coverage.
- [x] All nine entries in `RemoteDataObjectCatalog.Current` match the Remote column in `Protocol Docs/Overseas water meter - Iranian electromagnetic water meter - Data IDV04_20260203.xlsx`: `70F2`, `B05C`, `B070`, and `70EE` are listed in `Dataset ID`; `4304`, `4305`, `4306`, `4307`, and `430C` are listed in `Firmware upgrade`. Each row has a `√` in the Remote column.
