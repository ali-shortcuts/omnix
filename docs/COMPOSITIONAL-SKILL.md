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
   returns a token-bounded **composition slice** (≤2,600 chars
   including any auto-load prefix or second-skill separator,
   background/model-only, gate enforced): the digits keyword-matched
   to the request, the decomposition checklist, 3 worked novel
   compositions, and the compose-spec skeleton. One specific digit is
   enough — short requests («دیتابیس خیاطی بساز») and noun-only domain
   words («خیاطی»، «رخصتی») compose, with companions completed by code
   (course → customer+employee+payment, library → customer+payment,
   صرافی → payment+customer); generic nouns («قرض»، «فروش»، «حساب»)
   keep pack routing, and a pure formula question never steals the
   excel-formulas skill. Keyword matching shares the skill-trigger
   normalization: Arabic-keyboard ي/ك, ZWNJ/space/joined variants
   (پیش پرداخت = پیش‌پرداخت = پیشپرداخت), آ/ئ folding, English
   plurals, and a bounded typo fallback («خیاتی» → order) when nothing
   matches exactly. A whole ministry office (3+ gov registers)
   composes instead of forcing one gov template; known templates
   (معاش دولتی، وارده و صادره، تحویلخانه…) are never stolen. A
   compose/primitive `build_database` requires the afghan-business /
   composition load — excel-database alone does not satisfy the gate,
   and `load_skill` for a builder id on a novel-domain request returns
   the composition digits.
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

## The digits (34 primitives)

Actors: `customer` (مشتریان, +ولد/تذکره disambiguation), `supplier`,
`employee`, `gov_employee` (کارمندان دولتی, بست/قدم).
Things: `product` (اجناس), `inventory` (انبار), `vehicle`,
`property_room`, `course`, `document` (اسناد/کتاب‌ها, audit +
soft-delete), `archive_file` (دوسیه و آرشیف).
Transactions: `sale` (فروش, برگشتی/لغو status, نرخ ثابت هر فروش snapshot + نرخ فعلی helper),
`purchase`, `rental`, `order`, `delivery`, `service_job`,
`appointment`, `patient_record`, `gov_payroll` (معاشات),
`leave` (رخصتی‌ها), `correspondence` (وارده و صادره),
`procurement` (تدارکات), `warehouse_issue` (تحویلخانه),
`travel_expense` (سفر و مصارف), `petition` (عریضه‌ها).
Money/time/status: `payment` (پرداخت‌ها و قرض, افغانی/دالر separated),
`expense`, `budget_allotment` (تخصیص), `cash_book` (دفتر نقدی,
cumulative مانده نقدی per صندوق), `asset_register` (ثبت دارایی‌های
ثابت, نمبر سریال + تحویل‌گیرنده), `attendance` (حاضری),
`approval`, `summary_metrics` (گزارش کلی, no sheet of its own).

Completion is shared by the slice and the spec parser
(`CompanionIds`): purchase pulls supplier+product+payment (never a
customer sheet), a sale beside a supplier still pulls its customer,
and gov-only registers (وارده، عریضه، تحویلخانه، دفتر نقدی) pull
neither customer nor payment. Digits are taught and listed in
canonical order (actors → things → time → transactions → money →
status). Weak-model wrappers are repaired, not rejected:
`compose` as a comma string, a `primitives` key, plural/synonym/Dari
digit names (`customers`, `vendor`, `مشتریان`), and language
spellings (`fa-IR`, `دری`, `en-US`); an unknown digit error names
the closest digit. Small slice budgets (600+) keep the Build
skeleton whole — NEVER lines yield first.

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
formula exposes it, never MAX-hidden), price changes (نرخ ثابت هر فروش per-row
snapshot; نرخ فعلی helper defaults new rows only), purchase returns (حالت خرید برگشتی/لغو leaves stock and
totals, row kept), mixed AFN/USD (واحد پول choice, never summed;
headings read (افغانی/دالر) and amount columns carry no افغانی suffix,
per-currency summary/totals rows wear their own currency), phone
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
`GovLexiconTests.cs`.

`tests/OMNIX.DatabaseTests/SkillEvalTests.cs` is the skill eval
harness: the 15 worked compositions (detection, slice ≤2,600 with
every worked digit visible, slice-skeleton build and full worked
build with formula evaluation), edge routing (mixed fa/en + plurals,
Arabic-keyboard ي/ك, ZWNJ variants, ambiguous noun-only, short
one-digit novel domains, typo fallback, formula-question guard,
Afghan/gov/Dari routing incl. ministry multi-register composition),
34-primitive catalogue integrity (unique ids, categories, fa/en
sheets, keyword/field uniqueness, sample inputs-only with valid
choices and required fields, formula placeholders, aggregate terms,
lookup alternatives, the employee/gov_employee sheet collision), and
gate/budget checks (two-skill and crowded slices ≤2,600 with the
Build skeleton preserved, compose builds require afghan-business,
missing-pack fallback). Full suite after this round: see
`docs/REQUIREMENTS-TRACEABILITY.md`.
