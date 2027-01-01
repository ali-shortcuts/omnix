# OMNIX Office capability coverage audit

Audit of the `execute_office_capability` registry (`OfficeCapabilityEngine.cs`,
`OfficeCapabilityExtensions.cs`, `OfficeCapabilityMedia.cs`) against the Excel, Word and
PowerPoint object-model surface, plus what this change implemented.

**Counts.** Before this change: **202** capabilities (86 Excel, 65 Word, 51 PowerPoint).
After: **216** (92 Excel, 69 Word, 55 PowerPoint); subsequent Excel,
Word (incl. `document.template_letter`/`document.template_minutes`/
`document.template_cv`/`document.template_inquiry`/`document.template_proposal`/`document.template_certificate`/`document.template_contract`), PowerPoint and competitor lanes
(`review.accept_one`/`review.reject_one`) brought the registry to:
**340** (163 Excel, 98 Word, 79 PowerPoint), with 412 localization keys fa+en.
Counts are registry descriptors only;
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
- Older capability descriptions are English-only; the 69 Excel-expansion
  capabilities carry fa/en description pairs (`DescriptionFa`) and bilingual
  previews, and catalog search matches Persian text too.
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

## Excel (163)

| Area | Status | Covered | Partial / missing |
|---|---|---|---|
| Workbook | Partial | `workbook.protect_structure`, `workbook.unprotect`, `workbook.calculate_full`, `workbook.properties`, `calc.mode` | No open/save/save-as/close, no external-link management (excluded: file-system + link-refresh risk) |
| Worksheets | Covered | `worksheet.add/rename/move/visibility/tab_color/delete/copy/protect/unprotect/calculate`, `sheet.heading` | No sheet properties (code name, scroll area), no chart sheets |
| Ranges & editing | Covered | `range.clear_contents/clear_formats/clear_all/insert_rows/delete_rows/insert_columns/delete_columns/merge/unmerge/find_replace/remove_duplicates/copy/copy_values/fill_down/fill_right/fill_up/fill_left/fill_series/style/transpose/text_to_columns/trim_text/change_case/normalize_digits/fill_blanks/delete_blank_rows/subtotal/advanced_filter/locked`, `hyperlink.add/delete` | Range cap 10,000 cells, explicit A1 addresses only (no whole row/column) for the new ops; no Flash Fill |
| Layout | Covered | `range.autofit/column_width/row_height/hide_rows/hide_columns`, `outline.group_rows/ungroup_rows/group_columns/ungroup_columns` | No indent/alignment/font capability (that is `format_range` tool), no row/column outline levels beyond group/ungroup |
| Tables (ListObjects) | Covered | `table.create/delete/resize/style/totals/display/rename/add_column/delete_column/total_function/calculated_column` | No slicers/timelines |
| PivotTables | Partial | `pivot.create`, `pivot.refresh`, `pivot.style`, `pivot.grand_totals`, `pivot.layout` (compact/outline/tabular) | No pivot delete (clearing `TableRange2` is unreliable), no field grouping, calculated fields/items, slicers, pivot charts, OLAP/data-model sources (excluded: external connections) |
| Charts | Partial | `chart.create/delete/title/legend/axis_titles/data_labels/type/source/position/rename/style/trendline/series_format/axis_scale/data_table/gap_overlap` | Types limited to column/bar/line/pie/area/scatter; no error bars, combo/secondary axis, chart sheets |
| Data validation | Covered | `validation.list/batch/whole_number/decimal/date/text_length/time/custom_formula/alert/clear` | Custom formula passes the in-workbook formula validator (no web/external functions) |
| Conditional formatting | Covered | `conditional.cell_value/between/formula/color_scale/data_bar/icon_set/top10/duplicates/clear` | — |
| Filters & sort | Covered | `filter.apply/clear/remove/top_items/custom/by_color`, `sort.range`, `sort.multi` (max four), `range.advanced_filter` | — |
| Named ranges | Partial | `name.define/delete/define_sheet/visible` | No list/inspect capability (read via document map) |
| Print / page setup | Covered | `page.setup/orientation/fit/scale/margins/header_footer/header_footer_sides/center/paper/order`, `print_area.set/clear`, `print_titles.rows/columns/clear` | No print preview/print execution (excluded: printer side effects) |
| Protection | Partial | workbook structure + worksheet protect/unprotect (optional password), `protection.allow_edit/allow_edit_delete`, `range.locked` | Allow-edit ranges carry no password; passwords are passed through, never stored |
| Comments / notes | Partial | `note.add/delete/visible` (legacy notes) | No threaded comments (modern Comments API), no note formatting |
| Pictures / shapes | Partial | `picture.insert` (local file, anchored, sized, alt text), `shape.add/text/format/delete/position/rename/visible/zorder/rotate/duplicate` | No SmartArt, icons, 3D models, freeform, shape grouping, picture cropping/recolor |
| Sparklines | Partial (new) | `sparkline.add` (line/column/win-loss) | No sparkline formatting, markers, axis options, delete |
| Freeze panes / views | Covered | `window.freeze_panes/unfreeze_panes`, `view.gridlines/headings/zoom/split_panes/sheet_view/formulas`, `worksheet.right_to_left`, `outline.show_levels/summary_position` | No custom views, no window arrangement |
| Data connections / queries | Excluded | — | Power Query, external connections, web queries, OLE DB/ODBC refresh: credential, SSRF and arbitrary-SQL risk; data must arrive through OMNIX's own bounded tools |
| What-if / analysis | Partial | `goal_seek` | No Solver (add-in), no scenarios, no data tables (What-If), no forecast/analysis toolpak |
| Calculation | Partial | `workbook.calculate_full`, `worksheet.calculate`, `calc.mode` (manual preview warns formulas go stale) | No iterative-calc settings, no formula auditing (precedents/dependents) |

