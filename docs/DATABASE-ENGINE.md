# Database engine — deterministic builds from a compact spec

## Problem this fixes

Before this change, "build me a database" forced the model to hand-emit huge
`create_data_table` JSON (≤24 headers / ≤50 rows / ≤512 cells / ≤32,000 chars),
one sheet at a time, computing every formula reference itself. Weak models
fail at exactly that: wrong references, broken multi-sheet systems, invented
structure. The fix moves intelligence from the model into deterministic code.

## How it works

New write tool **`build_database`** (Excel only, inside the same
preview/confirmation boundary as every write):

1. The model sends either a template or a compact spec — nothing else:
   - `{"template":"school|clinic|attendance_payroll|shop|fuel_station|gold_shop|grocery|pharmacy|mobile_shop|restaurant","organization":"…","sampleData":true}` (Dari/transliterated names like تانگ تیل / tang_tel resolve in code)
   - `{"spec":{title, language:"fa"|"en", capacity, entities:[{key, sheet, title,
     fields:[{key,label,type,…}], rows:[{fieldKey:value}]}]}}`
2. `DatabaseSpecParser` validates deterministically. Every error is a precise
   repair hint (unknown type, duplicate field, bad lookup target, formula
   placeholders, lookup sample mismatch, lookup and formula cycles, bad
   Afghan phones, forbidden Dari terms…). On error **no write starts**; the
   model fixes the spec and retries — capped at 3 attempts per request in
   code (`SpecRetryBudget`), not only in the prompt.
3. `DatabaseCompiler` turns a valid spec into an ordered staged plan using
   existing tools only (`create_data_table`, `format_range`,
   `execute_office_capability` validation/fill/freeze). All cell addresses,
   formula references, validation sources, totals and formats are computed in
   code — the model never writes an Excel reference.
4. `ToolExecutor` registers the compiled plan through the same
   `ExecutionPlan` postcondition machinery (`SubmitCompiled`), shows **one**
   preview/confirmation for the whole build, then executes stages visibly
   (reveal sheet/range, paced pauses, live stage description in the pane,
   Stop honoured between stages), verifying native postconditions per stage.
   A failed stage stops the build and reports exactly what completed;
   existing sheets are never overwritten (name collisions are rejected
   before any write; `sheetSuffix` renames the whole set).

## Spec field types

`id` (auto `=ROW()-4`, may be omitted), `text`, `number`, `money` (AFN
format, numeric), `date` (ISO), `jalali-date` (`1403/07/15`, stored as text
with Jalali validation in code), `phone`, `choice` (inline list or
`"provinces"` = 34 Afghan provinces via a reference sheet), `lookup`
(drop-down from another entity's column), `formula` (arithmetic over
`{fieldKey}` placeholders only; code generates guarded references).
`autoFrom` on a number/money/text field generates a live `INDEX/MATCH`
display pull. A live money pull may never feed a total/balance/summary
(validator repair hint): changing the catalogue price would rewrite past
sales. Transaction rates use `snapshotFrom` (نرخ ثابت هر فروش): the row
stores its own rate, totals read that snapshot, and code inserts a live
نرخ فعلی / Current rate helper column defaulting new rows to today's
price (shop/grocery/pharmacy/mobile/restaurant/clinic prescriptions/
payroll base, sale/purchase primitives). `total:true` fields feed the automatic
summary sheet (counts + sums; explicit `summary.metrics` override).

Layout convention matches existing templates: title rows 1–2, header row 4,
data from row 5, `capacity` (default 200) blank rows formatted, validated
and formula-filled so the database keeps working as real rows are typed.

## Afghan template pack

Embedded spec JSON in `src/OMNIX.Core/Agent/Playbooks/`:
`db_school.json` (classes/students/teachers/attendance),
`db_clinic.json` (patients/doctors/appointments/medicine/prescriptions),
`db_attendance_payroll.json` (employees/attendance/payroll with Jalali months
and net-pay formula), `db_shop.json` (products/customers/sales/expenses);
plus the code-embedded Afghan pack in `Agent/Database/AfghanTemplates.cs`:
`fuel_station` تانگ تیل (tanks with book-stock/variance reconciliation,
pumps, daily/credit sales), `gold_shop` طلا فروشی (عیار as a choice, never
a formula factor; derived اجرت ساخت), `grocery` خوراکه فروشی, `pharmacy`
دواخانه, `mobile_shop` موبایل فروشی, `restaurant` رستورانت. Intent
detection (`AfghanIntent`, 158 Dari/transliteration/English aliases, e.g.
بنزین فروشی → تانگ تیل) resolves the user's words before the model
improvises; forbidden terms (بنزین فروشی، داروخانه، رستوران) are rejected
in generated titles/labels/choices with repair hints.
Persian labels, Jalali dates, AFN, province drop-downs, clearly marked
sample rows. UI/content languages are **English + Persian only**.
Reference data (`AfghanReference`, `JalaliCalendar`) is code, not model
recall: 34 provinces, Jalali month names, Jalali↔Gregorian conversion via
`PersianCalendar`, Afghan phone shape. No prices/rates are invented; sample
amounts are labelled examples.

