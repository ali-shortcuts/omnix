# Capability expansion wave (v0.2, local)

## What expanded, measurably

| Surface | Before | Now | Proof |
|---|---:|---:|---|
| Native Office capability registry | 323 | 324 | page.setup added for batch print, honestly separate |
| Composition primitives | 34 | 134 | `CompositionPrimitives.All`, unique ids tested |
| Composition workflows | 30 | 105 | unique ids and unique companion sets tested |
| Compositional operations | — | 13,965 | 133 entity primitives x 105 workflows |
| Canonical operations (after dedupe) | — | 13,298 | distinct effective entity sets, tested |
| Bundled skill packs | 5 | 165 (55 tripled) | embedded resources, loader + distinctness tested |
| Training/knowledge corpus | 521 function names | 21,022 records (1,852 existing + 1,464 catalogue + 17,706 collector), embedded in program | JSONL count/kinds/fields tested, runtime search |

## Triple wave: 3,990 -> 13,965 compositional operations

The first wave counted 133 entity primitives x 30 workflows = 3,990
operations. The triple wave adds 75 distinct domain workflows (school,
exam, library, clinic, pharmacy, laboratory, vaccination, wholesale,
retail, warehouse, returns, warranty, shipment, invoice, lending,
banking, budget, tax, payroll, citizen services, licensing, complaint,
court, land, passport, public project, procurement, farm, livestock,
harvest, transport, cargo, hotel, restaurant, salon, tailor, printing,
wedding, tenant, utility, property sales, mortgage, recruitment,
training, performance, meeting, task, project delivery, visitor, office
supply, asset audit, travel, leave and more), for 105 workflows and
133 x 105 = **13,965 operations, 3.5x the previous 3,990** and above
the 11,970 triple target. Every workflow has a unique companion set, a
purpose and a workflow postcondition in
`CompositionCapabilityCatalog.WorkflowDefinitions`; no workflow is a
renamed copy of another.

Two pre-existing workflows were also repaired so every counted
operation can actually build: `project_workflow` and `full_office`
previously overflowed the parser's 8-entity cap for some main
primitives (the auto-added payment companion could not fit), and
composing `gov_employee` before `employee` failed on their shared
sheet name. The parser now renames the earlier entity to its distinct
title in that order too, so the pair builds either way.

### Canonical dedupe and postconditions

Operation ids are not all distinct workbooks: the parser auto-adds core
companions (customer/supplier/product/payment), so e.g.
`customer.register_with_payment` and `payment.register` build the same
entity set. Each operation therefore carries:

- `EffectiveCompose` — the exact entity set the parser will build
  (composed digits plus auto-companions, capped at 8 entities);
- `CanonicalKey` — that set sorted, the canonical workbook identity;
- `CanonicalOperationId` / `IsCanonicalRepresentative` — exactly one
  representative per canonical key, duplicates name it;
- `Purpose` and `Postconditions` — main entity first, one
  `entity:<id> sheet is built` per effective entity, the workflow
  postcondition, and a non-empty staged plan. `Compile()` verifies the
  entity postconditions against the parsed spec before returning.

After dedupe there are **13,298 canonical operations** and 667 named
duplicates, so the canonical count alone is above the 11,970 triple
target. Operations whose effective set cannot fit the parser cap are
excluded from the catalogue and counted in `InfeasibleCount` (currently
0) instead of being counted as capabilities that cannot build. Search
reports both totals: `compositionalOperations=13965;
canonicalOperations=13298; workflows=105`.

### Compile proof

Every one of the 13,965 operations was compiled once out-of-suite
through `DatabaseSpecParser` + `DatabaseCompiler` (all 13,965 produced
a non-empty staged plan and passed the postcondition check; the run
takes about 3.5 minutes, too slow for every CI run). The in-suite
regression coverage compiles every workflow for a representative
primitive, every primitive for `full_business` and for the new
`school_workflow`, a deterministic stride sample across the whole
catalogue, and the employee/gov_employee sheet-collision pair in both
orders.

13,965 compositional operations is >10x the 338 native capability
surface. Each operation id (`<primitive>.<workflow>`) compiles to a
staged plan executed by the existing preview/confirm/live-build/verify
path. Operations are not counted as native COM capabilities.

## Excel corpus

`knowledge/excel-training-corpus.jsonl`: 21,022 records (1,852 existing +
1,464 template catalogue + 17,706 collector), 27,521,792 bytes,
SHA-256 `1e78fb1afa68ade6cfc2957ea6d5920c91c8e97ceb67db9e72e001a7dc95e33d`.
Collector records are ingested idempotently by `tools/ingest_collector_corpus.py`;
`TrainerExercises` builds deterministic exercises in 43 modes (900,894 exercises) (recall, reverse,
hard-negative, host-routing, version-gate, safety, composition) with
curriculum, folds, error weighting, spaced repetition and reward/UCB.
Embedded into OMNIX.Core (`OMNIX.KnowledgeCorpus.jsonl`) and searched at
runtime by `search_office_reference` via `Agent/KnowledgeCorpus.cs`.
Contents: 521 Microsoft-indexed Excel functions (94 worked examples),
178 shortcuts, 30 techniques, 126 formula recipes, 74 Word + 48 PowerPoint
+ 61 Excel techniques, 324 implemented-capability records, 134 composition
primitives, 139 Dari lexicon entries, 165 skill-routing records, 65
template entities, 34 Afghan provinces, 12 Jalali months, 22 file formats,
31 OMNIX tools. Every record has prompt_en/prompt_fa, answer, guidance,
source, expected_skill and expected_tool; ids and prompts are distinct.
Generated deterministically by `tools/generate_skills_knowledge.py` from
curated specs plus the program's own catalogs. No artificial padding.

## Skills

165 bundled packs (5 core + 160 domain/technique packs, each with its own
entities, rules, FORBIDDEN checks, Dari title and fa/en triggers/examples),
embedded in OMNIX.Core and loaded on demand by `load_skill`.

## Monitor

`CompositionCapabilityCatalog.Search/Compile` records structured monitor
events (`capability/composition_catalog_search`,
`capability/composition_compile`) with exact totals, canonical totals,
matches, entities, stages, duration and failure reason. Secrets and
document values are never recorded.

## Sources and licenses

See `docs/OFFICE-DATA-LICENSES.md`. Raw ribbon ids, COM types and enum
values are reference data, never counted as capabilities without an
executor and verifier.
