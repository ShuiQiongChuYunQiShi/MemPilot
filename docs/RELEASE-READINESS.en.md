# Delivery and admission checklist (v0.69.0 / A06)

> 中文主版本：[RELEASE-READINESS.md](RELEASE-READINESS.md)

This file records **verifiable facts and unfinished items only**; publishing still goes through
the wharf approval chain (current-commit evidence + dashboard approval). Labels: **实测** = actually
observed on 2026-12-15; **代码核查** = read from source/config; **待试机** = requires a rollback-capable
standard-user Windows test machine / isolated network and has NOT been done.

## 1. Artifact list (v0.69.0, released 2026-12-16; read-only check of GitHub Release + local install)

| Artifact | Size (bytes) | SHA-256 | Source | Signature | Applicable install | Evidence |
|---|---|---|---|---|---|---|
| `MemPilot-0.69.0-setup.exe` | 60,314,387 | `af97d91e…2ea82` | GitHub Release `v0.69.0` (release workflow run 49734336644 success; approval `AR-20261216-0001-ae94` / job `J-20261216-000168-eede` succeeded; evidence `EV-20261216-001`, 1607 tests) | Unsigned (`NotSigned`; `SIGN_ENABLED` unset) | Per-user install (`PrivilegesRequired=lowest`, no UAC) → `%LOCALAPPDATA%\Programs\MemPilot`; runtime bundled | measured + code check |
| `MemPilot-0.69.0-portable.zip` | 790,314 | `d0b6be5f…1b5129` | same | zip cannot carry Authenticode; inner exe unsigned | Extract and run; needs .NET 10 Desktop Runtime | measured + code check |
| `MemPilot-0.69.0-win-x64.exe` | 65,387,860 | `bab5caef…3817f4` | same | Unsigned (local copy `Get-AuthenticodeSignature` = `NotSigned`) | Self-contained single file | measured |
| `SHA256SUMS.txt` | 284 | `63d6e171…82ce40` | same | plain text | Download integrity only; **a hash is not a signature** | measured |

Local installed copy (measured after upgrade): `FileVersion=0.69.0.0`, `ProductVersion=0.69.0+eb48c19…`,
SHA-256 matches the release `win-x64.exe`, signature `NotSigned`; old 0.68.0 backed up as
`MemPilot-0.68.0.0.exe.bak`; `--version` = `0.69.0`. winget/scoop manifests updated to 0.69.0 and
`check-winget-manifest.ps1 -Version v0.69.0` passes. Docs (`README.md`,
`docs/README-zh.md`, `SECURITY.md`, `docs/SIGNING.md`, `docs/CODE-SIGNING-POLICY.md`) all state
the current artifacts are **unsigned** — consistent; unlisted channels (winget) are not presented
as executable install commands.

## 2. SignPath eligibility and signing plan

- Code/docs check (`docs/SIGNING.md`, terms checked 2026-12-04): Apache-2.0 without dual licensing,
  active public repository, releases exist, no proprietary components, public privacy and signing
  policies, Author/Reviewer/Approver roles defined → meets the recorded SignPath OSS conditions;
  **application materials are ready but not submitted/approved** (approval not verified).
- No proprietary extensions or dual-licensing plans today; any future change must re-check signing
  channel and cost separately (do not assume OSS eligibility carries over).
- Current self-sign step in release workflow is disabled by default and only useful for local
  development verification; SHA256SUMS must be computed **after** signing (code check).

## 3. Install / uninstall / reset / rollback and status