## Tests

`tests/OMNIX.DatabaseTests` compiles the exact pure-logic sources shipped in
`OMNIX.Core` against net8.0 and runs golden tests: every template compiles
to a staged plan with dependency order, exact code-computed formulas
(balance, نرخ فعلی helper INDEX/MATCH, summary SUM over capacity), validation
sources, postconditions on every stage; 3 custom specs (Persian school,
English library, minimal); validation-error repair hints; Jalali known
dates and leap years; province/phone reference data.
Run: `dotnet run --project tests/OMNIX.DatabaseTests -c Release`
(CI: `.github/workflows/database-tests.yml`, Ubuntu; Windows build remains
in `build.yml`.)

Focus2 hardening (v0.2): purchase برگشتی/لغو status across primitives
and Afghan templates (stock/totals/گزارش exclude it, rows kept);
mixed-currency sheets head money (افغانی/دالر), format amounts without
an افغانی suffix, and split summary/totals per currency with that
currency's format (design-contract totals now mirror the applied
SUMIFS stages, notes below every totals row); MATCH/SUMIFS key criteria
are wildcard-escaped so a جنس name containing `*`/`?` matches literally;
average metrics guard on numeric non-cancelled cells (no #DIV/0! on an
emptied table); duplicate sample keys for autoFrom/stock matching are
rejected with a repair hint; preview-diff lists the reference-lists
table and the totals rows actually in the plan.

Lane database/Afghan audit (v0.2): reference-list columns are shared by
identical choice lists (one ولایت column, unique headers — duplicate
headers previously made 7 templates fail plan submission in Excel);
compiled stage ids are capped at 40 chars; oversized reference lists are
a compile-time repair hint; summary count/countif exclude cancelled/
soft-deleted rows and an explicit لغو sumif is not self-excluding; all
status fields (حالت فروش + حالت ثبت) exclude, not only the first;
aggregate exclusions derive whichever half a weak model omitted;
autoFrom matches through the lookup offering its matchField; fuel
فروش روزانه and clinic نوبت‌ها gained حالت لغو/برگشتی; gold موجودی
weight counts only موجود items; payment/gov-payroll/procurement status
can mark لغو; مانده رخصتی and تحویلخانه موجودی are cumulative
aggregates per employee/جنس; short intent aliases (بست/قدم) no longer
match inside بسته‌بندی/مقدمه; بنزین→پطرول and نام خانوادگی→تخلص are
forbidden in generated output; Dari/transliterated template names
require afghan-business at the skill gate; composition/skill slices
reserve digits, NEVER rules, examples and the build instruction inside
the 2,600-char cap. Regression evidence: `LaneDatabaseTests.cs`
(compiled-plan invariants for every template included).

Math hardening (v0.2, lane 11): computed money is stored `ROUND`-ed to
its currency precision (AFN/PKR whole, USD and mixed افغانی/دالر cents;
percent/gram/division formulas keep full precision) so displayed lines
add to the displayed total — display formatting alone never rounds.
A formula derived from money fields counts as money even when its
heading names no currency, so a bare باقی‌مانده in a mixed sheet splits
totals/summary per currency; a `sumif` on a non-currency field or an
aggregate summing mixed-currency money is rejected with a repair hint.
`countif` metrics exclude لغو/برگشتی like `sumif`, while explicitly
counting/summing لغو itself is not self-cancelled. Multiplication joins
division under `IFERROR` (overflow shows blank, not `#NUM!`); key
matching in expected values is case-insensitive like Excel MATCH/SUMIFS.
Jalali date math (`AddDays`/`DaysBetween`/`DaysInMonth`/`IsLeapYear`)
goes through the Gregorian pivot, so month/year/leap-حوت rollover is
exact. Seeded property tests: `tests/OMNIX.DatabaseTests/LaneMathTests.cs`.

## Honest limits

- Proven here: spec validation, compiler output, formulas, templates,
  Jalali/reference data, provider protocols (mocked), learning/anonymization,
  log redaction/rotation, environment/compatibility matrix, bidi isolation
  (pure-logic suite in `tests/OMNIX.DatabaseTests`, Linux; see
  `docs/AFGHAN-EXAMPLES.md` for the corpus counts) plus the fa/en
  localization gate (`build/check-localization.py`).
- **Not proven without a Windows + Office machine:** VSTO load, ribbon/pane,
  COM stage execution smoothness, validation/fill behaviour in real Excel,
  installer. See `docs/DATABASE-REAL-MACHINE-TEST.md` for the exact
  checklist. This branch does not change the development-preview status.
- Intra-table reveal is stage-level (sheet → format → validation → fill →
  freeze → summary), not cell-by-cell typing inside one COM table creation.
- `build_database` is Excel-only by design; Word/PowerPoint keep their tools.
