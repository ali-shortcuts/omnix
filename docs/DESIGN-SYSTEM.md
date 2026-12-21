# OMNIX design system (deterministic)

Every generated spreadsheet/document looks the same way for the same reason:
the decisions live in code (`src/OMNIX.Core/Agent/Database/DesignSystem.cs`),
not in model taste. The compiler embeds the full per-sheet contract in each
`create_data_table` step as `args["design"]` (golden-tested in
`tests/OMNIX.DatabaseTests/DesignTests.cs`) and applies what existing tools
can apply as visible finishing stages. This doc is the rationale.

## Excel layout

```
Row 1    Title banner, merged A:last — 18pt bold, accent text on accent tint,
         centred, thin border.
Row 2    Subtitle/date line, merged A:last — 10pt muted, reading-direction
         alignment, build date appended (Jalali fa / Gregorian en). Written
         by ExcelTableBuilder from design.subtitle (validated in
         DesignSystem.ResolveExcelRows).
Row 3    Spacer (8pt).
Row 4    Header — 11pt bold white on deep teal, centred, wrap, thin border,
         AutoFilter buttons (native Excel Table), height 30.
Row 5..  Data (capacity rows) — 11pt, thin grid, vertical centre, height 18,
         even rows banded by conditional formatting so banding follows
         inserted/deleted rows and extends past the native table.
         Derived (formula/id/autoFrom) columns: pale-yellow fill + italic.
Row N+1  Blank separator (N = last capacity row).
Row N+2  Totals — label «مجموع»/Total + live =SUM per total field, bold,
         accent-tint fill, thin border (medium top border is a builder hook;
         format_range only supports thin/none). Summary-sheet metrics remain
         the primary totals; this row is the in-sheet cross-check.
Row N+4  Notes — 10pt italic muted, wrapped, merged A:last; written by
         ExcelTableBuilder from design.notes (below totals, never over data).
```

Freeze panes at `A5` (title+header stay), `B5` for wide tables (≥8 columns,
ID column stays too). Filters come from the native Excel Table.

## Alignment (the detail users feel)

| Content | fa | en | Why |
|---|---|---|---|
| Free text / lookup | right | left | reading direction |
| Money / number / formula | **right** | **right** | digit columns must align by place value so magnitudes scan vertically; centred money destroys that |
| ID / phone / date / Jalali date / choice | centre | centre | fixed-width codes, no place-value meaning |
| Header | centre | centre | labels sit over mixed alignments |
| Title | centre | centre | merged banner |
| Subtitle / notes / summary labels | right | left | reading direction |
| Summary values / totals | right | right | numbers |
| Vertical | centre | centre | register rows |

Wrap only long-text columns (address/note/description): wrapping names or
amounts clips at the fixed 18pt data-row height. Persian sheets also get the
RTL sheet view (`design.rtl`, applied by `ExcelTableBuilder.ApplyDesign` via
`Worksheet.DisplayRightToLeft`) so column A starts at the right.

## Palette — one accent family + semantics, no rainbow

Deep teal accent, ink, paper, two tints, and semantic success/warning/danger
pairs. All text/background pairs meet WCAG 2.2 AA (≥4.5:1 for normal text);
ratios are recomputed from the constants in tests, not eyeballed. Light tints
keep black-and-white printing legible; meaning is never colour-only (negative
balances also get red-parentheses formatting, derived columns are also italic).

| Pair | Colours | Contrast |
|---|---|---|
| Header text on accent | `#FFFFFF` on `#0F4C5C` | 9.51:1 |
| Body ink on paper | `#1A2B33` on `#FFFFFF` | 14.61:1 |
| Ink on band `#EEF4F6` | | 13.15:1 |
| Ink on derived `#FFF4D6` | | 13.33:1 |
| Ink on totals tint `#DCE9ED` | | 11.77:1 |
| Title accent on tint | `#0F4C5C` on `#DCE9ED` | 7.66:1 |
| Muted (subtitle/notes) on paper | `#4A5A61` | 7.18:1 |
| Success | `#14663A` on `#E2F2E7` | 6.05:1 |
| Warning | `#7A4D00` on `#FFF1CC` | 6.47:1 |
| Danger | `#9B1C1C` on `#FDE8E8` | 6.94:1 |
| Tab: data / summary / reference | `#0F4C5C` / `#8A5A00` / `#5B6B72` | 9.51 / 5.93 / 5.54:1 on white |