| Item | Statement | Status |
|---|---|---|
| Download source | GitHub Releases; winget not listed yet | measured (Release API); docs label winget unavailable |
| Version/hash check | Compare `Get-FileHash` with `SHA256SUMS.txt` | measured (local file matches release asset) |
| Signature check | Expect `NotSigned` today (matches declaration); after SignPath expect `Valid` | measured |
| Permissions | Installer is per-user (no UAC); standby purge needs admin | code check; standard-user install **待试机** |
| Network | Default update check only (≤1/24h, immediately off-able); optional lookup off; lease API 127.0.0.1 only | code check; isolated-network verification **待试机** |
| Data/reset | See [DATA-DICTIONARY.en.md](DATA-DICTIONARY.en.md): `/reset` deletes only 3 files; uninstall keeps data; check unresolved `suspended.json` obligations before cleanup | `/reset` per-file logic: code check + unit tests (GUI dialog not clicked); uninstall retention: **measured this run** (below) |
| Install/reinstall/upgrade/rollback/uninstall | Temporary standard user (non-admin, deleted after test): silent install v0.59.0 → reinstall → upgrade v0.68.0 → rollback install v0.59.0 → silent uninstall; `--version` 0.59.0 / 0.68.0 / 0.59.0; after uninstall install dir removed while `config.json`/`decisions.json`/`suspended.json` under `%APPDATA%\MemPilot` retained. v0.69.0 installer compiles with local ISCC; uninstall now uses a default-off "also delete user data" checkbox | **measured 2026-12-16** (real installation/process/data untouched) |
| Upgrade rollback | `move exe → .old → copy → rollback move back` in `UpdateInstaller`; no `taskkill` | code check + existing tests; real failed-upgrade rollback **待试机** |
| Old suspend records | Load migration (`intent`→pending-verify; `restore-claimed` w/o action marker→suspended takeover, with marker→pending-verify), never silently dropped | unit tests; test-machine upgrade **待试机** |
| Startup duplicate ops / user edits | First original value preserved; restore conflicts surfaced (`StartupActionLedger`) | existing tests; test machine **待试机** |
| Version rollback | Keep previous installer/old exe; back up `config.json` and check obligations first | steps listed; actual drill **待试机** |
| Support boundary | **Sole maintainer**; **latest release only**; best-effort GitHub Issues; **no 7×24/SLA**; old versions not guaranteed | statement in this doc |

### Standard-user test-machine checklist (待试机 — A06-C1 is not passed until done)

1. Rollback-capable snapshot, standard (non-admin) Windows account; record hashes of
   `%APPDATA%\MemPilot\` and install dir before/after.
2. Repeat install → upgrade → rollback → uninstall; diff must match the tables.
3. Upgrade with old `suspended.json` (`intent`/`restore-claimed`/`pending-verify`): record ownership/visibility.
4. Disable update check; verify zero outbound requests on isolated network.
5. Startup duplicate disable / user-edited values: originals preserved, restore reported truthfully.
6. `/reset` vs full cleanup: only 3 files removed and reported; obligations reconciled first.
7. Any failure: **block release**, record evidence and fix.

## 4. Customer admission rule (A06-C3)

Any of these → admission verdict **PAUSED** with the gap written out; never ask the customer to
bypass IT policy:

| Situation | Verdict | Gap / next step |
|---|---|---|
| Signature state contradicts declaration | **PAUSED** | stop sharing; re-check `SIGNING.md` vs file; use formal signing |
| Customer forbids unsigned artifacts | **PAUSED**, sample/source review only | need SignPath (or customer-approved signing); no workaround of IT policy |
| Customer forbids network | **PAUSED** until isolated-network test passes | disable update check, no lookup endpoint; verify and record |
| Customer rejects latest-only / sole-maintainer / no-SLA | **PAUSED** or decline | renegotiate scope; no response-time/long-term promises before contract |
| Unauthorized action, data leak, disturbed run, or wrong data shared | stop sharing immediately | notify data owner, check machines/leftovers, verify removal, reassess |

Re-check signing, hashes and this checklist **for every candidate release**.

## 5. Local verification result and external blockers

- Covered local evidence: `RedactedReportTests`, `docs/DATA-DICTIONARY.md`, `ResetAndUpdateSwitchTests`, etc.
- **Measured 2026-12-16**: repeat install/upgrade/rollback/uninstall in a temporary standard local
  account (v0.59.0 -> v0.68.0 -> v0.59.0) completed; program dir / data retention matched the docs;
  temporary account and temp dirs were removed. Uninstall prompt was replaced with a default-off
  checkbox (ISCC compile passed).
- **Still not done (remaining A06-C1/C3 items)**: real GUI `/reset` click, old `suspended.json` /
  startup-ledger through a real upgrade, isolated-network capture for "no network" customer, failure-
  injected upgrade rollback. Admission stays **PAUSED (remaining items pending test machine)** and
  no enterprise-readiness claim is made.
