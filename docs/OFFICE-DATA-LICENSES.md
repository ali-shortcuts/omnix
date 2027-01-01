# Office data sources and licenses

Collected for OMNIX structured knowledge. Only names, identifiers, links and
facts are stored; Microsoft prose is not copied into the product.

| Source | What OMNIX uses | License / terms | URL |
|---|---|---|---|
| OfficeDev/office-fluent-ui-command-identifiers | Ribbon idMso names per app/version | MIT (repo) | https://github.com/OfficeDev/office-fluent-ui-command-identifiers |
| MicrosoftDocs/VBA-Docs | COM object/member names as reference | CC BY 4.0 (repo) | https://github.com/MicrosoftDocs/VBA-Docs |
| Microsoft Support Excel functions by category | 521 function names + official links in `ExcelFunctions.json` | Microsoft site terms; names/links only | https://support.microsoft.com/en-us/excel/excel-functions-by-category |
| Microsoft Support Excel keyboard shortcuts | Shortcut keys/actions in training corpus | Microsoft site terms; facts only | https://support.microsoft.com/en-us/accessibility/excel/keyboard-shortcuts-in-excel |
| OfficeDev/office-js | Requirement-set/version facts | MIT (repo) | https://github.com/OfficeDev/office-js |
| dotnet/Open-XML-SDK | File-format structure reference | MIT (repo) | https://github.com/dotnet/Open-XML-SDK |
| vba-reference (PyPI) | COM type census counts only (Excel 1028, Word 750, PowerPoint 339, Office 510 types) | Check package license before redistributing data; counts cited, data not copied | https://pypi.org/project/vba-reference/ |

## Honest counts

- Native OMNIX Office capabilities: **338** (Excel 163, Word 96, PowerPoint 79).
- Composition primitives: **134** (34 core + 100 expanded domain digits).
- Compositional operations: **13,965** = 133 entity primitives x 105
  workflows (triple wave: 30 -> 105 distinct workflows, 3.5x the previous
  3,990), each compiling through the deterministic spec parser/compiler to
  a staged plan; **13,298 canonical operations** after deduping operation
  ids that build the same effective entity set (667 named duplicates).
  Counted separately from native capabilities; together >10x the native
  338 operation surface.
- Bundled skill packs: **165** (5 core + 160 domain/technique packs).
- Training/knowledge corpus: **21,022 records** in
  `knowledge/excel-training-corpus.jsonl`, embedded in the program and
  searched by `search_office_reference` (521 functions, 126 formula
  recipes, 183 Word/PowerPoint/Excel techniques, 338 capabilities,
  134 primitives, 139 Dari lexicon, 165 skill-routing, 65 template
  entities, provinces/months/formats/tools), about 27.52 MB, SHA-256 in
  `docs/CAPABILITY-10X.md`. Every record sourced with expected
  skill/tool. No padding to reach an artificial size.
- Office universe scale: Excel alone had >1,700 ribbon controls in the
  2007 era; COM census 2,627 types across Excel/Word/PowerPoint/shared
  Office; about 500 worksheet functions (521 names indexed), >700 Power
  Query M functions, >250 DAX functions, 182 AutoShapes, >100 SmartArt
  layouts, 92 Word field codes. Raw ids/types/enums are not counted as
  OMNIX capabilities without an executor and verifier.
