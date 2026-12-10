# Competitive review: top-5 starred GitHub projects in this space

> Research date: 2026-12-04. All hard numbers come from the live GitHub API, not memory.
> Reproduction commands at the end.

## 1. Who was selected, and why

"Same category" means **memory / system resource management**, ranked by stars.

| # | Project | Stars | Forks | Language | License | Created | Downloads (latest release) | Size | Tests |
|---|---|---|---|---|---|---|---|---|---|
| 1 | ChrisTitusTech/winutil | 67,105 | 3,944 | PowerShell | MIT | 2022-04-28 | script-distributed | 19.8 MB | none |
| 2 | hellzerg/optimizer | 18,429 | 1,237 | C# | GPL-3.0 | 2017-09-13 | 12,638 | 360 files | none |
| 3 | winsiderss/systeminformer | 16,652 | 1,843 | C | MIT | 2016-02-01 | 183,598 | 2,430 files | CI |
| 4 | henrypp/memreduct | 11,453 | 649 | C | GPL-3.0 | 2014-12-15 | **1,920,145** | 62 files / main.c 2,591 lines | **zero** |
| 5 | IgorMundstein/WinMemoryCleaner | 5,463 | 335 | C# | GPL-3.0 | 2019-07-03 | **4,596,628** | 168 files | 339 |
| — | **MemPilot** | **0** | 0 | C# | Apache-2.0 | 2026-11-15 | **3–5** | 253 files / src 22.3k lines + tests 11.8k lines | **698** |

**Overlapping but excluded** (to avoid double counting):
- `memstechtips/Winhance` 15,366 stars — WinUI3, debloat + app install + autounattend, no memory cleaning
- `rayenghanmi/RyTuneX` 5,670 stars — WinUI3 + Native AOT, includes a RAM cleaner but is mainly tweaks/hardware tuning

## 2. Five factual findings

### 2.1 Stars do not reward engineering complexity at all

memreduct is a **2,591-line single C file with zero tests and no CI**, and it has 11.5k stars
and 1.92M downloads. MemPilot has 698 tests, a CI coverage gate, and a single safety gateway,
and has 0 stars. Stars reward **demanded simplicity**: one click, tray, 385 KB, 30 languages.

The entire "intelligence" of both memreduct and WinMemoryCleaner is one global threshold
(`AutoreductValue` percent) plus a process exclusion list.

### 2.2 Every competitor is stuck in the same paradigm: global flush + manual trigger

- **memreduct / WinMemoryCleaner**: memory percent crosses a threshold → run
  `NtSetSystemInformation` against the **whole machine** (WMC exposes 8 areas, we have 9,
  essentially the same set).
- **systeminformer**: makes no decisions for the user; it dissects processes for experts
  (kernel driver, ETW, stacks, handle enumeration).
- **winutil / optimizer**: one-shot tweaks, no resident engine.

**Nobody is doing continuous "who should be acted on" decisions.**

### 2.3 No competitor has the concept of "commit"

Both pure memory tools talk only about physical / standby / working set — **not one word
about committed bytes**. Measured here (1,392 samples over 9 days): physical below 4 GB was
only 3.2% of samples, commit ≥90% was 11.2% — **the real OOM bottleneck is not addressed by
any competitor at all**.

Technically the most substantial point, and the easiest to verify externally.

### 2.4 The distribution gap is an order of magnitude larger than the code gap

| | Signing | Size | Auto-update | Languages | Installer | Downloads |
|---|---|---|---|---|---|---|
| memreduct | GPG signed | 385 KB | yes | **30** | yes | 1.92M |
| WinMemoryCleaner | SignPath (free OSS cert) | 471 KB single exe | yes (24 h) | **29** | yes | 4.60M |
| optimizer | yes | 2.9 MB | yes | **24** | yes | 12.6k/version |
| Winhance | yes | 85 MB | yes | many | yes | 900k (peak version) |
| **MemPilot** | **no** | 173 KB + runtime / 62 MB self-contained | **no** | **2** | **no** | **3–5** |

We are at 0 stars / 5 downloads; winget has **never been submitted** (it is not "in review").
This column is not about product capability — it is about **whether users dare install it**.

### 2.5 Our engineering discipline is first by a wide margin in this cohort, and users cannot see it

698 test cases vs memreduct 0 / optimizer 0 / WMC 339. WMC is the only comparably engineered
competitor, and it spent that effort on the **distribution chain** (SignPath, winget
automation, release.yml) rather than decision correctness.

## 3. Our advantages

### Structural (competitors will not do these — different paradigm)

