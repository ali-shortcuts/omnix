# Performance (v0.2, lane 13 audit)

Deterministic benchmarks (min of 3 rounds, shared Linux CPU, net8 test
harness compiling the shipped sources; absolute numbers vary with host
load, ratios are the signal). Sink values were identical before/after,
and `PerfLaneTests` pins behaviour equivalence.

| Path | Before | After |
| --- | ---: | ---: |
| AfghanIntent.Detect (Dari hit) | 182 µs | 33 µs |
| AfghanIntent.Detect (English hit) | 159 µs | 6 µs |
| AfghanIntent.Detect (no hit) | 104 µs | 4 µs |
| DariLexicon.NormalizeHeading (miss) | 113 µs | 0.5 µs |
| CompositionPrimitives.Select | 53 µs | 17 µs |
| SkillSelector.Select (Dari) | 560 µs | 27 µs |
| SkillSelector.Select (no match) | 634 µs | 29 µs |
| SkillSelector.Select (typo) | 332 µs | 3 µs |
| SkillGate.RenderSlice | 717 µs | 142 µs |
| DatabaseCompiler.Compile (6 entities × 12 fields × 20 rows) | 7.6 ms | 4.4 ms |
| BugMonitor.Record (400 events, ~208 KB file) | 19.2 ms | 5.6 ms |

## Algorithms / structures

- **Intent/lexicon**: compile-time lexicons are indexed once in static
  constructors. `Detect` and composition keyword selection run a single
  Aho-Corasick pass (O(text + matches)) instead of one substring scan
  per alias/keyword; winner/scoring rules unchanged (longest alias,
  lexicon-order ties; ASCII word boundaries verified at match position).
  Heading/alias/template resolution is dictionary lookup. `Normalize`
  is single-pass with ASCII/Arabic-letter fast paths and an exact
  Unicode fallback.
- **Skill selection/slicing**: prepared triggers (normalized/joined/
  tokens) cached per trigger-array identity in a weak table; ASCII
  trigger matching is a manual boundary scan (no per-trigger Regex
  compile); the request is normalized/joined once. Typo tolerance uses
  a linear one-edit check for distance 1, reused DP rows for distance
  2, and stops at the first distance-1 pack. Slice rendering caches
  prepared instruction/reference lines per pack text (weak keys),
  keyword-hit counts per render, and detects the domain once.
- **Database compile**: list-column index map (no `FirstOrDefault` +
  `IndexOf` per field), inline validation length computed
  arithmetically (no join of up to 500 choices), formula placeholders
  scanned manually in one pass (no Regex per sample row), row
  validation uses a per-entity field dictionary.
- **Bug monitor**: the persist path reuses the parsed document when
  the file stamp (path+length+mtime, checked under the cross-process
  mutex) is unchanged, and serializes once instead of compact +
  indented on every record. Export/self-check reads stay fresh;
  error/fatal records remain synchronous (crash evidence first).
- **Chat**: "show earlier" walks to the transcript anchor instead of
  copying the whole block collection per inserted message. The
  last-100 render window, 150 ms streaming delta batching, settings
  watcher debounce + stat poll, and offset-based SSE reader were
  audited and already bounded; unchanged.

## Unproven

Real Office performance (COM stage execution, WPF layout/rendering,
Windows file/mutex costs, Stop responsiveness on a real machine) is
not proven by these numbers and still needs the real-machine test.
Compile/record costs above are pure-logic only.
