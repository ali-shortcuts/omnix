# Compositional skill — primitives like digits 0–9

Ali's design (2026-12-19): skills must not only cover known businesses
(تانگ تیل، طلا فروشی…). A user may request a database whose name is in
no skill and no template. The skill is therefore built like digits
0–9: reusable **primitives** the model combines to make any number
(32, 55, 69, 78). The model must know which piece to take from which
section to complete an unknown request.

## How it works

1. **Known domain** (تانگ تیل، مکتب، معاش دولتی…) → deterministic
   template, exactly as before. Composition never steals these
   (`CompositionPrimitives.IsNovelDomain`).
2. **Unknown domain** → `load_skill` (or the weak-model auto-load)
   returns a token-bounded **composition slice** (≤2,600 chars,
   background/model-only, gate enforced): the digits keyword-matched
   to the request, the decomposition checklist, 3 worked novel
   compositions, and the compose-spec skeleton.
3. The model only **lists digits**:
   `{"spec":{"title":"دیتابیس کرایه موتر","language":"fa","compose":["customer","vehicle","rental","payment"]}}`
   Code expands each digit into its canonical entity — Dari/English
   headings from the Dari lexicon, field types, drop-downs, lookup
   wiring, code-generated formulas, نمونه sample row, summary metrics.
4. A digit can also be used inside `entities` and extended:
   `{"primitive":"rental","fields":[...]}` — model fields override by
   key or append. Unknown digit → repair hint listing the catalogue.
   A lookup whose target digit was not composed downgrades to text,
   so a partial weak-model composition still builds.
5. Validation is unchanged and strict: formula placeholders only,
   cycle/dependency checks, forbidden Dari terms, Jalali dates,
   duplicate keys/sheets — repair hints name the primitive.

## The digits (31 primitives)

Actors: `customer` (مشتریان, +ولد/تذکره disambiguation), `supplier`,
`employee`, `gov_employee` (کارمندان دولتی, بست/قدم).
Things: `product` (اجناس), `inventory` (انبار), `vehicle`,
`property_room`, `course`, `document` (اسناد/کتاب‌ها, audit +
soft-delete), `archive_file` (دوسیه و آرشیف).
Transactions: `sale` (فروش, برگشتی/لغو status, نرخ snapshot),
`purchase`, `rental`, `order`, `delivery`, `service_job`,
`appointment`, `patient_record`, `gov_payroll` (معاشات),
`leave` (رخصتی‌ها), `correspondence` (وارده و صادره),
`procurement` (تدارکات), `warehouse_issue` (تحویلخانه),
`travel_expense` (سفر و مصارف).
Money/time/status: `payment` (پرداخت‌ها و قرض, افغانی/دالر separated),
`expense`, `budget_allotment` (تخصیص), `attendance` (حاضری),
`approval`, `summary_metrics` (گزارش کلی, no sheet of its own).

Each digit carries: when to use it, fa/en headings, field types,
formula patterns (باقی‌مانده، موجودی، قابل تادیه…), validations,
design defaults, one forbidden mistake, and a نمونه sample row.
Source: `src/OMNIX.Core/Agent/Database/CompositionPrimitives.cs`.

## Composition rules (taught in the slice)

Decompose the unknown request into **actors** (who), **things**
(what), **transactions** (what happens), **money** (قرض/پرداخت),
**time** (تاریخ/حاضری/رزرو) and **status** (حالت/منظوری). Order
actors → things → transactions → money → summary so lookups resolve.
Dari naming from the lexicon, units in headings, افغانی default,
Jalali dates. Ask **one** clarifying question only when the domain
itself is ambiguous; otherwise proceed and state assumptions.
Never force a wrong template; never invent prices/rates.

## Detail dead-ends encoded

Duplicate names (ولد/نمبر تذکره), same-day entries (نمبر id, not
date), partial payments (نیمه‌پرداخت + باقی‌مانده formula),
returns/cancellations (برگشتی/لغو status, row never erased),
Jalali leap year/month lengths/year rollover (حوت→حمل),
month-end payroll (ماه/سال + قابل تادیه), negative stock (موجودی
formula exposes it, never MAX-hidden), price changes (نرخ per-row
snapshot), mixed AFN/USD (واحد پول choice, never summed), phone
formats (07xx validation), print/sign-off (امضا/امضای معتمد
columns), audit columns (ثبت‌کننده/تاریخ ثبت), soft-delete
(حالت=حذف‌شده) vs erase, backup/export (learning export + diagnostic
export; workbook itself is the user's file).

## Test evidence

`tests/OMNIX.DatabaseTests/CompositionTests.cs`: 12 novel domains
end-to-end with a mocked weak model — کرایه موتر، خیاطی، رهنمای
معاملات، هوتل، لابراتوار، چاپخانه، سالون عروسی، کورس آموزشی،
زراعت، مالداری، کتابخانه، ورکشاپ ترمیم — intent → slice contains
needed digits → compose spec → compile → formula totals reconciled
against independent arithmetic. Weak-model variants: single digit,
missing lookup target, unknown digit hint, summary digit, field
override/append, English headings, duplicate digit error, gate
enforcement. Government/lexicon/detail tests:
`GovLexiconTests.cs`. Full suite after this round: see
`docs/REQUIREMENTS-TRACEABILITY.md`.
