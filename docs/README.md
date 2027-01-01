# OMNIX documentation index

Current product version is **v0.4** (Lite and Offline installers; version
numbers are always exactly two numbers). Start with the repository
[README](../README.md), then use this index. Documents are grouped so a
dated historical record is never mistaken for current guidance.

## Users

- [INSTALL.md](INSTALL.md) — install (Lite/Offline), first run, troubleshooting.
- [RELEASE-NOTES.md](RELEASE-NOTES.md) — v0.4, v0.3 and v0.2 release notes (fa/en).
- [DIAGNOSTICS.md](DIAGNOSTICS.md) — bug monitor: send `omnix-bugs.json` complete.
- [PROVIDER_MATRIX.md](PROVIDER_MATRIX.md) — free-first providers, keys, Afghanistan notes.
- [DATABASE-REAL-MACHINE-TEST.md](DATABASE-REAL-MACHINE-TEST.md) — real-Office database checklist.

## Current engineering guidance

- [ARCHITECTURE.md](ARCHITECTURE.md) — layer map, installer flow, request lifecycle.
- [DATABASE-ENGINE.md](DATABASE-ENGINE.md) — deterministic database compiler.
- [AFGHAN-SKILL.md](AFGHAN-SKILL.md), [AFGHAN-EXAMPLES.md](AFGHAN-EXAMPLES.md),
  [AFGHAN-GOVERNMENT.md](AFGHAN-GOVERNMENT.md), [DARI-LEXICON.md](DARI-LEXICON.md),
  [COMPOSITIONAL-SKILL.md](COMPOSITIONAL-SKILL.md) — Afghan templates, terms, composition.
- [AGENT-WIRING.md](AGENT-WIRING.md), [CAPABILITY-COVERAGE.md](CAPABILITY-COVERAGE.md),
  [OFFICE-CAPABILITIES.md](OFFICE-CAPABILITIES.md),
  [OFFICE-MAP.md](OFFICE-MAP.md), [VISUAL-LOOP.md](VISUAL-LOOP.md),
  [DESIGN-SYSTEM.md](DESIGN-SYSTEM.md), [LEARNING.md](LEARNING.md) — agent, tools, UI.
- [SKILLS-RESEARCH.md](SKILLS-RESEARCH.md), [SKILLS-HARDENING.md](SKILLS-HARDENING.md) —
  Agent Skills standard adoption (no scripts; deterministic C# execution).
- [SECURITY.md](SECURITY.md), [REQUIREMENTS-TRACEABILITY.md](REQUIREMENTS-TRACEABILITY.md),
  [SPEC-COMPLIANCE.md](SPEC-COMPLIANCE.md), [COMPETITOR-RESEARCH.md](COMPETITOR-RESEARCH.md),
  [OPENCODE-FEASIBILITY.md](OPENCODE-FEASIBILITY.md).
- [ENGINEERING-PLAYBOOK.md](ENGINEERING-PLAYBOOK.md) — how v0.2 was built, bug
  classes fixed, future risks, exact upgrade checklist, cleanup policy.
- [CROSS-APP-HANDOFF.md](CROSS-APP-HANDOFF.md), [PERFORMANCE.md](PERFORMANCE.md),
  [STARTUP-MEMORY.md](STARTUP-MEMORY.md), [OFFICE-COMPATIBILITY.md](OFFICE-COMPATIBILITY.md)
  — cross-app handoff, speed, startup/memory, Office version compatibility.
- [SIZE-AUDIT.md](SIZE-AUDIT.md) — why Lite and Offline installers exist.

## Verification and release gates

- [CI-VERIFICATION.md](CI-VERIFICATION.md) — what green CI proves, development-preview
  boundary (four exact-head gates), and what still needs a real machine.
- [PRODUCTION-EVIDENCE-RUNBOOK.md](PRODUCTION-EVIDENCE-RUNBOOK.md) — canonical
  real-machine acceptance procedure (`tools/bound-real-acceptance.ps1` entrypoints).
- [INTERACTIVE-OFFICE-RUNNER.md](INTERACTIVE-OFFICE-RUNNER.md),
  [ISOLATED-OFFICE-LAB.md](ISOLATED-OFFICE-LAB.md), [LIVE-TEST-PLAN.md](LIVE-TEST-PLAN.md).

## Historical records (dated snapshots, not current guidance)

These describe a change or audit at a point in time. Current behaviour is
defined by the code and the guidance above; counts, defaults and version
labels inside a snapshot may have moved on since.

- [ISSUES-TRIAGE-2026-12-20.md](ISSUES-TRIAGE-2026-12-20.md),
  [OLD-VS-NEW-AUDIT-2026-12-20.md](OLD-VS-NEW-AUDIT-2026-12-20.md)
- [OFFICE-EXECUTION-UPDATE.md](OFFICE-EXECUTION-UPDATE.md),
  [VSTO-REGISTRATION-HOTFIX.md](VSTO-REGISTRATION-HOTFIX.md) — root-cause record for the
  canonical versionless VSTO registration path now implemented in the installer.

## Tools

All 37 scripts in `tools/` are live acceptance/diagnostic harnesses: every
one is referenced by a workflow, a `build/*-contract-gates.ps1` check, the
bound real-acceptance runner, or the runbook above. Their raw PASS files are
not production evidence by themselves — use the canonical entrypoints in
[PRODUCTION-EVIDENCE-RUNBOOK.md](PRODUCTION-EVIDENCE-RUNBOOK.md).
