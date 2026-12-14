# Auto-update: design boundaries and failure modes

> Since v0.33.0. See `src/MemPilot.Core/Services/UpdateService.cs` and
> `src/MemPilot.Core/Helpers/UpdateInstaller.cs` for the implementation.

## Checks are on by default and can be turned off

> Corrected in v0.68.0: earlier builds defaulted to off; the 2026-12-11 decision made update
> *checks* the default. This document had lagged behind `AppConfig.UpdateCheckEnabled = true`.

A tool that reads process memory and suspends or closes processes must be explicit about
network behaviour:

- `AppConfig.UpdateCheckEnabled` defaults to **true**; there is an explicit switch in Settings,
  and turning it off takes effect immediately (including during the 8 s startup delay).
- The **only** outbound request is `GET api.github.com/.../releases/latest`.
- No machine name, user name, process list, usage statistics or token is sent — only
  `User-Agent: MemPilot/<version>`.
- At most once every 24 hours (`UpdateLastCheckUtc` throttle), so startup does not ping GitHub
  every time.
- **Checking is not installing**: a new version only raises a tray balloon; download and
  install both require an explicit click.
- A stored `false` in an old config is never rewritten behind the user's back.

## Six failure modes and how each is handled

An updater that fails is far worse than one that does not update, so every path is conservative.

| Failure mode | Handling | Where |
|---|---|---|
| Offline / timeout / DNS failure | Returns `Checked=false` silently; no dialog, no interruption | `UpdateService.CheckAsync` catch |
| GitHub API non-200 | Returns an error string; Settings shows "check failed" and the current version keeps running | same |
| Unparseable version (`nightly-2026`) | **Refused**; no guessing — a missed update beats a wrong one | `VersionCompare.TryParse` |
| Candidate not strictly newer | No update offered (downgrade protection) | `VersionCompare.ShouldUpgrade` |
| Release lacks `-win-x64.exe` or `SHA256SUMS.txt` | Check succeeds but installation is **refused** with a reason | `UpdateService.CheckAsync` |
| SHA256 mismatch after download | File is **deleted** and the call fails; no half-finished binary remains | `UpdateService.DownloadVerifiedAsync` |

## Why self-replacement needs a batch file

Windows does not let a running exe overwrite itself. The common workaround — "on exit, start a
tiny script that sleeps and copies" — has three known bad outcomes:

1. The main process has not fully exited → the copy hits a file lock → a half-updated directory;
2. The new exe will not start → the old one is already gone → the app is bricked;
3. `taskkill /f` is used → the user's unsaved work dies with it.

The generated `apply-update.cmd` instead does four things:

```
wait for the PID to exit (max ~30 s; exit 3 if it does not)
  → move the current exe to .old
  → copy the new exe into place
  → restart, delete the download, delete itself
any step failing → move .old back (:rollback)
```

**Invariants** enforced by `UpdateInstallerTests`:

- The script contains **no** `taskkill` (asserted with `DoesNotContain`);
- `move → .old` must come before `copy` (otherwise a failure has nothing to roll back to);
- Both the success path and the rollback path must delete the download (otherwise a stale
  half-finished file can be picked up later);
- The script is **ASCII-only** (`cmd` reads UTF-8 as ANSI and mangles it) and its line endings
  are **normalised to CRLF** (with LF only, `goto`/labels fail to resolve — this was caught on
  a real machine in this release).

## What is deliberately not done

| Not doing | Why |
|---|---|
| Delta updates | Saves bandwidth, costs a whole patch format plus a rollback matrix; the payload is 173 KB / 62 MB |
| A resident updater process | Another resident process, directly contradicting "a memory tool must not eat memory itself" |
| Silent automatic install | Silently replacing the binary of a tool that ends processes is an unacceptable risk |
| Bundling the runtime | Would push the installer from ~600 KB past 60 MB; detection plus guidance instead |

## Relationship with winget

Two independent paths:

- winget users update via `winget upgrade` (manifests maintained by
  `tools/gen-winget-manifest.ps1` and `.github/workflows/winget.yml`);
- portable users update through this module.

Auto-update deliberately does **not** shell out to winget: that fails on machines without
winget, and it makes "who is changing my files" untraceable.
