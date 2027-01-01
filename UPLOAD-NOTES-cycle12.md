# Upload package notes — cycle12 (local only, delete at merge)

Public release stays v0.3. This local tree is the v0.4 bump plus the
v0.4 gap fixes with cycle12 merged in. Nothing here is uploaded until
Ali approves the card while present.

## What to push

- Non-workflow changes first through the GitHub App on the PR branch:
  the installer comment scrub, README alignment, the recount commit
  (last, after every lane merges), and this notes file.
- Workflow changes cannot be pushed by the GitHub App. Apply them in
  the signed-in GitHub browser editor on the same PR branch, one file
  at a time, committing each: the database-tests install.ps1 parse gate
  (cycle11), the acceptance-scripts + test-coverage gates
  (cycle12), and the windows-smoke embedded-payload paths
  (cycle12). Record the new exact head after browser
  edits; CI evidence binds to that head.
- After browser edits, verify the PR diff shows exactly the intended
  workflow changes and nothing else.

## Approval cards (batch, Ali present)

- Push and PR upload card for the non-workflow commits.
- Browser workflow-apply session; no card, but a sign-in prompt may
  need Ali present.
- Merge card only after exact-head CI is green.
- The v0.4 version bump is already in this local tree; publishing
  the v0.4 release is a separate Ali decision. Release body stays empty;
  assets are the Lite installer, the Offline installer, and the
  checksum file only.

## CI watch list, in likely failure order

- Database gates: docs-count preflight, installer script preflight,
  localization, contrast, secret-shape gates.
- Database shards and summary: aggregate total against the docs pin,
  shard timeouts.
- Windows build: VSTO build, acceptance scripts, payload guards,
  installer compile for both variants, size gates, artifact manifest.
- Windows smoke: clean refusal, simulated-host install, registry and
  task assertions, uninstall clean removal.
- Contract, request-budget, and release-provenance workflows.
- A preview publish never substitutes for the smoke result.

## Known risks carried into upload

- The PowerShell install script parse step was added locally in
  cycle11 (database-tests gates job, pwsh AST parse of install.ps1);
  it is part of the browser-applied workflow changes, not pushable
  by the GitHub App.
- The smoke workflow PR path filter covers src/** and
  install.ps1 (cycle11) plus knowledge/**, skills/** and
  OMNIX.sln (cycle12, embedded payload); those workflow edits
  are browser-applied, like the database-tests gates above.
- The acceptance-scripts and test-coverage gates joined the
  database-tests gates job in cycle12 (previously run by no
  workflow); both pass locally, first CI run is the proof.
- The preview workflow does not wait for the smoke workflow.
- Installer payload text outside the installer script is outside the
  English-only gate; it reads English-only today.
