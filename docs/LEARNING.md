# OMNIX learning & memory — how it honestly works

OMNIX is a local-only desktop app: there is no OMNIX server. So "learning"
is split into three honest pieces: memory on the user's own machine, an
opt-in way to share anonymized structure, and a read-only knowledge pack
published in this GitHub repo that every install can fetch. Nothing is
uploaded silently, ever.

## 1. Local memory (survives update; removed completely on uninstall)

After each database build, OMNIX records one **build recipe** in:

```
%AppData%\OMNIX\memory\recipes.json
```

That folder is in the user's Windows profile, outside the program folder,
so recipes survive app updates; uninstall removes them completely (2026-12-21).
They are removed only if the user deletes the file or wipes their profile.
The store is bounded (500 recipes, deduplicated by structural hash, with
success/failure counts); a missing file starts empty, and a corrupt or
foreign file (bad JSON, wrong schema, duplicate keys, trailing content)
loads as corrupt — never as silently-empty — so the first overwrite keeps
one quarantined `recipes.json.corrupt.bak` copy instead of silently
destroying the evidence. A recording that cannot take the cross-process
lock or cannot persist reports failure instead of claiming memory that a
restart would not have, and a stale store refuses to save over recipes
another Office process recorded.
Writes hold a cross-process lock file and reload when another Office process
changed the file, so concurrent Excel processes merge instead of overwriting
each other. Eviction drops the least informative recipe first — a
repeated-failure warning (0 verified / 2 failed) is kept over a single win.

### What is recorded — and what is not

Recorded (structure only): template/kind (both whitelists — a template name,
`custom`, or a known Afghan domain such as `bakery` for نانوایی; a free-text
slug that could carry a transliterated person/organization name is dropped to
`custom`, and the app version must look like a version), language (`fa`/`en`), entity keys,
field keys + field types + structural traits (`required`, `total`, `formula`,
`aggregate`, `provinces`, `choices:N`, `lookup:<entity>`, `autofrom:<entity>`
— never choice values or formula text), compiled stage count, whether the
build verified, how many model corrections it took, app version, timestamps,
counts. Traits are part of the structural hash when present, so two shapes
with identical keys/types but different lookup/formula semantics no longer
share one "exact proven" identity; pre-trait recipes keep their old hash.

**Never recorded:** sheet names, titles, field labels, choice values, sample
rows, cell values, person names, organization names, file names or paths.
This is guaranteed by construction, not by filtering afterwards:
`RecipeMemory.FromSpec` copies only keys/types out of the spec and passes
each through a whitelist sanitizer (plain ASCII keys, known field types), so
user text cannot enter a recipe even from an unvalidated spec. A test builds
a spec full of distinctive Persian names/values and asserts none of them
appear in the export or the sharing link.

Code: `src/OMNIX.Core/Agent/Database/RecipeMemory.cs`
(`BuildRecipe`, `RecipeStore`, `RecipeMemory.StructuralHash`).

## 2. Sharing is opt-in and user-reviewed

The app cannot push to GitHub — it has no credentials and must never ask for
the user's. Sharing therefore works like this:

1. The user explicitly clicks **Share recipe (structure only)** or
   **Export recipes** in the About page's "Learning & memory" card
   (`LearningService.ShareLatestRecipeUrl()` / `ExportRecipesJson()`).
2. OMNIX opens the **prefilled recipe issue form** in the browser
   (`RecipeMemory.GitHubIssueUrl(repo, recipe)` →
   `issues/new?template=recipe.yml&title=…&recipe=…`, form in
   `.github/ISSUE_TEMPLATE/recipe.yml`): title + the anonymized recipe
   JSON in the form's recipe field, fully visible and editable. Naming
   the form matters — blank issues are disabled in the template
   chooser, so a bare title/body link is not a reliable share path.
