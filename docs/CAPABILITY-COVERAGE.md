# OMNIX Office capability coverage audit

Audit of the `execute_office_capability` registry (`OfficeCapabilityEngine.cs`,
`OfficeCapabilityExtensions.cs`, `OfficeCapabilityMedia.cs`) against the Excel, Word and
PowerPoint object-model surface, plus what this change implemented.

**Counts.** Before this change: **202** capabilities (86 Excel, 65 Word, 51 PowerPoint).
After: **216** (92 Excel, 69 Word, 55 PowerPoint). Counts are registry descriptors only;
the separate bounded read tools, Vision captures, `create_data_table`, `write_to_cell`,
`insert_formula`, `format_range`, `rewrite_selected_text`, `insert_slide`,
`add_speaker_notes` and `build_database` are additional surface, not counted here.

**How to read the tables.** *Covered* = the common professional operations in that area are
reachable. *Partial* = some operations exist; the missing ones are named. *Missing* = no
capability. *Excluded* = deliberately not offered, with the reason. Every capability is a
mutation behind preview → explicit user confirmation → document-scope check; there is no
read-only capability (reads go through the bounded read tools).

**Honest limits that apply everywhere**

- No VBA/macros, no `ExecuteMso`, no shell/registry/arbitrary files, no Trust Center or
  security-setting changes. This is a safety boundary, not a gap to close.
- Capability descriptions are English-only; the descriptor has no fa/en pair, so new
  capabilities follow the existing single-description pattern.
- Excel capabilities have no grouped native undo (Excel exposes no UndoRecord API;
  `Application.OnUndo` needs a macro). Word capabilities now run inside one
  `UndoRecord` custom record and PowerPoint capabilities start a new undo entry, so one
  Ctrl+Z reverses one capability in those hosts. None of this is proven on a real
  Windows/Office machine yet.
- Most pre-existing capabilities do not read back their result; the 14 new ones do
  (postcondition check, partial object removed on failure). Night hardening added
  read-back to the older text writes (`paragraph.write`, `insert_slide`
  title/body, `add_speaker_notes`, `shape.text`, `table.cell_text`, `notes.set`)
  and journal before-snapshots with after-text guards for `paragraph.write`,
  `slide.add`, `notes.clear` (plus stable SlideID/shape-id revert resolution and
  partial-apply journalling). Document-wide Word ops now preview concretely
  (find/replace match count, header/footer current text, accept/reject
  revision list; `read_document_map` lists tracked changes) and journal-
  revert where a faithful snapshot exists: plain-text `text.find_replace`
  (occurrence positions + whole-text hash guard; not with ^ codes, tracked
  changes, fields, >500 matches or >2M chars) and text-only header/footer
  set/first-page (section+story snapshot; not with fields/shapes/tables/
  tracked changes). Review accept/reject has no faithful snapshot (author/
  date/format history is consumed), so Reject stays honestly disabled
  there, as for PowerPoint shape creation (`shape.textbox/add`,
  `table.add`).

## Excel (92)

