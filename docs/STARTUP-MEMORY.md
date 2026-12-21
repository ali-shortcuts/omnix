# OMNIX v0.1 — startup & memory audit

Scope: host load, ribbon/pane creation, settings/knowledge/skills
lazy-vs-eager, assembly/resource loading, chat/database-compile
allocations, cache bounds. Measures are deterministic proxies
(operation counts, bytes loaded), not wall-clock claims. Real Office
startup time remains unproven until measured on Windows + Office.

## Startup path (before)

1. VSTO static ctor → `Logger.Startup` → synchronous bug-document
   rewrite (read + parse + trim + summary + atomic write of
   `omnix-bugs.json`, up to 2 MB, under a cross-process mutex with a
   750 ms wait). Every lifecycle milestone repeated this on the Office
   UI thread: static ctor, startup begin, settings loaded, events
   attached, GetCustomUI, ribbon load, startup complete, pane created
   ≈ 8–10 full rewrites before the pane appeared, each also serializing
   the whole document a second time just to check the byte cap.
2. Ribbon constructor touched `SettingsManager.Instance`: settings.dat
   read, DPAPI unprotect of every key, FileSystemWatcher + 5 s poll
   timer, possible synchronous purge/migration save (mutex + retries).
   The payload JSON was parsed twice per load/reload/save-merge.
3. `EnsureSharedServices` built a shared `AiGateway` +
   `ProviderRegistry` (~20 adapters) and fired a local-provider probe —
   for a gateway nothing ever read. Each pane builds its own gateway
   and probes itself.
4. Pane creation (auto-open ~1.5 s after startup) constructed all
   three pages: Chat (25.8 KB XAML), Settings (20.2 KB), About
   (16.8 KB), although only Chat shows. About's constructor also ran
   environment detection and read the recipe store + knowledge pack.
5. First pane's skill picker parsed every bundled + user skill pack
   synchronously on the UI thread (bundled skills ≈ 25 KB of markdown
   plus references; user packs unbounded by count, bounded per file).
6. Localization was already lazy per language (`Lazy<>` fa/en tables,
   40.2 KB / 31.2 KB); only the selected language loads, English also
   loads as fallback. Knowledge pack (74 KB) and Office reference load
   on first use, not at startup. Environment self-check already ran on
   a background task.

## Fixes

- **Bug monitor coalescing**: info-severity events batch for 1.2 s
  (bounded at 128, drops counted) and land in one rewrite. The
  synchronous `startup-debug.log` line still records every milestone
  immediately; warning/error/fatal, shutdown/export flush, and the
  self-check flush the batch first, in order. Proxy: 10 milestones =
  10 rewrites → 1; a 200-milestone flood = 1. The byte-cap trim skips
  its whole-document serialize when a conservative size estimate fits.
- **No unused shared gateway/probe** in any host; instead skill packs
  prewarm on a background task during startup so the first pane's
  picker hits the cache.
- **Settings payload parsed once** per load/reload/save-merge
  (date-like strings stay strings).
- **Key-load failures aggregated**: a crafted settings.dat with 600
  undecryptable entries used to log (and synchronously rewrite the bug
  document) per entry on the settings-load thread; now one summary
  line with counts + first provider (proxy: ≤3 rewrites, tested).
- **Settings/About pages are lazy**: placeholder hosts in
  `WorkspaceView.xaml`; the views (and About's system-card/learning
  loads) are built on first show. `View.Settings`/`View.About` are
  null until then; refresh paths already null-checked, and a page
  first shown later picks up current language/theme/settings.
- **Chat memory bounded**: in-memory turns mirror the persisted
  `HistoryMaxMessages` cap (default 500, floor 100, ceiling 10000);
  retained image PNG bytes are capped at 32 MB newest-first (older
  images keep metadata, as after a restart). ChatView's full-history
  list is capped without breaking Earlier paging indices.
- **Trigger matching cache**: normalized form + compiled regex per
  trigger, bounded at 512; concept/build-verb forms precomputed;
  space-stripped request computed once per scoring pass.

## Already bounded (verified, unchanged)

Bug document (500 events / 2 MB, breadcrumbs 300, pending batches
100), settings file (4 MB, 200 protected + 400 preserved keys),
history file (8 MB, 2M-char text budget), recipe store (500 / 4 MB),
model-capability evidence (1000, 2 h expiry), audit timings
(64 operations × 200), system-card cache (single entry), ribbon image
cache (fixed control set), rendered chat bubbles (windowed, trimmed
while pinned), database compile (bounded spec/stages; `ToPlanSteps`
DeepClone is deliberate isolation, kept).

## Unproven

- Real Windows/Office startup time, ribbon/pane first-paint, and the
  lazy-page navigation need the compiled-WPF acceptance harness and a
  real Office machine; Linux tests prove counts and contracts only.
- If Office crashes within the 1.2 s coalescing window, the last info
  milestones are in `startup-debug.log` but may not yet be in
  `omnix-bugs.json`; warnings/errors/fatals are never deferred.