3. The user reads it, ticks the form's required review confirmation
   (no names/data/keys; the issue is public and sharing is their
   choice) and presses **Submit** themselves (a free GitHub account is
   needed for that click; OMNIX never sees the password). Closing the
   tab shares nothing.

## 3. Maintainer review → knowledge pack → everyone

A maintainer reviews recipe issues/exports, merges the useful structure
into `knowledge/knowledge-pack.json` in this repo (recipes unioned by hash,
counts kept as the cumulative maximum (never summed —
summing double-counts one body of evidence on every pack version), `version` bumped, checksum recomputed), and commits it.
That human review step is deliberate: it keeps junk, duplicates and anything
sensitive out of the shared pack.

The pack schema:

```json
{
  "version": "1.3.0",
  "generatedUtc": "2026-12-31T00:00:00Z",
  "recipes": [ { "hash": "…", "kind": "school", "template": "school",
                 "language": "fa", "entities": [ … ], "stageCount": 0,
                 "verified": true, "corrections": 0, "successCount": 1,
                 "failureCount": 0, "appVersion": "0.4",
                 "firstSeenUtc": "…", "lastSeenUtc": "…" } ],
  "templateDefaults": { "default.language": "fa", "school.capacity": "200" },
  "checksum": "<sha-256 hex>"
}
```

The pack `version` is internal comparison data (its patch segment lets
a release pack replace its own prerelease); users only ever see the
two-number display form (`1.3`). `generatedUtc` is required and must be
a valid UTC stamp, and `templateDefaults` keys are lowercase only —
the advisor looks them up by lowercase template key, so an uppercase
key would be unreadable dead weight. A pack that breaks either rule is
rejected, checksum or not.

`checksum` is the SHA-256 of the canonical JSON of
`{version, generatedUtc, recipes, templateDefaults}` (recipes sorted by
hash, object keys sorted, no whitespace, integers only, non-ASCII raw
UTF-8). The exact canonical form is defined in `RecipeMemory.cs`
(`CanonicalJson`) and is reproducible from Python with
`json.dumps(obj, sort_keys=True, separators=(",", ":"), ensure_ascii=False)`
— over the *sanitized* pack (whitelisted kind/template/version, recomputed
recipe hashes, deduplicated recipes, valid shapes only: at least one
entity with fields, distinct entity/field keys, within the entity/field
caps). A pack whose raw form differs from its sanitized form fails
verification, by design.

## 4. Fetching updates: read-only, verified, offline-safe

An install may fetch the pack from the public raw GitHub URL, e.g.
`https://raw.githubusercontent.com/ali-shortcuts/omnix/main/knowledge/knowledge-pack.json`.
Reading a public file needs no account and no credentials. The app applies
the fetched pack **only** when all of these hold
(`KnowledgePack.TryUpdate`, network injected as a fetcher):

- the URL is `https://`,
- the response parses as a valid pack,
- the checksum verifies (tampered/corrupt downloads are rejected),
- the version is newer than the current pack (never downgrade).

Offline, fetch failure, bad JSON or checksum mismatch all keep the current
pack untouched and surface a short fa/en status in the About card. The pack
bundled inside the app (`KnowledgePack.BundledPack()`: all thirteen
templates as seed recipes plus defaults, version `1.2`, identical in
content to `knowledge/knowledge-pack.json`) is the fallback, so learning
works fully offline from first run. A successfully fetched pack is persisted
to `%AppData%\OMNIX\memory\knowledge-pack.json` (next to the recipes) so it
survives restart/update, removed on uninstall; a corrupt/tampered saved pack falls back to the
bundled one. Fetching happens only when the user clicks **Update knowledge**
in About — never automatically, and nothing is uploaded.

