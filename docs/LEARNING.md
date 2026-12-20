# OMNIX learning & memory — how it honestly works

OMNIX is a local-only desktop app: there is no OMNIX server. So "learning"
is split into three honest pieces: memory on the user's own machine, an
opt-in way to share anonymized structure, and a read-only knowledge pack
published in this GitHub repo that every install can fetch. Nothing is
uploaded silently, ever.

## 1. Local memory (survives update/uninstall of the program)

After each database build, OMNIX records one **build recipe** in:

```
%AppData%\OMNIX\memory\recipes.json
```

That folder is in the user's Windows profile, outside the program folder,
so recipes survive app updates and uninstalling/reinstalling OMNIX itself.
They are removed only if the user deletes the file or wipes their profile.
The store is bounded (500 recipes, deduplicated by structural hash, with
success/failure counts); a missing or corrupt file simply starts empty.

### What is recorded — and what is not

Recorded (structure only): template/kind, language (`fa`/`en`), entity keys,
field keys + field types, compiled stage count, whether the build verified,
how many model corrections it took, app version, timestamps, counts.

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
2. OMNIX opens a **prefilled GitHub issue** in the browser
   (`RecipeMemory.GitHubIssueUrl(repo, recipe)`): title + the anonymized
   recipe JSON, fully visible and editable.
3. The user reads it and presses **Submit** themselves (a free GitHub
   account is needed for that click; OMNIX never sees the password).
   Closing the tab shares nothing.

## 3. Maintainer review → knowledge pack → everyone

A maintainer reviews recipe issues/exports, merges the useful structure
into `knowledge/knowledge-pack.json` in this repo (recipes unioned by hash,
counts summed, `version` bumped, checksum recomputed), and commits it.
That human review step is deliberate: it keeps junk, duplicates and anything
sensitive out of the shared pack.

The pack schema:

```json
{
  "version": "1.0.0",
  "generatedUtc": "2026-12-19T00:00:00Z",
  "recipes": [ { "hash": "…", "kind": "school", "template": "school",
                 "language": "fa", "entities": [ … ], "stageCount": 0,
                 "verified": true, "corrections": 0, "successCount": 1,
                 "failureCount": 0, "appVersion": "1.0.0",
                 "firstSeenUtc": "…", "lastSeenUtc": "…" } ],
  "templateDefaults": { "default.language": "fa", "school.capacity": "200" },
  "checksum": "<sha-256 hex>"
}
```

`checksum` is the SHA-256 of the canonical JSON of
`{version, generatedUtc, recipes, templateDefaults}` (recipes sorted by
hash, object keys sorted, no whitespace, integers only, non-ASCII raw
UTF-8). The exact canonical form is defined in `RecipeMemory.cs`
(`CanonicalJson`) and is reproducible from Python with
`json.dumps(obj, sort_keys=True, separators=(",", ":"), ensure_ascii=False)`.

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
bundled inside the app (`KnowledgePack.BundledPack()`: the ten Afghan
templates as seed recipes plus defaults, version `1.0.0`, identical in
content to `knowledge/knowledge-pack.json`) is the fallback, so learning
works fully offline from first run. A successfully fetched pack is persisted
to `%AppData%\OMNIX\memory\knowledge-pack.json` (next to the recipes) so it
survives restart/uninstall; a corrupt/tampered saved pack falls back to the
bundled one. Fetching happens only when the user clicks **Update knowledge**
in About — never automatically, and nothing is uploaded.

Merging (`KnowledgePack.Merge`) unions recipes by hash with counts summed;
template defaults from the remote pack win per key only when the remote pack
is newer. Merge each fetched pack at most once (merging the same pack twice
would double-count) — `TryUpdate` already guarantees this by only merging
when the remote version is newer.

Code: `src/OMNIX.Core/Agent/Database/KnowledgePack.cs`, wired by
`src/OMNIX.Core/Agent/Database/LearningService.cs` + the About card
(`Ui/Views/AboutView.xaml`).

## UI text (short, fa/en — implemented in About, `S.Learning.*` keys)

| Where | English | Persian |
|---|---|---|
| After a verified build | "Saved to OMNIX memory on this PC" | «در حافظهٔ OMNIX در همین کامپیوتر ذخیره شد» |
| Share button | "Share recipe (structure only)" | «اشتراک‌گذاری دستور ساخت (فقط ساختار)» |
| Share explanation | "No names or data — only table structure. You review it on GitHub before sending." | «بدون نام و داده — فقط ساختار جدول‌ها. پیش از ارسال، در GitHub بررسی می‌کنید.» |
| Pack updated | "Knowledge updated to version X" | «دانش به نسخهٔ X به‌روز شد» |
| Offline | "Offline — using built-in knowledge" | «آفلاین — از دانش داخلی استفاده می‌شود» |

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
