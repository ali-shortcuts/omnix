# OMNIX Office map — tabs, groups, controls, properties, wiring

Generated from `src/OMNIX.Core/Context/OfficeRibbonMap.cs` (the registry the model
queries through `show_office_tool` and `list_office_capabilities`); regenerate the
tables from that file when entries change, do not hand-edit rows.

## What this is, and what it is not

- **Full map, honest wiring.** Every core tab of Excel, Word and PowerPoint, its
  groups and principal controls, the properties/options each control sets, and
  exactly how OMNIX is wired to it. All **338** catalogued capabilities
  (**163** Excel, **96** Word, **79** PowerPoint) are wired to a mapped control;
  controls without wiring are labelled `not-implemented` or `excluded`.
  No larger number is claimed anywhere: map entries are locations, not extra powers.
- **Governed exact-tab access.** `show_office_tool {tab, control}` (or an exact
  control/capability/tab query) activates that exact native tab in the real Office
  window via `IRibbonUI.ActivateTabMso` and returns the control's properties,
  status and wired execution path. The model then runs the wired
  `execute_office_capability` / whitelisted tool — that Object Model operation is
  the real execution. The Ribbon button is **never** `ExecuteMso`-clicked and no
  click is simulated or claimed (`controlClicked=false` in the tool result).
  (`ExecuteMso` takes no parameters, fails on many galleries and often just opens
  a dialog — another reason it is not the execution path.)
- **Modes.** Ask blocks every tool including this one (Q&A only, no access). Plan
  previews/confirms every write; Full access applies routine writes directly and
  still confirms high-risk/settings/destructive writes. Tab activation itself is
  navigation only and mutates nothing.
- **Excluded stays excluded.** Trust Center/security settings, VBA/macros,
  arbitrary `ExecuteMso`, shell/registry, arbitrary files, external data
  connections, mail-merge execution, print/export execution and document
  open/save/close have no execution path, by design.
- **Presence varies.** Tab/control names follow the English desktop Office UI.
  Contextual tabs appear only when their object is selected; Draw/Developer/Help/
  Recording/Automate visibility depends on the user's Office options, channel and
  licence; Backstage (File) and contextual tabs cannot be activated directly —
  the tool says so instead of pretending. `idMso` values are locale-independent;
  labels are not.