## Word (98)

| Area | Status | Covered | Partial / missing |
|---|---|---|---|
| Paragraphs & text | Covered | `paragraph.write` (guarded), `text.insert_before`, `text.insert_after`, `text.find_replace`, `selection.font/paragraph/case/language/shading/border/highlight/clear_formatting`, `paragraph.indent/pagination` | Selection-scoped formatting only; no find-by-format, no character spacing/kerning |
| Styles | Partial | `selection.style`, `style.create` (new paragraph style, refuses overwrite), `style.modify` (custom paragraph styles only; built-ins refused, read-back) | No style delete, no character/table/list style creation, no style-set/theme change |
| Sections | Partial | `break.page`, `break.section`, per-section page setup below | No section delete/merge, no section start-type change after creation |
| Headers / footers | Partial | `header.set/footer.set`, `header.first_page/footer.first_page`, `header.even_page/footer.even_page` (journal-reversible text), `page.first_page_different/odd_even_headers/numbers` | No header/footer tables or pictures, no link-to-previous control |
| Tables | Covered | `table.insert/add_row/add_column/delete_row/delete_column/delete/autofit/cell_text/cell_shading/cell_alignment/repeat_header/row_height/column_width/merge_cells/split_cell/style` | No sort, no formula cells, no borders control; `table.delete` is not journal-reversible |
| Pictures / shapes | Partial (new) | `picture.insert` (new, inline, alt text), `textbox.add` | No floating picture placement/wrap control, no SmartArt, no shape gallery beyond text box |
| Charts | Partial (new) | `chart.insert` (new, native chart + embedded data, column/bar/line/pie/area) | No chart edit after insert, no scatter (needs XY semantics), no linked Excel charts |
| TOC & references | Partial | `toc.insert/update`, `caption.insert`, `footnote.add`, `endnote.add` | No table of figures/authorities, index, bibliography/citations, cross-reference insert (field codes can approximate) |
| Track changes / comments | Covered | `review.track_changes/accept_all/reject_all/accept_selection/reject_selection/accept_one/reject_one` (single revision by map index + identity key guard, re-checked at apply; one implementation in the engine, also served by the pane review list), `comment.add/delete_all/delete_one` (guarded) | No comment reply/resolve, no compare/combine documents, no revision display options, accept/reject/comment delete not journal-reversible |
| Mail merge | Missing / excluded | — | No merge-field insert, data-source attach or merge execution. Executing a merge (especially to email/printer) and attaching external data sources stay excluded; merge-field insertion alone is a possible future addition |
| Fields | Partial | `field.insert` (arbitrary field code — the widest existing surface; keep an eye on it), `fields.update` | No field delete/lock/unlink, no form-field (legacy) creation |
| Bookmarks / links | Covered | `bookmark.add/delete`, `hyperlink.add/remove_selection/bookmark` (internal link to an existing bookmark) | No cross-reference insert beyond `field.insert` REF |
| Page setup | Covered | `page.orientation/margins/columns/size/first_page_different/odd_even_headers/numbers` | No paper-source, gutter, line numbering, watermark |
| Lists / numbering | Partial | `selection.bullets/numbering` | No multilevel list definition, no numbering restart/continue control, no list style creation |
| Content controls | Partial | `content_control.add/delete/set_text` (single unambiguous title/tag match, read-back) | No dropdown item lists, no data binding (custom XML excluded) |
| Document lifecycle / templates | Partial | `document.template_letter` (Afghan مکتوب رسمی / English letter, appended, placeholders never invented, journal-reversible), `document.template_minutes` (صورت‌جلسه / English minutes, فیصله‌ها with مسئول+مهلت), `document.template_cv` (خلص سوانح / English CV from the user's real details only, missing name/contact placeholders), `document.template_inquiry` (استعلام/استعلام قیمت with questions/items/reply-by deadline, placeholders never invented), `document.template_proposal` (پیشنهاد منظوری with justification and منظوری مقام block, cost only if user supplied), `document.template_certificate` (تقدیرنامه/تصدیق‌نامه with recipient/title/achievement, serial and achievement never invented), `document.template_contract` (قرارداد/توافق‌نامه with both parties, subject, amount, duration and witnesses, parties/amount/clauses never invented), `document.template_petition` (عریضه with petitioner details and اجراات space, subject and request never invented), `document.template_introduction` (معرفی‌نامه with purpose and validity window, purpose never invented), `document.template_leave` (درخواست رخصتی with type/dates/days/reason/substitute, reason never invented, end never before start), `document.template_invitation` (دعوت‌نامه/بلنلیک with host/guest/event/date/place/RSVP, event never invented), `document.template_notice` (اطلاعیه/اعلان with title/body/audience/effective+expiry dates, title/body never invented), `document.template_resignation` (استعفانامه with employee/reason/last working day/handover, reason never invented), `document.template_job_application` (درخواست وظیفه/عریضه استخدام with position/applicant/education/deadline/attachments, بست never invented), `document.template_commitment` (تعهدنامه with person/commitments/validity/witnesses, commitments never invented, no invented penalty clause), `document.template_receipt` (رسید پول with amount/currency/purpose/payer/receiver, مبلغ به عدد و حروف equal, amount/currency/purpose never invented), `document.template_guarantee` (ضمانت‌نامه with guarantor/person/obligation/validity/witnesses, obligation never invented, no added liability), `selection.direction` (fa RTL/en LTR reading order + proofing + complex-script font), `footnote.delete/endnote.delete` | No open/save/close, no document properties, no protection (restrict editing) yet |

## PowerPoint (79)

| Area | Status | Covered | Partial / missing |
|---|---|---|---|
| Slides / layouts | Covered | `slide.add/delete/duplicate/move/hidden/layout/layout_by_name/background/follow_master_background/follow_master_graphics/footer/slide_number`, `presentation.size`, `section.add/rename/delete` | `slide.add` layouts limited to blank/title/text, mapped onto the neighbouring master's custom layouts (existing layouts via `slide.layout` index or `slide.layout_by_name` exact name in the slide's own master, ambiguous names refused); no section reorder, no slide master editing. Layout-by-name, master graphics, footer, slide-number and notes direction are journal-revertible (slide-state snapshot, after-state guard) |
| Shapes / text | Covered | `shape.textbox/add/delete/text/position/format/zorder/align/duplicate/rename/rotate/lock_aspect/transparency/line_weight/shadow/visible/flip_horizontal/flip_vertical/group/ungroup/alt_text`, `line.add`, `connector.add`, `text.font/paragraph/bullets/autofit/margins/direction` | AutoShapes whitelisted to 24 common types (rectangle/ellipse/line/rounded/arrow/triangle/diamond/pentagon/hexagon/octagon/heart/cloud/sun/moon/chevron/cube/cylinder/donut/parallelogram/trapezoid/cross/left/up/down arrow); no freeform, SmartArt, connector attach-to-shape. Grouping refuses placeholders and duplicates; group/ungroup have no faithful journal snapshot (Reject honestly disabled), alt text and text direction are shape-state revertible. `text.direction` rtl/ltr/auto sets alignment plus TextFrame2 paragraph direction (fa RTL / en LTR, auto from the text script) |
| Pictures | Partial | `picture.insert` (local file, alt text), `picture.crop` (per-edge points, whole-picture crop refused, shape-state revertible) | No picture styles, background removal, icons, 3D models |
| Charts | Partial | `chart.insert` (native chart + embedded data), `chart.title/legend/type/data_labels` edit after insert (shape-state revertible; pie type change refuses multi-series charts) | No scatter, no linked charts, no series formatting/trendlines |
| Tables | Covered | `table.add/cell_text/add_row/add_column/delete_row/delete_column/cell_format/merge_cells/split_cell/banding/row_height/column_width` | Banding flags (horizontal/vertical/first/last row/column), row height and column width are table-state revertible (dimensions, cell texts, sizes and banding flags guarded); merge/split read back merge dimensions but have no faithful snapshot (Reject honestly disabled). Journal Reject snapshots shape state, table state, slide state and created shapes, each guarded by the expected after-state; `shape.delete` is evidence-only, animation/transition/section/slide-delete/duplicate/move remain non-revertible |
| Animations | Partial | `animation.fade/appear/fly/clear`, `animation.set` (whitelist fade/appear/fly/wipe/blinds/checkerboard/split/spin/growShrink/teeter + click/with/after trigger + duration, read back) | No motion paths, exit-effect catalogue, animation painter; not journal-revertible |
| Transitions | Partial | `transition.fade/duration/advance`, `transition.set` (none/fade/push/wipe/split/blinds/checkerboard/cover/dissolve + duration), `transition.apply_all` (same whitelist to every slide, bilingual preview warns it overwrites each slide's transition, every slide read back) | No Morph (needs shape matching), no transition sound; apply-to-all is not journal-revertible |
| Notes | Covered | `notes.set/clear/append/direction` | Append keeps existing notes and is journal-revertible with the exact appended-text guard; direction rtl/ltr/auto is slide-state revertible. No notes master, no handout settings |
| Themes / masters | Partial | Master-faithful creation: `insert_slide`/`slide.add` use the neighbouring slide's master custom layout (`Slides.AddSlide`), document map reports design/layout/follow-master per slide, design-system formatting applies only on the default Office theme (themed decks keep master fonts/colours/table style; Persian alignment still applied); `slide.layout_by_name` and `slide.follow_master_graphics` work inside the slide's own master | No theme apply, no master/layout editing, no color/font scheme change — high blast radius, needs its own design |
| Sections | Partial | `section.add/rename/delete` (delete removes the header only, slides stay; duplicate rename refused; read back) | No move/reorder section; rename/delete not journal-revertible |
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

PowerPoint expansion lane (24 more, `src/OMNIX.Core/Context/OfficeCapabilityPowerPoint.cs`,
pure whitelists/guards in `PowerPointFidelity.cs`): `slide.layout_by_name`,
`slide.follow_master_graphics`, `slide.footer`, `slide.slide_number`,
`section.rename`, `section.delete`, `shape.group`, `shape.ungroup`,
`shape.alt_text`, `picture.crop`, `text.direction`, `table.merge_cells`,
`table.split_cell`, `table.banding`, `table.row_height`,
`table.column_width`, `chart.title`, `chart.legend`, `chart.type`,
`chart.data_labels`, `notes.append`, `notes.direction`,
`transition.apply_all`, `animation.set`, plus the 24-type AutoShape
whitelist for `shape.add`. Every one validates arguments before
confirmation (`DescribePreview`, concrete English + Persian preview text),
re-validates at apply, and reads its result back. Journal: alt text,
crop, text direction and chart edits are shape-state revertible;
banding/row-height/column-width table-state; layout-by-name, master
graphics, footer, slide number and notes direction slide-state;
notes append text-guarded. Group/ungroup, merge/split, section
rename/delete, transition apply-to-all and animation.set have no
faithful snapshot and keep Reject honestly disabled. Localization keys
412 fa+en after the capabilities integration (competitor + UI lanes
added the new UI strings); fa/en behaviour is also in the direction
capabilities and bilingual previews.

Chart argument bounds: 1–24 categories, 1–6 series, values must match categories and be
finite; pie takes exactly one series; scatter excluded. Pivot bounds: ≤12 fields total,
≤5 value fields, functions sum/count/average/max/min/product.

Also: Word/PowerPoint capability execution is now grouped into one native undo step
(`WordHostAdapter.ApplyCapability` UndoRecord, `PowerPointHostAdapter.ApplyCapability`
`StartNewUndoEntry`). Excel has no equivalent API.

## Implemented in the Excel expansion lane (69)

Catalog, pure argument validation, bilingual (fa/en) descriptions and
previews, and deterministic transforms live in
`src/OMNIX.Core/Context/ExcelCapabilityPlan.cs` (no COM, unit-tested);
the object-model executor is `OfficeCapabilityExcel.cs`, dispatched
Engine → Extensions → Excel → Media behind the same whitelist,
preview/confirmation and document-scope checks. Validation runs before
confirmation and again at Apply, so the approved preview and the executed
arguments cannot diverge. Every operation reads its result back and fails
loudly (transforms verify idempotence, sort verifies first-key order,
series verifies against the pure mirror, counts/styles/flags are compared).
Address-based writes keep the journal before-snapshot; destination-writing
capabilities (copy, transpose) now snapshot the destination range that will
be overwritten. Destructive/overwriting/hiding members of the catalog are
flagged `HighRisk` in the plan and mirrored into Edit-mode confirmation
(a test keeps the two in sync). Bounds: explicit A1 addresses only (no
sheet qualifier, defined name or whole row/column), ≤10,000 cells, colour
and enum whitelists, custom/calculated-column formulas through the
in-workbook formula validator. No VBA, shell, external links/connections
or arbitrary files. Real-Office behaviour of the new COM calls is UNPROVEN
until tested on Windows/Office.

## Word lane (12, v0.2) + competitor review (2)

`document.template_letter`, `document.template_minutes`, `document.template_cv`, `document.template_inquiry`, `document.template_proposal`, `selection.direction`,
`comment.delete_one`, `table.delete`,
`style.modify`, `header.even_page`, `footer.even_page`, `hyperlink.bookmark`,
`footnote.delete`, `endnote.delete`, `content_control.set_text` — in
`OfficeCapabilityWordLane.cs` with pure validation/planning in `Tools/WordLane.cs`.
`review.accept_one` / `review.reject_one` are registered once in
`OfficeCapabilityEngine.cs` (competitor lane) with the read_document_map
identity-key guard and the pane review list; the Word lane does not
duplicate them.
Same whitelist → concrete preview (live counts/current text, placeholders listed)
→ confirmation → apply with guards re-checked → read-back. Journal Reject only
where a faithful snapshot exists (templates, even-page header/footer text);
accept/reject/comment/table/footnote deletes state plainly in the preview that
they cannot be journal-reverted. Dari templates are RTL with right alignment and
fa-IR proofing; English templates/direction are LTR/en-US. COM behaviour is
unproven until real Windows/Office testing.

## Deferred, and why

- **Pivot delete / grouping / calculated fields / slicers / pivot charts** — delete via
  `TableRange2.Clear()` is unreliable; the rest needs real-machine iteration.
- **PowerPoint audio/video, Word floating pictures, SmartArt** — feasible, but
  each needs layout/codec verification on real Office before shipping. (Grouping/ungrouping shipped in the expansion lane.)
- **Themes/masters (PowerPoint), style modify/delete (Word)** — document-wide blast
  radius; wants its own preview design.
- **Mail merge, data connections/Power Query, external links, Solver, export/print
  execution, document open/save** — excluded or deferred for safety (credentials, SSRF,
  printer/file side effects), not merely unimplemented.
- **Modern threaded comments (Excel), comment reply/resolve (Word)** — newer COM surface,
  version-dependent; legacy notes/comments already covered.

## Registry guard and preview/confirm/read-back classes

`tests/OMNIX.DatabaseTests/LaneCoverageTests.cs` pins this audit so it cannot
silently drift: registry counts (340 = 163/98/79), no duplicate descriptor or
dispatch case, registry == dispatch per host (no advertised-unimplemented and
no implemented-unregistered capability; the one non-dotted id is Excel
`goal_seek`), Prepare **and** Apply fail closed on unregistered ids in every
host, adapters list/route only their own host, every capability is mentioned
in this doc, and no doc advertises an unregistered capability.

- **Preview class.** Every capability previews before confirmation (Plan mode)
  with its exact arguments (`PreviewDetail`, secrets redacted). Bespoke
  pre-confirmation validation/detail additionally applies to the
  string-carrying and refresh capabilities (`SafetyPreviewDetail`:
  `hyperlink.add`, `field.insert`, `validation.list`, `conditional.formula`,
  `range.find_replace`, `text.find_replace`, `page.header_footer`,
  `fields.update`, `toc.update`, `pivot.refresh`, `workbook.calculate_full`,
  `worksheet.calculate`), to the 14 media capabilities
  (`OfficeCapabilityMedia.DescribePreview`), and to Word document-wide writes
  (find/replace match count, header/footer current text, accept/reject
  revision list, `paragraph.write` guard).
- **Confirm class.** `execute_office_capability` is a write tool: blocked in
  Ask, confirmed in Plan, and in Edit the high-risk subset still confirms —
  150 of 340 host entries (keys 412 fa+en), including every
  delete/protect/clear/remove/reject capability. The other 190 are routine
  in Edit only.
- **Read-back class.** 21 host entries verify their own result and fail
  loudly instead of claiming success: the 14 media capabilities plus Excel
  `sheet.heading`, `page.setup` (per-property PageSetup guard), Word `paragraph.write` and `table.cell_text`, and
  PowerPoint `shape.text`, `table.cell_text`, `notes.set`. The remaining
  319 have no in-Apply read-back; success means the COM call did not throw,
  and the model is instructed to read the affected area back afterwards.
  This is a known honesty limit, not proof of effect on real Office.

## Office map and governed exact-tab access

`src/OMNIX.Core/Context/OfficeRibbonMap.cs` maps every core tab, group and
principal control of the three hosts (165 entries: 59 Excel, 55 Word,
51 PowerPoint; see `docs/OFFICE-MAP.md`, generated from the registry) with
the properties/options each control sets and its wiring. All 340
capabilities (163/98/79) are wired to a mapped control — no map entry is an
extra power, and controls without wiring stay labelled not-implemented or
excluded. In tool-calling, `list_office_capabilities` now prints each
capability's exact Ribbon location and matches tab/group/control names, and
the read/navigation tool `show_office_tool` activates the exact native tab
(real ActivateTabMso through the host adapter, map-whitelisted tab ids only)
and returns the wired execution path. The Ribbon button itself is never
ExecuteMso-clicked or simulated; execution remains the catalogued capability
or whitelisted tool behind preview/confirmation, and Ask mode blocks
`show_office_tool` like every tool. Capability reveal now activates the
wired control's exact tab from the map instead of a prefix guess. Backstage
and contextual tabs cannot be activated directly and the tool says so.
Tab activation is unproven on real Windows/Office until Ali's machine test.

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