Grid border `#B9CBD1` is decorative (banding carries row separation), so it
is exempt from non-text contrast; it stays light for print.

Fonts: Tahoma for Persian (ships with Windows, clean Persian glyphs), Calibri
for English. Sizes: title 18, header/body 11, subtitle/notes 10.

## Column widths (Excel character units, by field type)

id 8 · phone 16 (`+93 7XX XXX XXX` unclipped) · date/Jalali 13 · choice 16 ·
lookup 22 · money/formula 18 (`#,##0 افغانی` into tens of millions) ·
number 14 · text 20, name-like 26, address/note 36. Widths travel in
`design.columns[]` and are applied exactly by `ExcelTableBuilder.ApplyDesign`
(after its AutoFit clamp, overriding it; one `range.column_width` stage per
column would blow the stage bound).

## Number formats

- Money fa `#,##0" افغانی";[Red](#,##0" افغانی")`, en `#,##0" AFN";[Red](#,##0" AFN")`
  — whole afghanis (registers don't use puls), thousand separators.
- Number/formula `#,##0;[Red](#,##0)`. Negatives are red **parentheses**:
  visible in colour, unambiguous in black-and-white print, and the parenthesis
  keeps the digit column straight. Zero stays `0` — a zero balance (paid in
  full) is information; an accounting dash would hide it.
- Decimals only for measured quantities: gram/weight/carat fields (key or
  label hint گرام/وزن/عیار) get `#,##0.00;…`. Percent/rate fields (فیصد/درصد)
  get `0.0%` and store a fraction (0.1 = 10.0%).
- Phone and Jalali dates are text (`@`): leading zeros and the Jalali
  calendar survive untouched. Gregorian dates `yyyy-mm-dd`. IDs `0`.

## Print setup

Orientation by table width (landscape when >7 columns or >110 width-units),
fit 1 page wide × as tall as needed, repeat header row `$4:$4` on every page,
footer `&A — صفحه &P از &N` / `&A — Page &P of &N`, gridlines off, A4.
Orientation is applied as a stage and again by the builder;
`ExcelTableBuilder.ApplyDesign` sets fit/repeat/footer/gridlines from
`design.print` directly (the `page.fit` capability clamps `pagesTall ≥ 1`,
which would shrink a 200-row register onto one page, so it is not used).
No fixed print area: it would cap future rows.

## Summary sheet ("cards")

Metric/value table with the same header design; labels follow reading
direction, values bold on accent tint right-aligned; the sample-data note is
italic muted. Dark-gold tab so the report sheet is findable at a glance;
reference/lists sheets get the grey tab, data sheets teal.

## How it is applied (stage budget)

Finishing stages run after the build stages, in priority tiers, each tier
appended only if it fits the 160-stage compiled-plan bound (the old
80 cap silently dropped all design tiers for large templates; a huge spec
degrades to header/tab/print design instead of failing; the full contract is
always in `args["design"]`):

1. Header style per sheet (`format_range`)
2. Summary value/label highlight
3. Tab colours (`worksheet.tab_color`)
4. Print orientation (`page.orientation`)
5. Totals rows (`write_to_cell` label + `insert_formula` SUMs + style;
   skipped when the expected sample total can't be computed in code)
6. Title banner style
7. Banding (`conditional.formula` `=ROW()/2=ROUND(ROW()/2,0)` — only
   catalog-approved Office-2013 functions; `MOD` is not in the catalog)
8. Negative-balance danger tint (`conditional.cell_value` < 0, formula columns)
9. Summary note style

Per-column format stages (existing) now cover **every** column and carry the
design alignment/wrap/font/border/number format plus derived marking.

## Action / click map (also in `design.actionMap` + excel-database skill)

- Create stage: reveal/select `A1:last5`. Format/validate/fill stages: select
  the exact column range. Verify: header + first data rows.
- Write **only** in input (non-derived) data columns, rows 5..capacity.
- Never write: title/subtitle/spacer rows 1–3, header row 4, totals/notes
  rows, derived columns (pale-yellow italic = formula, do not type; locked
  when sheet protection is enabled), or outside the table columns.

## Word

Native styles only: Title 22, Heading 1 16 (accent), Heading 2 13, Normal 11
at 1.15 spacing; A4 margins 2 cm; alignment right for Persian / left for
English; tables get accent header fill + white bold text, banded rows,
header row repeated on every page; footer page-number field (`PAGE`) centred.
Constants: `DesignSystem.Word`, consumed via `Word.PlanFor` by
`WordParagraphWriter` and by `table.insert` shading/banding/repeat.
Margins/footer remain capability hooks (`page.margins`, `field.insert`).

## PowerPoint

Title 32 accent, subtitle 20, body 20, never below 18 — split the slide
instead of shrinking. Max title 60 chars, max 6 bullets, max 90 chars per
bullet (`DesignSystem.Ppt.TitleFits/BulletsFit`); alignment right for Persian
/ left for English; white background, ink body, one accent bar. Overflow
rule: if it doesn't fit, cut words or add a slide — never shrink type or let
text run off the slide.

## Builder consumption + hooks still needed

`Tools/ExcelTableBuilder.ApplyDesign` now consumes `args["design"]`:
exact column widths from `design.columns[]`, `Worksheet.DisplayRightToLeft`
from `design.rtl`, tab colour, header/spacer row heights, body font
(Tahoma/Calibri whitelist), and print setup (orientation, A4, fit
1-wide × tall-auto with `FitToPagesTall = 0`, repeated header row, footer,
gridlines off). All values are re-validated/clamped in the builder because
`create_data_table` is also model-callable.

Subtitle/notes rows are now consumed by the builder (split heading,
date appended, notes below totals; hostile design values re-validated in
`DesignSystem.ResolveExcelRows`). Word/PPT constants are consumed by the
writers: `WordParagraphWriter` applies `DesignSystem.Word.PlanFor`
(22/16/11, accent headings, Tahoma/Calibri, 1.15 spacing, fa right /
en left; playbook/coverage checks use the same plan), `table.insert`
applies accent header shading + white bold + banding + header repeat,
`insert_slide`/textbox/table capabilities apply `DesignSystem.Ppt.PlanFor`
(32 accent title, 20 ink body, 18pt floor, alignment by script, accent
bar on inserted slides) **only on the default Office theme**. A themed
deck's slide master owns fonts/colours/table style: new slides are
created from the neighbouring slide's master custom layout
(`Slides.AddSlide`, layout chosen by placeholder types in
`PowerPointFidelity.ChooseLayout`), placeholders/text boxes/tables are
not repainted, no accent bar is added, and only Persian script
alignment is applied. The document map reports each slide's
design/layout/follow-master-background so the model can see the master
it must preserve.

Still documented, not applied:

1. Data/totals row heights in builder; medium top border on totals.
2. `Context` capability `page.fit` — accept `pagesTall = 0` (auto) before
   the compiler may emit it (builder sets fit directly meanwhile).
3. Word footer page-number field on document creation.
4. Sheet protection (optional, user opt-in): lock derived + totals cells,
   leave input columns unlocked; never protect with a password by default.

Unproven on Windows/Office: direct header fill over the native TableStyle,
conditional banding over capacity rows, red-parentheses format round-trip in
postconditions, Tahoma metrics, RTL view, totals row below capacity. All need
the real-machine test.

## Sources

- WCAG 2.2 contrast (AA 4.5:1 normal text, computed ratios, no rounding):
  https://bhinishdhiman.com/wcag-2-2-contrast-checklist/ and
  https://coloristdesign.com/blog/wcag-color-contrast
- Spreadsheet anatomy (title/subtitle/spacer/header/banded/totals), freeze
  panes, print titles, fit-to-width, landscape for wide tables:
  https://skillsauth.com/skills/peterbamuhigire/excel-spreadsheets and
  https://officetaskhub.com/guides/excel-freeze-panes-print-titles
- Negative numbers in red parentheses, `_)` digit-column alignment, accounting
  vs currency formats:
  https://www.python-excel-automation.com/formatting-and-charting-excel-reports-with-python/applying-number-and-date-formats-in-excel/show-negative-numbers-in-red-with-parentheses/
  and https://cellwise.app/guides/accounting-vs-currency-format-in-excel/
