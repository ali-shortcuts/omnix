# OMNIX professional quality audit — how zero-bug teams actually work

> Honest premise: no professional team ships "zero bugs". The clean products
> come from a system that (1) makes whole bug classes impossible by
> construction, (2) catches the rest before release with layered automated
> proof, and (3) detects and rolls back fast when something still escapes.
> This document audits OMNIX against that system and records the gaps.

## Audit checklist (status at this lane's base commit)

| Practice | OMNIX status | Evidence / gap |
|---|---|---|
| Test pyramid (many unit, fewer integration, few E2E) | Partial | One huge pure-logic harness (110 test files, tens of thousands of checks). Real-Office E2E is the thin top and is still unproven (issue #53). |
| Coverage measurement + ratchet | **Gap → started** | No coverlet/line coverage. `build/check-test-coverage.py` now measures which Core files are even compiled into the harness (111/148 = 75.0% all, 82.8% pure-logic after coverage lane A; AiGateway 25/26, only AiGateway.cs out — Office Interop via OfficeCapabilityRegistry) and ratchets the floor up only. Next: coverlet line % in CI. |
| Property-based tests | **Gap → started** | `ProQualityPropertyTests` adds seeded laws: Jalali round-trips, digit normalization idempotence, SSE chunking-invariance, parser never-throw, secret never survives redaction. |
| Fuzzing parsers (formula/JSON/SSE/Persian amounts) | Partial | `FuzzTests` (malformed spec, bidi, injection, streams) + new mutation fuzz for provider JSON and database spec. Formula parser and amount-in-words still need dedicated fuzz corpora. |
| Mutation testing | Missing | No Stryker.NET run yet. Sample run on JalaliCalendar + LogRedactor is the cheapest first step; do not gate CI on it until the score baseline exists. |
| Static analysis | Partial | CodeQL runs in CI. No Roslyn analyzers / warnings-as-errors in the projects yet — turn on `AnalysisLevel` + treat warnings as errors for new code first, then ratchet. |
| Contract tests | Partial | Anti-drift/contract workflow + provider protocol tests exist. Provider adapters (64 Core files outside the harness, incl. most adapters) need recorded-fixture contract tests. |
| Snapshot/golden tests | Partial | Golden expectations exist inside suites (templates, formulas) but no dedicated golden-file mechanism with reviewed diffs. |
| Deterministic/reproducible build | Partial | Build identity + SHA-256 provenance in CI; `DeterministicBuildTests` exist. Full byte-reproducible installer not claimed. |
| Feature flags / kill switch | Missing | No flag system. Minimum viable: a settings-backed kill switch for update check and for each provider family, defaulting safe, checked before use. |
| Canary / beta ring | Partial | Preview badge + update channel exist in the v0.2 line; no staged rollout percentage or beta ring yet. Preview users are the canary by label only. |
| Observability | Strong | Dual bug monitors (independent second recorder, hash chain, divergence itself recorded), redaction in both, exportable JSON. This is ahead of most small products. |
| Release checklist + rollback | **Gap → written below** | Was tribal knowledge in chat. Now explicit. |
| Small-PR / trunk discipline | Weak | Long-lived integration branches with hundreds of files are the opposite of the professional pattern and are a root cause of merge/CI pain. See discipline below. |

## Why OMNIX still feels "not clean" despite huge test counts

1. **Counts are not coverage.** 46k checks can still miss whole files:
   64 of 148 Core files are not compiled into the test harness at all.
2. **The top of the pyramid is missing.** Real Excel/Word/PowerPoint on a
   real Windows machine is where the user-visible bugs lived; Linux logic
   tests cannot see WPF/COM behaviour.
3. **Big-bang integration.** Hundreds of files land at once, so CI failures
   arrive in batches and root causes hide. Professionals merge small,
   green, reviewable slices continuously.
4. **No ratchets.** Without coverage/warning floors that only move up,
   quality silently slides between heroic fix rounds.

## Release checklist (every release, no exceptions)

1. Exact-head CI green on the release commit (all workflows, not a subset).
2. Full local suite + all `build/check-*.py` gates green, counts recorded.
3. Coverage gate (`check-test-coverage.py`) green; floor raised if it rose.
4. Version is exactly two numbers (v0.2) on every user-visible surface;
   README English-only with exact counts and installer sizes.
5. Release body empty; assets exactly Lite + Offline + `SHA256SUMS.txt`;
   checksums verified against the uploaded files, direct links opened.
6. Proven/unproven split written honestly (real Office proof state).
7. Previous release assets kept reachable for rollback until the new one
   has survived real-machine testing.

## Rollback procedure

1. If a released build is broken on a real machine: point the release page
   back to the previous known-good assets (same tag only if the version did
   not change; otherwise publish the fix as the next two-number version).
2. The in-app updater must never offer a build whose checksum or identity
   check fails — it fails closed and stays on the current version.
3. Record the incident in the bug monitor export and open a regression test
   for the exact failure before the fix ships.

## Small-PR / trunk discipline (adopt from now)

- One concern per PR; target under ~400 changed lines outside generated data.
- Branch lives hours, not weeks; merge to trunk daily behind green CI.
- Every bug fix ships with the regression test that would have caught it.
- New parser/input surface ships with a property/fuzz law, not only examples.
- Ratchets (coverage floor, warnings) only move in the improving direction.