| Area | Status | Covered | Partial / missing |
|---|---|---|---|
| Workbook | Partial | `workbook.protect_structure`, `workbook.unprotect`, `workbook.calculate_full` | No open/save/save-as/close, no workbook properties, no external-link management (excluded: file-system + link-refresh risk), no defined-name scope beyond workbook |
| Worksheets | Covered | `worksheet.add/rename/move/visibility/tab_color/delete/copy/protect/unprotect/calculate`, `sheet.heading` | No sheet properties (code name, scroll area), no chart sheets |
| Ranges & editing | Covered | `range.clear_contents/clear_formats/clear_all/insert_rows/delete_rows/insert_columns/delete_columns/merge/unmerge/find_replace/remove_duplicates/copy/copy_values/fill_down/fill_right/style`, `hyperlink.add` | Range cap 10,000 cells for most ops; no transpose/paste-special variants beyond values, no text-to-columns, no Flash Fill |
| Layout | Covered | `range.autofit/column_width/row_height/hide_rows/hide_columns`, `outline.group/ungroup_rows/columns` | No indent/alignment/font capability (that is `format_range` tool), no row/column outline levels beyond group/ungroup |
| Tables (ListObjects) | Covered | `table.create/delete/resize/style/totals` | No calculated-column formulas, no table-column insert/delete, no slicers/timelines |
| PivotTables | Partial (new) | `pivot.create` (range or table source; row/column/filter/value fields; sum/count/average/max/min/product; built-in style; grand totals), `pivot.refresh` | No pivot delete (clearing `TableRange2` is unreliable), no field grouping, calculated fields/items, slicers, pivot charts, OLAP/data-model sources (excluded: external connections) |
| Charts | Partial | `chart.create/delete/title/legend/axis_titles/data_labels/type/source` | Types limited to column/bar/line/pie/area/scatter; no series formatting, trendlines, error bars, combo/secondary axis, chart sheets |
| Data validation | Partial | `validation.list/whole_number/decimal/date/clear` | No custom-formula, text-length or time validation; no input/error alert text |
| Conditional formatting | Partial | `conditional.cell_value/formula/clear` | No color scales, data bars, icon sets, top-10/duplicate rules; cell-value supports only greater/less/equal |
| Filters & sort | Partial | `filter.apply/clear`, `sort.range` (single key) | No multi-key sort, no filter by color, no advanced filter |
| Named ranges | Partial | `name.define/delete` | No list/inspect capability (read via document map), no sheet-scoped names, no name manager edits |
| Print / page setup | Covered | `page.orientation/fit/margins/header_footer/center/paper` (new: A3/A4/A5/Letter/Legal/Tabloid + print gridlines/headings), `print_area.set/clear`, `print_titles.rows/columns` | No scaling %, no header/footer sections beyond center, no print preview/print execution (excluded: printer side effects) |
| Protection | Partial | workbook structure + worksheet protect/unprotect (optional password) | No range-level protection, no allow-edit ranges; passwords are passed through, never stored |
| Comments / notes | Partial | `note.add/delete` (legacy notes) | No threaded comments (modern Comments API), no note formatting |
| Pictures / shapes | Partial (new) | `picture.insert` (local file, anchored, sized, alt text), `shape.add/text/format/delete` (new) | No SmartArt, icons, 3D models, freeform, shape grouping, picture cropping/recolor |
| Sparklines | Partial (new) | `sparkline.add` (line/column/win-loss) | No sparkline formatting, markers, axis options, delete |
| Freeze panes / views | Covered | `window.freeze_panes/unfreeze_panes`, `view.gridlines/headings/zoom` | No split panes, no custom views, no window arrangement |
| Data connections / queries | Excluded | — | Power Query, external connections, web queries, OLE DB/ODBC refresh: credential, SSRF and arbitrary-SQL risk; data must arrive through OMNIX's own bounded tools |
| What-if / analysis | Partial | `goal_seek` | No Solver (add-in), no scenarios, no data tables (What-If), no forecast/analysis toolpak |
| Calculation | Partial | `workbook.calculate_full`, `worksheet.calculate` | No calculation-mode change, no iterative-calc settings, no formula auditing (precedents/dependents) |

## Word (69)