Merging (`KnowledgePack.Merge`, and the same cumulative rule in the advisor
and in import) unions recipes by hash with counts taking the maximum, so
merging the same pack repeatedly — or a pack containing your own shared
recipe — is idempotent and never inflates evidence. Outcome fields
(verified, corrections, app version) and classification (template/kind)
come from the most recent copy, so a bundled seed's `corrections: 0` cannot
erase a real repair history and a shape whose latest build failed is not
still labelled verified;
template defaults from the remote pack win per key only when the remote pack
is newer. `TryUpdate` additionally only merges when the remote version is
newer, and merging with no local pack still never downgrades below the
bundled pack. When a merge exceeds the parser caps, trimming keeps proven
shapes, repeated-failure warnings and the consumable defaults
(`default.*`, `*.capacity`, `*.language`) first.

Code: `src/OMNIX.Core/Agent/Database/KnowledgePack.cs`, wired by
`src/OMNIX.Core/Agent/Database/LearningService.cs` + the About card
(`Ui/Views/AboutView.xaml`).

## 5. Consumption — the build path reads memory back (advisory only)

Recipes are not write-only. On every database build the deterministic build
path consults local recipes plus the current pack (`RecipeAdvisor`, via
`LearningService.AdviseForSpec` / `AdviseForRequest` /
`ApplyTemplateDefaults`), under strict limits:

- **Advice, never control.** A proven shape is noted in the build preview;
  a shape that failed repeatedly warns (it never blocks); a failed spec for
  a known domain whose template shape is proven gets a
  `{"template":"…"}` hint in the SPEC ERRORS reply. Specs are never
  rewritten automatically.
- **Structure only.** Advice text contains entity/field keys + types,
  template names and counts — the same sanitized material recipes hold.
  No titles, labels, rows or values can surface, because recipes cannot
  contain them (inputs are re-sanitized on merge).
- **Pack defaults fill missing values only.** `templateDefaults` may fill
  a missing `capacity` (20–500) or `language` (`fa`/`en`) for a template
  build; anything the user/model supplied always wins, and unknown keys
  or out-of-range values are ignored.
- **Local and offline.** Consumption reads the local store and the
  already-fetched/bundled pack (stamp-cached, no re-parse per build).
  Sharing stays exactly as opt-in as section 2; nothing is uploaded.

- **Evidence, not just counts.** Advice ranks by confidence: Wilson lower
  bound of verified/(verified+failed), recency decay (365-day half-life,
  floored so tested templates never expire), and a corrections penalty.
  3/0 outranks 51/50; one lucky build is weaker than twenty. Ranking is
  deterministic (hash tie-break), discounts language/domain mismatch, and
  the preview note is Persian for a Persian spec, English otherwise.
- **Proactive, not only reactive.** The Excel system prompt carries a
  bounded proven-template hint from memory before the model picks a spec
  (the Claude/ChatGPT/Copilot pattern of injecting relevant memory up
  front), instead of learning surfacing only after a failed spec.
- **Catalogue top-k.** The bundled pack's 1,459-type catalogue seeds are
  unverified and template-less, so proven-only retrieval could never
  surface them. On database-build rounds the prompt also carries a
  top-3 catalogue structure hint (≤1,200 chars, labelled unverified)
  ranked by alias-precise kind (هوتل→hotel, شفاخانه→hospital,
  مالداری→livestock), detected template/domain/fallback, whole-word
  Dari/English domain terms (زکات، جواهرات، تنخواه، مشاغل/ISCO,
  jewellery, salary…) and IDF-weighted token overlap over stemmed,
  synonym-expanded request tokens (معاش→payroll, کندو→hive,
  staff→employee), so generic words (sales/status/date) and glued
  substrings (بانک in بانکی) cannot retrieve a wrong structure; an
  unrelated or merely generic request gets no hint and its prompt is
  unchanged. Measured top-1 hit quality over Dari/English shop, fuel,
  gold, payroll, attendance, clinic, beekeeping, ISCO and unknown
  prompts: 26/41 before, 43/43 after (RetrievalQualityLaneTests).