- **Unproven on real Office.** Tab activation and every COM call still need
  real Windows/Office proof (Ali's Excel first); code tests pin the map, the
  wiring and the governance, not COM behaviour.

## Sources, datasets and versions (research 2026-12-22)

- **Ribbon identity:** Microsoft's Fluent UI control-identifier spreadsheets
  (`excelcontrols.xlsx` / `wordcontrols.xlsx` / `powerpointcontrols.xlsx` in
  `OfficeDev/office-fluent-ui-command-identifiers`, MIT) are the `idMso` authority,
  but the repo froze **18 Mar 2024** (Microsoft 365 Current Channel v2402), so
  later Microsoft 365 / Copilot-era controls appear in no official list. This map
  therefore claims completeness only for the named tabs/groups/controls below,
  not for every control Microsoft has since shipped.
- **Object model:** the COM/VBA model (Excel/Word/PowerPoint/Office 16.0 type
  libraries, VBA-Docs reference) is the deepest automation surface and the one
  OMNIX executes through; Office.js is far shallower and cannot execute `idMso`
  commands at all. **No official ribbon-to-object-model crosswalk exists** — the
  wiring column is OMNIX's own curated join, pinned by tests against the registry.
- **Versions:** supported floor is **Microsoft 365 + Office 2024/LTSC 2024**
  (support to 9 Oct 2029). Office 2016/2019 support ended 14 Oct 2025 and
  2021/LTSC 2021 on 13 Oct 2026 — the map degrades gracefully there, it does not
  promise them. **“Office 2027” was not announced** as of Dec 2026 (only a future
  on-premises release beyond 2024 is committed); nothing here is coded against it.
  2016/2019/2021/2024/Microsoft 365 all report `Application.Version` 16.0, so
  presence is feature-checked at runtime, never version-guessed. 2010/2013 are
  COM/VBA-only legacy and out of scope.

## Patterns from comparable projects (adopted / deliberately rejected)

Searched 2026-12-22 (GitHub Office agent/MCP projects, Microsoft Learn,
RibbonX tooling). Successful patterns OMNIX follows: **workflow tools over
raw primitives** (one governed capability per intent, not 15 chained calls);
**discover-then-act** (map/catalogue search before execution, structure
snapshots instead of guessing); **live COM editing of the open document**
(undoable, visible target reveal) rather than file-only OOXML editing;
**skills/playbooks** loaded before gated builds; **diff/journal rollback**
instead of silent overwrite. Deliberately rejected, even though several
projects ship them: arbitrary `runScript`/`execute_officejs` escape
hatches, macro record/replay, and `ExecuteMso` click simulation — each
would break the preview/confirmation boundary. Context-menu membership is
also not reliably listed in Microsoft's identifier spreadsheets, so this
map does not claim context-menu coverage.

Sources: OfficeDev/office-fluent-ui-command-identifiers (official idMso
datasets); Microsoft Learn IRibbonUI/ActivateTabMso and Fluent Ribbon
developer articles; fernandreu/office-ribbonx-editor; straygizmo/
OfficeCLI-Agent (VSTO + COM live editing + skills); dsbissett/
office-addin-mcp (workflow tools, discover cache); benjaminfrombe/
office-live-mcp (typed tools + escape hatch, rejected here);
genspark-ai/genoffice (tracked-change diffs/rollback, file-level).

## Counts (computed from the registry)

| Host | Tabs mapped | Control entries | implemented | partial | not-implemented | excluded | Capabilities wired |
|---|---:|---:|---:|---:|---:|---:|---:|
| Excel | 17 | 59 | 12 | 33 | 5 | 9 | 163 |
| Word | 16 | 55 | 7 | 22 | 19 | 7 | 88 |
| PowerPoint | 18 | 51 | 3 | 24 | 16 | 8 | 79 |

`partial` = a wired path exists but is narrower than the native control (the note
names the missing part). `implemented` = the mapped control's common professional
operations are wired. Neither word means proven on a real Office machine.

## Excel

| Tab | Group | Control | Properties / options | Wiring | Status | Note |
|---|---|---|---|---|---|---|
| File | Info | Protect Workbook | password, structure/windows protection | workbook.protect_structure,workbook.unprotect | partial | Backstage is not activatable; only structure protect/unprotect is wired, passwords pass through and are never stored |
| File | Info | Properties | title/author/company document properties | workbook.properties | partial | Backstage not activatable |
| File | Open / Save / Save As / Close | Open, Save, Save As, Close | file path, format | — | excluded | no open/save/close: file-system side effects stay outside OMNIX |
| File | Print | Print / Print Preview | printer, copies, pages | — | excluded | printer side effects excluded; page setup itself is wired on Page Layout |
| File | Options | Excel Options (Trust Center, Add-ins, Customize Ribbon) | security, add-ins, ribbon customization | — | excluded | Trust Center/security settings are a safety boundary, never changed |
| Home (`TabHome`) | Clipboard | Paste | paste values/formulas/formats | range.copy,range.copy_values | partial | bounded in-workbook copy only; no system-clipboard paste |
| Home (`TabHome`) | Clipboard | Cut / Copy / Format Painter | source range | range.copy | partial | Copy is wired as bounded range copy; Cut and Format Painter are not |
| Home (`TabHome`) | Font | Font name / size / Bold / Italic / Underline / borders / fill / font color | fontName,fontSize,bold,italic,underline,fontColor,fillColor,border | format_range (tool) | implemented |  |
| Home (`TabHome`) | Alignment | Align / Wrap Text / Merge & Center | horizontal/vertical alignment, wrapText, merge | range.merge,range.unmerge | partial | alignment/wrap via format_range tool; merge via capability |
| Home (`TabHome`) | Number | Number format | numberFormat (e.g. #,##0, currency, date) | format_range (tool) | implemented |  |
| Home (`TabHome`) | Styles | Conditional Formatting | cell-value/between/formula/color-scale/data-bar/icon-set/top-10/duplicate rules | conditional.cell_value,conditional.between,conditional.formula,conditional.color_scale,conditional.data_bar,conditional.icon_set,conditional.top10,conditional.duplicates,conditional.clear | implemented |  |
| Home (`TabHome`) | Styles | Format as Table / Cell Styles | table style, cell style name | table.create,table.style,range.style | implemented |  |
| Home (`TabHome`) | Cells | Insert / Delete rows & columns | insert/delete entire rows/columns at address | range.insert_rows,range.delete_rows,range.insert_columns,range.delete_columns | implemented |  |
| Home (`TabHome`) | Cells | Format (row height, column width, hide, sheet tab color, rename/move/copy/delete sheet) | row_height,column_width,hide rows/columns,tab color,sheet visibility | range.row_height,range.column_width,range.hide_rows,range.hide_columns,range.autofit,worksheet.tab_color,worksheet.rename,worksheet.move,worksheet.copy,worksheet.delete,worksheet.visibility,worksheet.add | implemented |  |
| Home (`TabHome`) | Editing | AutoSum / Fill / Clear / Sort & Filter / Find & Select | fill down/right/up/left/series, clear contents/formats/all, find/replace | range.fill_down,range.fill_right,range.fill_up,range.fill_left,range.fill_series,range.clear_contents,range.clear_formats,range.clear_all,range.find_replace | partial | AutoSum is insert_formula with =SUM(...); Find is search_document (bounded, literal) |
| Insert (`TabInsert`) | Tables | PivotTable | source range/table, destination, row/column/value/filter fields, aggregation | pivot.create,pivot.refresh,pivot.style,pivot.grand_totals,pivot.layout | partial | no pivot delete/grouping/calculated fields/slicers/OLAP |
| Insert (`TabInsert`) | Tables | Table | range, name, style, totals row | table.create,table.resize,table.style,table.totals,table.rename,table.display,table.add_column,table.delete_column,table.total_function,table.calculated_column,table.delete | implemented | create_data_table also builds a new styled sheet/table |
| Insert (`TabInsert`) | Illustrations | Pictures | local image file, anchor cell, size, alt text | picture.insert | partial | local file only (extension/size checked, embedded not linked); no online pictures/icons/3D/SmartArt |
| Insert (`TabInsert`) | Illustrations | Shapes | shape type, position, size, text, fill/line | shape.add,shape.text,shape.format,shape.delete,shape.position,shape.rename,shape.visible,shape.zorder,shape.rotate,shape.duplicate | partial | whitelisted shape types; no freeform/grouping |
| Insert (`TabInsert`) | Charts | Insert Chart (column/bar/line/pie/area/scatter) | source range, type, title, legend, axis titles/scales, data labels/table, trendline, series format, gap/overlap | chart.create,chart.delete,chart.title,chart.legend,chart.axis_titles,chart.data_labels,chart.type,chart.source,chart.position,chart.rename,chart.style,chart.trendline,chart.series_format,chart.axis_scale,chart.data_table,chart.gap_overlap | partial | no combo/secondary-axis/error-bars/chart sheets |
| Insert (`TabInsert`) | Sparklines | Line / Column / Win-Loss sparklines | source range, destination, type | sparkline.add | partial | no sparkline formatting/markers/delete |
| Insert (`TabInsert`) | Links | Link | url (https/http/mailto/#anchor), display text | hyperlink.add,hyperlink.delete | implemented |  |
| Insert (`TabInsert`) | Comments | Comment / Note | cell note text, visibility | note.add,note.delete,note.visible | partial | legacy notes only; modern threaded comments not wired |
| Insert (`TabInsert`) | Text | Text Box / Header & Footer / WordArt / Symbols | text box, header/footer text | shape.add,shape.text,page.header_footer,page.header_footer_sides | partial | no WordArt/symbol gallery |
| Draw | Tools | Draw / Ink to Shape / Ink to Math | pen, ink strokes | — | not-implemented | Draw tab visibility depends on Office options/touch; ink is not wired |
| Page Layout (`TabPageLayoutExcel`) | Page Setup | Margins / Orientation / Size / Print Area / Breaks / Background / Print Titles | margins, orientation, paper, fit/scale, print area/titles, page order, centering | page.setup,page.margins,page.orientation,page.paper,page.fit,page.scale,page.center,page.order,print_area.set,print_area.clear,print_titles.rows,print_titles.columns,print_titles.clear | partial | no manual page breaks/background picture |
| Page Layout (`TabPageLayoutExcel`) | Scale to Fit | Width / Height / Scale | pagesWide,pagesTall,scale percent | page.fit,page.scale | implemented |  |
| Page Layout (`TabPageLayoutExcel`) | Sheet Options | Gridlines / Headings (view & print) | visible true/false | view.gridlines,view.headings,page.paper | partial | print gridlines/headings ride on page.paper options |
| Page Layout (`TabPageLayoutExcel`) | Arrange | Bring Forward / Send Backward / Selection Pane / Align / Rotate | z-order, position, rotation, visibility | shape.zorder,shape.position,shape.rotate,shape.visible | partial | no selection pane/align-to-objects |
| Page Layout (`TabPageLayoutExcel`) | Themes | Themes / Colors / Fonts / Effects | theme, color/font scheme | — | not-implemented | document-wide blast radius; needs its own preview design |
| Formulas (`TabFormulas`) | Function Library | Insert Function / AutoSum / Financial / Logical / Text / Date & Time / Lookup / Math / More Functions | formula text in one cell | insert_formula (tool) | partial | function names are reference (search_office_reference); availability depends on installed Excel version |
| Formulas (`TabFormulas`) | Defined Names | Name Manager / Define Name / Use in Formula / Create from Selection | name, sheet, address, visibility | name.define,name.define_sheet,name.delete,name.visible | partial | no name list/inspect capability; read via read_document_map |
| Formulas (`TabFormulas`) | Formula Auditing | Trace Precedents/Dependents / Show Formulas / Error Checking / Evaluate Formula | formula display on/off | view.formulas | partial | only Show Formulas is wired; tracing/evaluate are not |
| Formulas (`TabFormulas`) | Calculation | Calculation Options / Calculate Now / Calculate Sheet | calc mode auto/manual, full recalculation | calc.mode,workbook.calculate_full,worksheet.calculate | partial | manual mode preview warns formulas go stale; no iterative-calc settings |
| Data (`TabData`) | Get & Transform Data | Get Data / From Table/Range / Queries & Connections | Power Query, external connections | — | excluded | external connections/credentials/SSRF risk; data arrives through bounded OMNIX tools |
| Data (`TabData`) | Sort & Filter | Sort / Filter / Clear / Reapply / Advanced | sort keys+order+header, filter field+criteria, top/custom/by-color, advanced filter | sort.range,sort.multi,filter.apply,filter.clear,filter.remove,filter.top_items,filter.custom,filter.by_color,range.advanced_filter | implemented |  |
| Data (`TabData`) | Data Tools | Text to Columns / Flash Fill / Remove Duplicates / Data Validation / Consolidate / What-If Analysis | delimiters, duplicate columns, validation type+alert, goal seek | range.text_to_columns,range.remove_duplicates,validation.list,validation.batch,validation.whole_number,validation.decimal,validation.date,validation.text_length,validation.time,validation.custom_formula,validation.alert,validation.clear,goal_seek | partial | no Flash Fill/Consolidate/Solver/scenarios/data tables |
| Data (`TabData`) | Forecast | What-If Analysis (Goal Seek) | formulaCell, goal, changingCell | goal_seek | partial | Goal Seek only |
| Data (`TabData`) | Outline | Group / Ungroup / Subtotal / Show/Hide Detail | group rows/columns, outline levels, summary position, subtotal function | outline.group_rows,outline.ungroup_rows,outline.group_columns,outline.ungroup_columns,outline.show_levels,outline.summary_position,range.subtotal | implemented |  |
| Review (`TabReview`) | Proofing | Spelling / Thesaurus / Workbook Statistics | proofing language | — | not-implemented | no spell-check capability |
| Review (`TabReview`) | Comments | New/Edit/Delete Comment, Show Comments | note text, visibility | note.add,note.delete,note.visible | partial | legacy notes only |
| Review (`TabReview`) | Protect | Protect Sheet / Protect Workbook / Allow Edit Ranges / Unshare | password (pass-through), locked cells, allow-edit ranges | worksheet.protect,worksheet.unprotect,workbook.protect_structure,workbook.unprotect,protection.allow_edit,protection.allow_edit_delete,range.locked | partial | allow-edit ranges carry no password |
| View (`TabView`) | Workbook Views | Normal / Page Break Preview / Page Layout / Custom Views | sheet view mode | view.sheet_view | partial | no custom views |
| View (`TabView`) | Show | Gridlines / Headings / Formula Bar | visible true/false | view.gridlines,view.headings | partial | formula bar toggle not wired |
| View (`TabView`) | Zoom | Zoom / 100% / Zoom to Selection | percent 10..400 | view.zoom | partial | zoom-to-selection not wired |
| View (`TabView`) | Window | Freeze Panes / Split / Hide / Arrange All / New Window | freeze cell, split panes | window.freeze_panes,window.unfreeze_panes,view.split_panes | partial | no window arrangement/new window |
| View (`TabView`) | Macros | Macros / Record Macro | VBA | — | excluded | macro/VBA execution is a safety boundary |
| Developer | Code | Visual Basic / Macros / Add-ins | VBA, add-ins | — | excluded | Developer tab is off by default; VBA/add-in control excluded |
| Help | Help | Help / Contact Support | help topics | — | not-implemented | reference search is search_office_reference, not Office Help |
| Table Design (contextual) | Table Style Options | Header/Total Row, Banded Rows/Columns, First/Last Column | totals, display flags, style | table.totals,table.display,table.style | partial | contextual: appears when a table is selected; not directly activatable |
| Chart Design (contextual) | Chart Layouts / Styles / Data / Type | Quick Layout, Change Colors, Select Data, Change Chart Type, Move Chart | type, source, style, legend, labels | chart.type,chart.source,chart.style,chart.legend,chart.data_labels,chart.position | partial | contextual; no move-to-chart-sheet |
| PivotTable Analyze (contextual) | Data / Actions | Refresh, Change Data Source, Clear, Select, Move PivotTable | refresh only | pivot.refresh | partial | contextual; source change/clear/move not wired |
| Picture Format (contextual) | Adjust / Size | Corrections, Color, Crop, Alt Text, Size | insert size + alt text at insert time | picture.insert | partial | contextual; no crop/recolor after insert |
| Shape Format (contextual) | Shape Styles / Arrange / Size | Shape Fill/Outline/Effects, Arrange, Size | fill/line/font, position, rotation, z-order | shape.format,shape.position,shape.rotate,shape.zorder,shape.duplicate | partial | contextual; no effects gallery |
| Automate | Office Scripts | Record Actions / All Scripts / Script Editor | Office Scripts (TypeScript), Power Automate flows | — | excluded | Microsoft 365-only tab; script/flow execution is outside the governed catalog |
| Insert (`TabInsert`) | Add-ins / Tours | Get Add-ins / My Add-ins / 3D Map | add-in install, 3D map tour | — | excluded | add-in installation and external content excluded |
| Data (`TabData`) | Data Types | Stocks / Geography / Wolfram data types | linked entity data types | — | excluded | external linked-data service, Microsoft 365 only |
| Review (`TabReview`) | Accessibility / Insights / Language | Check Accessibility / Insights / Translate | accessibility check, cloud insights, translation | — | not-implemented | cloud/analysis panes not wired |
| Home (`TabHome`) | Editing | Text transforms (trim, case, digit normalization, fill blanks, delete blank rows, transpose, copy values) | bounded range transforms | range.trim_text,range.change_case,range.normalize_digits,range.fill_blanks,range.delete_blank_rows,range.transpose,range.copy_values,sheet.heading,worksheet.right_to_left | implemented | OMNIX Object Model operations; no single native button |

## Word

| Tab | Group | Control | Properties / options | Wiring | Status | Note |
|---|---|---|---|---|---|---|
| File | Info | Protect Document / Properties | restrict editing, document properties | — | not-implemented | Backstage not activatable; Word protection/properties not wired yet |
| File | Open / Save / Save As / Close / Print | Open, Save, Save As, Close, Print | file path, printer | — | excluded | file-system/printer side effects excluded |
| File | Options | Word Options (Trust Center, Customize Ribbon) | security, ribbon customization | — | excluded | Trust Center/security settings never changed |
| Home (`TabHome`) | Clipboard | Paste / Cut / Copy / Format Painter | clipboard content | — | not-implemented | no system-clipboard access; text writes go through paragraph.write/text.insert_before/text.insert_after |
| Home (`TabHome`) | Font | Font name / size / Bold / Italic / Underline / Strikethrough / Sub-Superscript / Clear Formatting / Highlight / Font Color | name,size,bold,italic,underline,color,highlight,case,language,shading,border | selection.font,selection.case,selection.language,selection.shading,selection.border,selection.highlight,selection.clear_formatting | partial | selection-scoped; no character spacing/kerning |
| Home (`TabHome`) | Paragraph | Bullets / Numbering / Multilevel List / Decrease-Increase Indent / Sort / Alignment / Line Spacing / Shading / Borders | bullets,numbering,alignment,spacing,indent,pagination,reading direction | selection.bullets,selection.numbering,selection.paragraph,paragraph.indent,paragraph.pagination,selection.direction | partial | no multilevel list definition, numbering restart, or sort |
| Home (`TabHome`) | Styles | Style gallery / Create a Style | apply style, create/modify custom paragraph style | selection.style,style.create,style.modify | partial | built-in style modify and style delete refused/not wired |
| Home (`TabHome`) | Editing | Find / Replace / Select | find,replace,matchCase,wholeWord | text.find_replace | partial | plain text only, wildcards off; Find is search_document (bounded) |
| Home (`TabHome`) | Editing | Write / insert text at selection or paragraph | paragraph,text,expectedBefore,role,rtl | paragraph.write,text.insert_before,text.insert_after | implemented | guarded exact-paragraph write with expectedBefore; rewrite_selected_text tool replaces the exact selection |
| Insert (`TabInsert`) | Pages | Cover Page / Blank Page / Page Break | page/section break type | break.page,break.section | partial | no cover-page gallery |
| Insert (`TabInsert`) | Tables | Table (insert, draw, convert, Excel spreadsheet, Quick Tables) | rows,columns,cell text/shading/alignment,merge/split,style,repeat header,row height,column width | table.insert,table.add_row,table.add_column,table.delete_row,table.delete_column,table.delete,table.autofit,table.cell_text,table.cell_shading,table.cell_alignment,table.repeat_header,table.row_height,table.column_width,table.merge_cells,table.split_cell,table.style | partial | no draw/convert/linked Excel table, table sort/formula/borders control |
| Insert (`TabInsert`) | Illustrations | Pictures / Shapes / Icons / 3D Models / SmartArt / Chart / Screenshot | local picture file + alt text, text box, native chart with embedded data | picture.insert,textbox.add,chart.insert | partial | inline picture only; no icons/3D/SmartArt/screenshot/floating wrap control |
| Insert (`TabInsert`) | Media | Online Video | video embed | — | excluded | external media/embed not wired |
| Insert (`TabInsert`) | Links | Link / Bookmark / Cross-reference | url, bookmark name, internal link | hyperlink.add,hyperlink.remove_selection,hyperlink.bookmark,bookmark.add,bookmark.delete | partial | cross-reference only via field.insert REF |
| Insert (`TabInsert`) | Comments | Comment | comment text on selection | comment.add,comment.delete_one,comment.delete_all | partial | no reply/resolve |
| Insert (`TabInsert`) | Header & Footer | Header / Footer / Page Number | header/footer text, first/even page, page numbers | header.set,footer.set,header.first_page,footer.first_page,header.even_page,footer.even_page,page.numbers,page.first_page_different,page.odd_even_headers | partial | text-only; no header tables/pictures/link-to-previous |
| Insert (`TabInsert`) | Text | Text Box / Quick Parts / WordArt / Drop Cap / Signature Line / Date & Time / Object | text box, field code (PAGE/DATE/SEQ/REF...) | textbox.add,field.insert,fields.update | partial | field.insert is document-local only; no external-file/macro fields, no OLE object |
| Insert (`TabInsert`) | Symbols | Equation / Symbol | equation/symbol insert | — | not-implemented |  |
| Insert (`TabInsert`) | Content Controls (Developer group) | Rich Text / Plain Text / Picture / Combo Box / Drop-Down / Date Picker / Check Box | type,title,tag,text | content_control.add,content_control.delete,content_control.set_text | partial | no dropdown item lists or XML data binding |
| Draw | Tools | Draw / Ink to Shape / Ink to Math | pen, ink | — | not-implemented | Draw tab visibility depends on Office options |
| Design | Document Formatting | Themes / Style Set / Colors / Fonts / Paragraph Spacing / Effects / Set as Default | theme, style set | — | not-implemented | document-wide blast radius; needs its own preview design |
| Design | Page Background | Watermark / Page Color / Page Borders | watermark, page color/border | — | not-implemented |  |
| Layout (`TabPageLayoutWord`) | Page Setup | Margins / Orientation / Size / Columns / Breaks / Line Numbers / Hyphenation | margins,orientation,page size,columns,section breaks | page.margins,page.orientation,page.size,page.columns,break.section | partial | no gutter/paper source/line numbering/hyphenation |
| Layout (`TabPageLayoutWord`) | Paragraph | Indent Left/Right, Spacing Before/After | left,right,firstLine,spaceBefore,spaceAfter,lineSpacing | paragraph.indent,selection.paragraph,paragraph.pagination | implemented |  |
| Layout (`TabPageLayoutWord`) | Arrange | Position / Wrap Text / Bring Forward / Send Backward / Selection Pane / Align / Group / Rotate | floating object arrange | — | not-implemented | floating placement/wrap not wired |
| References (`TabReferences`) | Table of Contents | Table of Contents / Update Table | levels 1..9 | toc.insert,toc.update | implemented |  |
| References (`TabReferences`) | Footnotes | Insert Footnote / Insert Endnote / Next Footnote / Show Notes | note text | footnote.add,footnote.delete,endnote.add,endnote.delete | implemented |  |
| References (`TabReferences`) | Research | Researcher / Smart Lookup | web research pane | — | excluded | external service surface not wired |
| References (`TabReferences`) | Citations & Bibliography | Insert Citation / Manage Sources / Style / Bibliography | citation source, bibliography | — | not-implemented | field.insert can approximate only |
| References (`TabReferences`) | Captions | Insert Caption / Insert Table of Figures / Cross-reference | label Figure/Table/Equation, title | caption.insert | partial | no table of figures/cross-reference insert |
| References (`TabReferences`) | Index | Mark Entry / Insert Index / Update Index | index entries | — | not-implemented |  |
| References (`TabReferences`) | Table of Authorities | Mark Citation / Insert Table of Authorities | TOA entries | — | not-implemented |  |
| Mailings (`TabMailings`) | Create / Start Mail Merge / Write & Insert Fields / Preview Results / Finish | Envelopes, Labels, Start Mail Merge, Select Recipients, Insert Merge Field, Preview, Finish & Merge | data source, merge fields, merge output | — | excluded | merge execution and external data sources excluded; merge-field insert is a possible future addition |
| Review (`TabReview`) | Proofing | Spelling & Grammar / Thesaurus / Word Count / Read Aloud / Check Accessibility | proofing language | selection.language,selection.direction | partial | only proofing language/direction wired; no spell/grammar/accessibility check |
| Review (`TabReview`) | Language | Translate / Language preferences | proofing language id, RTL/LTR direction | selection.language,selection.direction | partial | no translation service |
| Review (`TabReview`) | Comments | New Comment / Delete / Previous / Next / Show Comments | comment text | comment.add,comment.delete_one,comment.delete_all | partial | no reply/resolve |
| Review (`TabReview`) | Tracking | Track Changes / Display for Review / Reviewing Pane | track changes on/off | review.track_changes | partial | no revision display options |
| Review (`TabReview`) | Changes | Accept / Reject (all, selection, one) / Previous / Next | revision index + identity key | review.accept_all,review.reject_all,review.accept_selection,review.reject_selection,review.accept_one,review.reject_one | implemented | accept/reject consumes revision history; not journal-reversible, preview lists revisions |
| Review (`TabReview`) | Compare | Compare / Combine | compare two documents | — | not-implemented |  |
| Review (`TabReview`) | Protect | Restrict Editing / Block Authors | editing restrictions | — | not-implemented |  |
| View (`TabView`) | Views | Read Mode / Print Layout / Web Layout / Outline / Draft | view mode | — | not-implemented | reading/navigation is read_document_map/read_document_section/search_document |
| View (`TabView`) | Show | Ruler / Gridlines / Navigation Pane | show toggles | — | not-implemented |  |
| View (`TabView`) | Zoom / Window | Zoom, One/Multiple Pages, New Window, Arrange All, Split, View Side by Side, Switch Windows | zoom, window arrangement | — | not-implemented |  |
| View (`TabView`) | Macros | Macros / Record Macro | VBA | — | excluded | macro/VBA execution excluded |
| Developer | Code / Controls / XML | Visual Basic, Macros, Add-ins, Content Controls, XML Mapping | VBA, add-ins, custom XML | content_control.add,content_control.delete,content_control.set_text | partial | Developer tab off by default; only content controls wired, VBA/XML excluded |
| Help | Help | Help / Contact Support | help topics | — | not-implemented |  |
| Table Design (contextual) | Table Styles / Borders | Table Style Options, Shading, Borders, Style gallery | style, cell shading | table.style,table.cell_shading | partial | contextual; no borders control |
| Table Layout (contextual) | Rows & Columns / Merge / Cell Size / Alignment | Insert/Delete rows-columns, Merge/Split Cells, Height/Width, Align, Repeat Header | row/column ops, merge/split, sizes, alignment | table.add_row,table.add_column,table.delete_row,table.delete_column,table.merge_cells,table.split_cell,table.row_height,table.column_width,table.cell_alignment,table.repeat_header,table.autofit,table.delete | implemented | contextual: appears inside a table |
| Header & Footer (contextual) | Options / Navigation | Different First Page, Different Odd & Even, Link to Previous, Go to Header/Footer | first/even page text, page numbers | header.first_page,footer.first_page,header.even_page,footer.even_page,page.first_page_different,page.odd_even_headers,page.numbers | partial | contextual; no link-to-previous control |
| Picture Format (contextual) | Adjust / Size | Corrections, Color, Artistic Effects, Crop, Alt Text | insert-time alt text | picture.insert | partial | contextual; no crop/effects after insert |
| Home (`TabHome`) | Voice | Dictate | speech dictation | — | not-implemented | Microsoft 365 group; dictation not wired |
| Insert (`TabInsert`) | Add-ins | Get Add-ins / My Add-ins | add-in install | — | excluded | add-in installation excluded |
| Review (`TabReview`) | Speech / Accessibility / OneNote | Read Aloud / Check Accessibility / Linked Notes | speech, accessibility, OneNote links | — | not-implemented |  |
| View (`TabView`) | Immersive / Page Movement | Immersive Reader / Focus / Vertical-Horizontal Scrolling / Side to Side | reading views | — | not-implemented |  |
| Home (`TabHome`) | Editing | OMNIX templates (official letter / meeting minutes / CV) | Dari/English letter, minutes and خلص سوانح with placeholders, never invented data | document.template_letter,document.template_minutes,document.template_cv | implemented | OMNIX Object Model operation; no native button |

## PowerPoint

| Tab | Group | Control | Properties / options | Wiring | Status | Note |
|---|---|---|---|---|---|---|
| File | Info | Protect Presentation / Properties | password, properties | — | not-implemented | Backstage not activatable |
| File | Open / Save / Save As / Close / Print / Export | Open, Save, Save As, Close, Print, Export (PDF/video/images) | file path, printer, export format | — | excluded | file-system/printer/export side effects excluded |
| File | Options | PowerPoint Options (Trust Center, Customize Ribbon) | security, ribbon customization | — | excluded | Trust Center/security settings never changed |
| Home (`TabHome`) | Clipboard | Paste / Cut / Copy / Format Painter | clipboard content | shape.duplicate | partial | only shape duplicate is wired; no system-clipboard access |
| Home (`TabHome`) | Slides | New Slide / Layout / Reset / Section | layout blank/title/text or master layout index/name, sections | slide.add,slide.layout,slide.layout_by_name,section.add,section.rename,section.delete | partial | no Reset; section reorder not wired; insert_slide tool adds a titled slide |
| Home (`TabHome`) | Font | Font name / size / Bold / Italic / Underline / Strikethrough / Font Color / Clear Formatting | name,size,bold,italic,color | text.font | partial | shape-text scoped; no clear-formatting/strikethrough |
| Home (`TabHome`) | Paragraph | Bullets / Numbering / Alignment / Line Spacing / Columns / Text Direction | bullets, alignment, spacing, margins, autofit, RTL/LTR direction | text.bullets,text.paragraph,text.margins,text.autofit,text.direction | partial | no numbering/columns control |
| Home (`TabHome`) | Drawing | Shapes gallery / Arrange / Quick Styles / Shape Fill / Shape Outline / Shape Effects | whitelisted AutoShape type, fill/line, z-order, align, rotate, flip, group | shape.add,shape.textbox,line.add,connector.add,shape.format,shape.zorder,shape.align,shape.rotate,shape.flip_horizontal,shape.flip_vertical,shape.group,shape.ungroup,shape.position,shape.delete,shape.rename,shape.visible,shape.transparency,shape.line_weight,shape.shadow,shape.lock_aspect,shape.alt_text | partial | 24 whitelisted AutoShapes; no freeform/SmartArt/effects gallery |
| Home (`TabHome`) | Editing | Find / Replace / Select | find text | search_document (tool) | partial | bounded literal search only; no replace/select pane |
| Insert (`TabInsert`) | Slides | New Slide / Reuse Slides | slide position, layout | slide.add | partial | no reuse-slides from file; insert_slide tool adds a titled slide |
| Insert (`TabInsert`) | Tables | Table | rows,columns,position,size,cell text/format,merge/split,banding,row height,column width | table.add,table.cell_text,table.add_row,table.add_column,table.delete_row,table.delete_column,table.cell_format,table.merge_cells,table.split_cell,table.banding,table.row_height,table.column_width | implemented |  |
| Insert (`TabInsert`) | Images | Pictures / Screenshot / Photo Album | local picture file, alt text, crop | picture.insert,picture.crop | partial | local file only; no screenshot/photo album/online pictures |
| Insert (`TabInsert`) | Illustrations | Shapes / Icons / 3D Models / SmartArt / Chart | shape type, native chart with embedded data | shape.add,chart.insert,chart.title,chart.legend,chart.type,chart.data_labels | partial | no icons/3D/SmartArt; chart series formatting/trendlines not wired |
| Insert (`TabInsert`) | Links | Link / Action / Zoom | url (https/http/mailto/#anchor) | hyperlink.add | partial | no action settings or slide zoom |
| Insert (`TabInsert`) | Comments | Comment | comment text | — | not-implemented | PowerPoint comments not wired |
| Insert (`TabInsert`) | Text | Text Box / Header & Footer / WordArt / Date & Time / Slide Number / Object | text box, footer, slide number | shape.textbox,slide.footer,slide.slide_number | partial | no WordArt/OLE object |
| Insert (`TabInsert`) | Symbols | Equation / Symbol | equation/symbol | — | not-implemented |  |
| Insert (`TabInsert`) | Media | Video / Audio / Screen Recording | media file | — | not-implemented | deferred: codec/size behaviour needs real-machine testing |
| Draw | Tools | Draw / Ink to Shape / Ink to Math | pen, ink | — | not-implemented | Draw tab visibility depends on Office options |
| Design (`TabDesign`) | Themes | Themes / Variants / Customize (slide size, format background) | slide size, background color, follow-master background/graphics | presentation.size,slide.background,slide.follow_master_background,slide.follow_master_graphics | partial | no theme/variant apply or master editing |
| Design (`TabDesign`) | Designer | Design Ideas | cloud design suggestions | — | excluded | external service surface not wired |
| Transitions (`TabTransitions`) | Transition to This Slide | None/Fade/Push/Wipe/Split/Blinds/Checkerboard/Cover/Dissolve, Effect Options | transition type, duration | transition.fade,transition.set,transition.duration,transition.apply_all | partial | whitelisted types only; no Morph/sound |
| Transitions (`TabTransitions`) | Timing | Duration / Sound / Advance Slide (on mouse click, after) / Apply To All | duration, advance timing | transition.duration,transition.advance,transition.apply_all | partial | no transition sound |
| Animations (`TabAnimations`) | Animation | Animation gallery (entrance/emphasis/exit), Effect Options | fade/appear/fly/wipe/blinds/checkerboard/split/spin/growShrink/teeter | animation.fade,animation.appear,animation.fly,animation.set,animation.clear | partial | whitelisted effects; no motion paths/exit catalogue |
| Animations (`TabAnimations`) | Advanced Animation | Add Animation / Animation Pane / Trigger / Animation Painter | trigger click/with/after, duration | animation.set,animation.clear | partial | no animation pane/painter |
| Animations (`TabAnimations`) | Timing | Start / Duration / Delay / Move Earlier-Later | start trigger, duration | animation.set | partial | no delay/reorder control |
| Slide Show (`TabSlideShow`) | Start Slide Show | From Beginning / From Current Slide / Present Online / Custom Slide Show | show start | — | excluded | running a show is a presentation side effect, not a document edit |
| Slide Show (`TabSlideShow`) | Set Up | Set Up Slide Show / Hide Slide / Rehearse Timings / Record Slide Show | hidden true/false | slide.hidden | partial | only Hide Slide wired; kiosk/presenter settings excluded |
| Recording | Record | Record Slide Show / Screenshot / Audio / Video | recording | — | not-implemented | Recording tab visibility depends on version/options |
| Review (`TabReview`) | Proofing | Spelling / Thesaurus / Check Accessibility | proofing | — | not-implemented |  |
| Review (`TabReview`) | Language | Translate / Language | proofing language, text direction | text.direction,notes.direction | partial | direction only; no translation service |
| Review (`TabReview`) | Comments | New Comment / Delete / Previous / Next / Show Comments | comment text | — | not-implemented |  |
| Review (`TabReview`) | Compare | Compare / Accept / Reject / Reviewing Pane | compare presentations | — | not-implemented |  |
| View (`TabView`) | Presentation Views | Normal / Outline / Slide Sorter / Notes Page / Reading View | view mode | — | not-implemented | navigation is read_document_map/read_document_section |
| View (`TabView`) | Master Views | Slide Master / Handout Master / Notes Master | master editing | — | not-implemented | high blast radius; needs its own design |
| View (`TabView`) | Show | Ruler / Gridlines / Guides / Notes | speaker notes text/direction | notes.set,notes.clear,notes.append,notes.direction | partial | only notes wired (add_speaker_notes tool too); no ruler/gridline/guide toggles |
| View (`TabView`) | Zoom / Color-Grayscale / Window | Zoom, Fit to Window, Color/Grayscale/Black and White, New Window, Arrange All, Cascade, Switch Windows | zoom, window arrangement | — | not-implemented |  |
| View (`TabView`) | Macros | Macros | VBA | — | excluded | macro/VBA execution excluded |
| Developer | Code | Visual Basic / Macros / Add-ins | VBA, add-ins | — | excluded | Developer tab off by default; VBA excluded |
| Help | Help | Help / Contact Support | help topics | — | not-implemented |  |
| Insert (`TabInsert`) | Add-ins | Get Add-ins / My Add-ins | add-in install | — | excluded | add-in installation excluded |
| Transitions (`TabTransitions`) | Preview | Preview transition | preview playback | — | not-implemented | preview only; transition.set applies the real transition |
| Animations (`TabAnimations`) | Preview | Preview animation | preview playback | — | not-implemented | preview only; animation.set applies the real effect |
| Slide Show (`TabSlideShow`) | Monitors | Use Presenter View / Monitor | presenter view, display choice | — | excluded | show-running side effect, not a document edit |
| Review (`TabReview`) | Accessibility / Insights / OneNote | Check Accessibility / Insights / Linked Notes | accessibility, cloud insights, OneNote | — | not-implemented |  |
| Home (`TabHome`) | Slides | Delete / Duplicate / Move slide | slide index, target position | slide.delete,slide.duplicate,slide.move,shape.text | implemented | slide-pane context operations, Object Model executed |
| Shape Format (contextual) | Shape Styles / Arrange / Size | Shape Fill/Outline/Effects, Arrange, Align, Group, Rotate, Size | fill/line, transparency, shadow, align, group, flip, lock aspect | shape.format,shape.transparency,shape.shadow,shape.align,shape.group,shape.ungroup,shape.flip_horizontal,shape.flip_vertical,shape.lock_aspect,shape.position,shape.zorder | partial | contextual: appears when a shape is selected |
| Picture Format (contextual) | Adjust / Picture Styles / Arrange / Size | Corrections, Color, Effects, Crop, Alt Text | crop per edge, alt text | picture.crop,shape.alt_text | partial | contextual; no styles/background removal |
| Table Design (contextual) | Table Style Options / Styles / Borders / Effects | Header/Total Row, Banded Rows/Columns, Shading, Borders | banding flags, cell format | table.banding,table.cell_format | partial | contextual; no borders/effects control |
| Table Layout (contextual) | Rows & Columns / Merge / Cell Size / Alignment | Insert/Delete, Merge/Split, Height/Width, Align | row/column ops, merge/split, sizes | table.add_row,table.add_column,table.delete_row,table.delete_column,table.merge_cells,table.split_cell,table.row_height,table.column_width | implemented | contextual |
| Chart Design (contextual) | Chart Layouts / Styles / Data / Type | Quick Layout, Change Colors, Select Data, Change Chart Type | title, legend, type, data labels | chart.title,chart.legend,chart.type,chart.data_labels | partial | contextual; no select-data/series formatting |