| Area | Status | Covered | Partial / missing |
|---|---|---|---|
| Paragraphs & text | Covered | `paragraph.write` (guarded), `text.insert_before/after/find_replace`, `selection.font/paragraph/case/language/shading/border/highlight/clear_formatting`, `paragraph.indent/pagination` | Selection-scoped formatting only; no find-by-format, no character spacing/kerning |
| Styles | Partial (new) | `selection.style`, `style.create` (new paragraph style, refuses overwrite) | No style modify/delete, no character/table/list style creation, no style-set/theme change |
| Sections | Partial | `break.section`, per-section page setup below | No section delete/merge, no section start-type change after creation |
| Headers / footers | Partial | `header.set/footer.set`, `header.first_page/footer.first_page`, `page.first_page_different/odd_even_headers/numbers` | No even-page header/footer text, no header/footer tables or pictures, no link-to-previous control |
| Tables | Covered | `table.insert/add_row/add_column/delete_row/delete_column/autofit/cell_text/cell_shading/cell_alignment/repeat_header/row_height/column_width/merge_cells/split_cell/style` (new) | No table delete, no sort, no formula cells, no borders control |
| Pictures / shapes | Partial (new) | `picture.insert` (new, inline, alt text), `textbox.add` | No floating picture placement/wrap control, no SmartArt, no shape gallery beyond text box |
| Charts | Partial (new) | `chart.insert` (new, native chart + embedded data, column/bar/line/pie/area) | No chart edit after insert, no scatter (needs XY semantics), no linked Excel charts |
| TOC & references | Partial | `toc.insert/update`, `caption.insert`, `footnote.add`, `endnote.add` | No table of figures/authorities, index, bibliography/citations, cross-reference insert (field codes can approximate) |
| Track changes / comments | Covered | `review.track_changes/accept_all/reject_all/accept_selection/reject_selection`, `comment.add/delete_all` | Revision list via `read_document_map` + accept/reject previews; no comment reply/resolve, no compare/combine documents, no revision display options, accept/reject not journal-reversible |
| Mail merge | Missing / excluded | — | No merge-field insert, data-source attach or merge execution. Executing a merge (especially to email/printer) and attaching external data sources stay excluded; merge-field insertion alone is a possible future addition |
| Fields | Partial | `field.insert` (arbitrary field code — the widest existing surface; keep an eye on it), `fields.update` | No field delete/lock/unlink, no form-field (legacy) creation |
| Bookmarks / links | Covered | `bookmark.add/delete`, `hyperlink.add/remove_selection` | No cross-reference to bookmark UI, no internal-link target picker |
| Page setup | Covered | `page.orientation/margins/columns/size/first_page_different/odd_even_headers/numbers` | No paper-source, gutter, line numbering, watermark |
| Lists / numbering | Partial | `selection.bullets/numbering` | No multilevel list definition, no numbering restart/continue control, no list style creation |
| Content controls | Partial | `content_control.add/delete` | No dropdown item lists, no data binding (custom XML excluded) |
| Document lifecycle | Missing / excluded | — | No open/save/close, no templates, no document properties, no protection (restrict editing) yet |

## PowerPoint (55)

| Area | Status | Covered | Partial / missing |
|---|---|---|---|
| Slides / layouts | Covered | `slide.add/delete/duplicate/move/hidden/layout/background/follow_master_background`, `presentation.size`, `section.add` (new) | `slide.add` layouts limited to blank/title/text, mapped onto the neighbouring master's custom layouts (existing layouts via `slide.layout` index); no section rename/delete/reorder, no slide master editing |
| Shapes / text | Covered | `shape.textbox/add/delete/text/position/format/zorder/align/duplicate/rename/rotate/lock_aspect/transparency/line_weight/shadow/visible/flip_*`, `line.add`, `connector.add`, `text.font/paragraph/bullets/autofit/margins` | AutoShapes limited to rectangle/ellipse/rounded/arrow; no freeform, SmartArt, grouping/ungrouping, connector attach-to-shape |
| Pictures | Partial (new) | `picture.insert` (new, local file, alt text) | No cropping, picture styles, background removal, icons, 3D models |
| Charts | Partial (new) | `chart.insert` (new, native chart + embedded data) | No chart edit after insert, no scatter, no linked charts |
| Tables | Covered | `table.add/cell_text/add_row/add_column/delete_row/delete_column/cell_format` | No merge/split cells, no table style/banding control. Journal Reject now snapshots shape state (position/format/font/visibility/flip/hyperlink/cell format), table dimensions+cell texts (add/delete row/column), slide state (layout/background/hidden/size) and created shapes (textbox/shape/table/line/connector/duplicate/picture/chart), each guarded by the expected after-state; `shape.delete` is evidence-only, animation/transition/section/slide-delete/duplicate/move remain non-revertible |
| Animations | Partial | `animation.fade/appear/fly/clear` | No timing/trigger control, no motion paths, emphasis/exit effects, no animation painter |
| Transitions | Partial (new) | `transition.fade/duration/advance`, `transition.set` (new: none/fade/push/wipe/split/blinds/checkerboard/cover/dissolve + duration) | No Morph (needs shape matching), no transition sound, no apply-to-all |
| Notes | Covered | `notes.set/clear` | No notes master, no handout settings |
| Themes / masters | Partial | Master-faithful creation: `insert_slide`/`slide.add` use the neighbouring slide's master custom layout (`Slides.AddSlide`), document map reports design/layout/follow-master per slide, design-system formatting applies only on the default Office theme (themed decks keep master fonts/colours/table style; Persian alignment still applied) | No theme apply, no master/layout editing, no color/font scheme change — high blast radius, needs its own design |
| Sections | Partial (new) | `section.add` (new) | No rename/delete/move section |
| Media | Missing / deferred | — | No audio/video insert. `AddMediaObject2` with the same local-file validation as pictures is feasible but codec/size behaviour needs real-machine testing first |
| Show / export | Excluded | — | No slideshow run, no export to PDF/video/images (file-system side effects), no kiosk/presenter settings |