- **Defaults repair garbage.** Pack defaults fill a missing *or invalid*
  capacity/language (a weak model's `"capacity":"many"` no longer blocks
  the learned default); a valid supplied value is never overridden, and
  defaults also apply to the deterministic fallback template.

## 6. User control — pause, delete, import (About card)

Compared against proven products — Claude memory topics (view/edit/delete,
pause vs reset), ChatGPT saved memories (manage/delete, temporary chat),
Microsoft Copilot saved memories (manage, delete one/all, toggle off),
Cursor/Windsurf rules+memories (human-approved, workspace-scoped), Devin
Knowledge (trigger-described recall) — OMNIX adopts the controls that fit a
local-only app and rejects cloud sync, silent auto-upload and free-text
personal memory:

- **Pause learning** stops recording *and* using memory (advice, defaults,
  prompt hint) while keeping what is stored; resume restores it. The flag
  is a file beside the recipes, shared by every Office process. Toggling
  it takes the same cross-process lock as recording, and recording
  re-checks the flag inside that lock (`LearningService.RecordBuild`), so
  pausing right after a build still stops that build being recorded. If
  the flag cannot be probed, learning fails closed (treated as paused),
  and the About card reports the state that actually persisted.
- **Delete saved recipes** forgets all local recipes (the knowledge pack
  is separate and untouched). One-recipe forget exists in the core API.
- **Import recipes** restores an anonymized export from another PC —
  bounded, schema-checked (`omnix-recipes/1`; duplicate keys, trailing
  content, non-object entries, junk shapes and over-cap files are rejected
  whole, never half-imported), re-sanitized, idempotent (re-importing the
  same file changes nothing — including which recipe counts as "latest"
  for sharing), metadata-enriching (kind, first-seen, corrections merge
  cumulatively), and only reported as imported once persisted.
  Export already existed; memory is now portable both ways.

## UI text (short, fa/en — implemented in About, `S.Learning.*` keys)

| Where | English | Persian |
|---|---|---|
| After a verified build | "Saved to OMNIX memory on this PC" | «در حافظهٔ OMNIX در همین کامپیوتر ذخیره شد» |
| Share button | "Share recipe (structure only)" | «اشتراک‌گذاری دستور ساخت (فقط ساختار)» |
| Share explanation | "No names or data — only table structure. You review it on GitHub before sending." | «بدون نام و داده — فقط ساختار جدول‌ها. پیش از ارسال، در GitHub بررسی می‌کنید.» |
| Pack updated | "Knowledge updated to version X" | «دانش به نسخهٔ X به‌روز شد» |
| Offline | "Offline — using built-in knowledge" | «آفلاین — از دانش داخلی استفاده می‌شود» |
| Pause button | "Pause learning" | «توقف یادگیری» |
| Paused | "Learning paused — nothing is recorded or used until you resume." | «یادگیری متوقف شد — تا ازسرگیری، هیچ‌چیز ثبت یا استفاده نمی‌شود.» |
| Delete button | "Delete saved recipes" | «حذف دستورهای ذخیره‌شده» |
| Imported | "Recipes imported: {0} new or updated." | «دستورها وارد شدند: {0} دستور جدید یا به‌روز.» |

## Limits, stated plainly

- No server means no automatic global learning: shared knowledge grows only
  as fast as users opt in and a maintainer merges. That is the honest
  trade-off for a local-only app with no accounts.
- A recipe proves a *shape* built and verified; it does not contain the
  workbook, so it can guide future builds (defaults, proven structures,
  correction counts) but cannot recreate anyone's data.
- The checksum detects corruption/tampering of the download relative to the
  published pack; trust in the pack itself comes from it living in this
  repo under maintainer review.
- Learning covers database builds only: Word/PowerPoint outcomes and
  spec-parse failures (no shape to record) are not learned yet, sharing
  still offers the latest recipe rather than a picker, and pack fetching
  stays a manual About click by design.
