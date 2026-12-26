# Open-issues triage — 2026-12-20

All **144** open issues in `ali-shortcuts/omnix` were fetched and reviewed
(#1–#145; #46 is not open). **143 were auto-filed by `github-actions`**
between 2026-08-29 and 2026-09-08 against the pre-rebuild code; exactly
**one** (#53) is a human tracking issue. There are no user-reported bugs
and no feature requests in the list.

| Category | Count | Verdict |
|---|---:|---|
| TEMP VSTO diagnostic | 98 | Obsolete — bulk-close |
| CI build failure | 35 | Already fixed / obsolete — bulk-close |
| CI SILENT-INSTALL failure | 10 | Cascade / expected behaviour — bulk-close |
| Production release gate (#53) | 1 | Keep open, rewrite for v0.2 |
| **Total** | **144** | **143 close, 1 keep** |

Version stays **v0.2** (two numbers) through upgrade rounds until proven
on real Office; no version bump, tag or new release is part of this triage.
Closing the 143 does **not** claim real-Office proof — that remains #53.

## TEMP VSTO diagnostic — 98, obsolete

Issues: #31–45, #47–48, #50, #54–129, #131, #135, #139, #143.

91 of 98 are the same expected event: the installer running on an
Office-less CI runner and correctly failing Office detection
(`OFFICE_DETECTION_ERROR`). 5 are "(file empty or missing)", 2 are
"no matching lines". No stack trace or actionable defect in any of them.
That condition is now a designed, asserted test case
(`windows-smoke.yml` Phase A office-less refusal, Phase B simulated
hosts), and diagnostics surface as annotations/step summary/artifacts.

## CI build failure — 35, already fixed

- **#1–#5** pre-rebuild C# compile errors (CS0118/CS0103/CS0234/CS1061,
  MSB3245 PowerPoint reference). Superseded code; current solution builds
  signed on windows-2022, 3,771 tests pass.
- **#6–#11** VSTO MSBuild task / runner image (MSB4018
  `VerifyClickOnceSigningSettings`, `FindRibbons`). Fixed by pinning
  `windows-2022`, `build/ensure-vsto-sdk.ps1`, and
  `build/build-with-fallbacks.ps1` (XML Ribbon, signing preserved).
- **#12–#15, #49, #52, #130, #133, #134, #137, #138, #141, #142, #145**
  Inno Setup compile errors in the old `installer.iss`. Current script
  compiles both Lite and Offline installers in CI with size guards.
- **#17, #19, #21, #26, #28, #30** no diagnostic output captured —
  cascade companions, nothing actionable.
- **#22, #24** truncated `vstor_redist.exe` download (exact duplicates).
  Now official URL + size check + Authenticode signer + SHA-256 pin.
- **#16, #18** false positives — bodies show successful compile / clean
  Defender scan; filing-logic bug in the removed auto-issue mechanism.

Exact-duplicate body groups: {#22,#24}, {#17,#21,#26,#28,#30},
{#49,#52}, {#130,#133,#134,#137,#138,#141}, {#142,#145}.

## CI SILENT-INSTALL failure — 10, cascade / expected

- **#25, #27, #29** Office not detected on an Office-less runner —
  expected, now explicitly asserted in `windows-smoke.yml` Phase A/B.
- **#20, #23, #51, #132, #136, #140, #144** byte-identical
  "(no install_test.log or install-debug.log produced)" — the installer
  never ran because the same run's build already failed. Pure cascades.

## #53 production gate — keep, rewrite

Keep #53 open: its core claim is still true (hosted CI ≠ real Office
proof; real Windows/Office behaviour unproven). Rewrite it for v0.2:
drop the v3/dev-preview identity block and mandatory old provider list;
bind to the then-current exact commit + Lite/Offline SHA-256; free-first
provider tiers (Kilo keyless, one keyed free tier, custom
OpenAI-compatible; Gemini/Mistral/HF/Cerebras optional); add database
E2E in real Excel, fa RTL/en LTR visual check, Lite download-consent and
Offline paths, and the bug-monitor JSON check. Blocked sections remain:
real Office install/persistence/pane, functional E2E, Office→provider→UI,
live providers, local/offline model, lifecycle + consumer security, and
production signing (deferred certificate decision for the owner; signing
changes the installer hash, so bound evidence regenerates after signing).
Read its existing comments before overwriting the body.

## Recurrence prevention

No current workflow can auto-file issues: no `issues: write` anywhere
(eight workflows `contents: read`; only `development-preview-release.yml`
writes contents), no `gh issue create` / `createIssue` /
`actions/github-script` in the repo. `build/check-no-auto-issues.py`
fails if that ever returns. If CI-to-issue reporting is ever reintroduced
deliberately: one deduplicated issue per error fingerprint
(search-and-update), failure-only, capped, auto-close on success —
never one issue per run.

## Closure plan (needs owner approval to execute on GitHub)

1. Bulk-close the 143 auto-filed issues as *not planned / obsolete* with
   one shared comment citing this triage, current CI 6/6 green, and #53
   as the remaining real-Office gate.
2. Rewrite #53 as above; keep it open.
3. Push this triage + guard script via PR, CI green, merge.
4. Refresh the same **v0.2** release assets only if code changed;
   docs/guard-only changes need no asset refresh and no new tag.