## Implemented in this change (14)

All in `src/OMNIX.Core/Context/OfficeCapabilityMedia.cs`, registered through
`OfficeCapabilityExtensions.Descriptors()` and dispatched from its `TryApply*` defaults, so
the existing whitelist (`execute_office_capability`), preview/confirmation and
document-scope checks apply unchanged. `DescribePreview` validates arguments **before**
confirmation (picture file exists/size, pivot layout, chart shape) and puts a concrete
description in the preview. Every creation reads its result back and removes its own
partial object on failure. COM intermediates are released with `FinalReleaseComObject`.

| Capability | Notes |
|---|---|
| Excel `picture.insert` | Local file only: image-extension whitelist, absolute path, no URL/UNC/ADS, ≤20 MB, embedded not linked; anchored at a cell, aspect-locked sizing, name uniqueness, alt text |
| Excel `shape.delete` | By name, count read-back |
| Excel `pivot.create` | Range or named-table source (≤200,000 cells), unique non-empty headers required, field names validated against headers, destination cell must be empty, name collision refused, captions de-duplicated, style whitelist, read-back of name + data-field count |
| Excel `pivot.refresh` | Fails loudly if refresh returns false |
| Excel `sparkline.add` | Destination shape validated against source rows/columns |
| Excel `page.paper` | A3/A4/A5/Letter/Legal/Tabloid, optional print gridlines/headings, read-back |
| Word `picture.insert` | Inline at selection, same file validation, alt text |
| Word `chart.insert` | Native chart, embedded data via documented `ChartData.Activate` pattern (brief visible Excel window, workbook always closed), exact source rectangle so no sample data survives, series/title read-back, partial chart deleted on failure |
| Word `style.create` | Paragraph style, refuses to overwrite |
| Word `table.style` | Named style on containing table, read-back |
| PowerPoint `picture.insert` | Same file validation, name uniqueness, alt text |
| PowerPoint `chart.insert` | As Word chart, on a slide |
| PowerPoint `section.add` | Named section at a slide, read-back |
| PowerPoint `transition.set` | 9 transition types + duration, read-back |

Chart argument bounds: 1–24 categories, 1–6 series, values must match categories and be
finite; pie takes exactly one series; scatter excluded. Pivot bounds: ≤12 fields total,
≤5 value fields, functions sum/count/average/max/min/product.

Also: Word/PowerPoint capability execution is now grouped into one native undo step
(`WordHostAdapter.ApplyCapability` UndoRecord, `PowerPointHostAdapter.ApplyCapability`
`StartNewUndoEntry`). Excel has no equivalent API.

## Deferred, and why

- **Pivot delete / grouping / calculated fields / slicers / pivot charts** — delete via
  `TableRange2.Clear()` is unreliable; the rest needs real-machine iteration.
- **PowerPoint audio/video, Word floating pictures, SmartArt, grouping** — feasible, but
  each needs layout/codec verification on real Office before shipping.
- **Themes/masters (PowerPoint), style modify/delete (Word)** — document-wide blast
  radius; wants its own preview design.
- **Mail merge, data connections/Power Query, external links, Solver, export/print
  execution, document open/save** — excluded or deferred for safety (credentials, SSRF,
  printer/file side effects), not merely unimplemented.
- **Modern threaded comments (Excel), comment reply/resolve (Word)** — newer COM surface,
  version-dependent; legacy notes/comments already covered.

## Verification status

- New file type-checks with Roslyn (`csc` from `~/.omnix-tools`, LangVersion 7.3) against
  stub interop assemblies; edited files parse clean. Stubs cannot prove real COM member
  signatures — that needs the Windows CI build with the real PIAs.
- Pure validation logic (`OfficeCapabilityInputValidation`) exercised locally: 21/21
  cases pass (see coordinator test list in the task report).
- **Unproven on Windows:** every COM call in the 14 new capabilities, especially
  `ChartData.Activate`/embedded-workbook close, `AddChart2` signatures, pivot creation
  against real data, sparkline destination rules, and undo grouping. Test on the user's
  machine per `docs/DATABASE-REAL-MACHINE-TEST.md` conventions before claiming support.