1. **Disposal decisions + a returnable loop.** `lease`: ask for memory up front, get the
   actually-freed amount back, restore everything afterwards. The closest competitor feature is
   WMC's process exclusion list — **name matching, not semantics**.
2. **Physical vs commit dual-channel modelling**, held apart consistently in UI and copy. The
   only technical position that can directly refute "yet another snake oil".
3. **First-class agent interfaces**: `--mcp` (3 tools), lease HTTP API, `--metrics --json`
   (schemaVersion contract, unavailable written as null). The only related project on GitHub,
   memreduct-mcp, has 2 stars and just fires a hotkey.
4. **Safety governance earned from incidents**: `DisposalGuard` single gateway, 13 refusal
   reasons, game-mode tightening (0 windows / CPU <1% / IO <256 KB/s, max 5), WASAPI audio
   exemption, foreground exemption, `(pid, startTime)` recheck, fail-safe enumeration.
   Competitor safety models are an exclusion list, full stop.

### Engineering

5. **Auditability**: `decisions.json` with 5,000 entries plus a protected quota, `audit.json`,
   source-level guards. No competitor can answer "why did you touch my process just now".
6. **Identification depth**: real WinVerifyTrust signature verification, Steam library parsing,
   registry uninstall evidence, service/startup/scheduled-task membership; unknown processes
   are **never acted on automatically**.
7. **Junk evidence engine**: four axes + Tier A/B structural evidence + insufficient data is
   `Unknown`. Competitors have no concept of "junk" at all.

## 4. Our disadvantages (ranked by impact)

### Critical

1. **No code signing → no basis for trust.** Every competitor is signed; WMC documents exactly
   how it obtained the free SignPath certificate.
2. **Zero distribution**: winget never submitted, no auto-update, no installer → **no retention
   mechanism at all**.
3. **Size / runtime barrier**: 385 KB vs 173 KB + Runtime, or 62 MB. Tray-resident tools are
   extremely sensitive to this. Note: **WPF supports neither Native AOT nor trimming**, so
   RyTuneX's AOT approach cannot be copied.

### Important

4. **2 languages vs 24–30.** And our story (AI / gaming / development) is strongest precisely
   in the English, Japanese, Korean and German markets.
5. **Missing baseline polish**: auto-update, global hotkey, compact mode, tray icon
   customisation, installer, run at startup.
6. **No externally verifiable data has ever been published.** The 1,392-sample figure in the
   README is self-reported; competitors have communities, Discord, issue trackers, video
   reviews. Technical credibility needs third-party reproduction.

### Minor

7. **No kernel driver → protected processes invisible** (a deliberate trade-off; **do not
   chase**).
8. **UI feel**: self-drawn WPF vs WinUI3 + Mica. Higher information density here, lower
   first-impression quality.
9. **Implementation mismatch**: `CleanCombinedPageList()` actually calls
   `MemoryPurgeStandbyList`, duplicating the StandbyList item (real page combining lives in
   `CleanCombinedMemory()`, class 130). Fixed in v0.33 D5.

## 5. Conclusion

The competitors' star counts prove **the audience exists and is large**, and also prove that
**stars reward simplicity**.

Combined with the standing commercial judgement (consumer is not viable; 3–10 B-side customers
is the only path):

> **Do not compete with memreduct on "simple". Make auditable memory scheduling the trust
> asset for professional / B-side buyers.** The distribution layer must be fixed (B-side
> procurement also checks whether it installs and updates properly); benchmark + agent
> ecosystem is where the real gap gets opened.

## Data sources (reproducible)

```bash
gh api "repos/<owner>/<repo>" --jq '{stars:.stargazers_count,forks:.forks_count,lang:.language,license:.license.spdx_id,created:.created_at}'
gh api "repos/<owner>/<repo>/releases?per_page=3" --jq '[.[]|{tag:.tag_name,dl:([.assets[].download_count]|add//0)}]'
gh api "repos/<owner>/<repo>/contributors?per_page=1&anon=1" -i | grep -i '^link:'   # contributor count
gh api "search/issues?q=repo:microsoft/winget-pkgs+MemPilot+is:pr" --jq '.total_count'
```

Repository size:

```bash
find src -name "*.cs" -o -name "*.xaml" | xargs wc -l | tail -1     # 31,148 total incl. bin/obj
find tests -name "*.cs" | xargs wc -l | tail -1                     # 11,826
grep -rho "\[Fact\]\|\[Theory\]" tests --include=*.cs | sort | uniq -c   # 662 / 36
```

Note: the src total includes generated files under `bin/obj`; hand-written code is roughly
22.3k lines plus 3.4k XAML.
