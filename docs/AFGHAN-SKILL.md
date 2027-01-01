# Afghan skill (part J) — تانگ تیل، طلا فروشی، خوراکه فروشی …

Goal: even a weak/free model produces clean Afghan business systems. The
model only picks a template (or fills a small spec); deterministic code does
terms, units, formulas, قرض tracking and validation. Three layers:

1. **Skill pack** `skills/afghan-business/SKILL.md` (content version 2.6) — strict
   step checklist, mandatory Dari terms, forbidden-mistakes list, fill-in
   spec skeleton, few-shot Persian examples. Selected deterministically by
   trigger words (تانگ تیل، طلا، خوراکه، دواخانه، رستورانت، قرض …).
2. **Intent lexicon** `src/OMNIX.Core/Agent/Database/AfghanIntent.cs` —
   code-side detection before the model improvises. 158 aliases: Dari
   terms, synonyms, transliterations (`tang tel`, `tala foroshi`,
   `khoraka`, `dawakhana`) and English. Normalizes Arabic ي/ك, ZWNJ,
   diacritics and Persian digits; longest alias wins (دکان طلا فروشی =
   gold, not shop). Wrong-but-common user words (بنزین فروشی، داروخانه،
   رستوران) resolve to the right domain so output uses the correct term.
   Known domains without a template (لباس فروشی، ورکشاپ، مواد تعمیراتی،
   ترانسپورت، نانوایی، قصابی، صرافی، سلمانی) are detected with a safe
   fallback instead of a guess.
3. **Templates + validator** — six new domain templates in
   `Agent/Database/AfghanTemplates.cs` (code-embedded spec JSON, same
   compiler machinery as school/clinic/shop), and Afghan repair hints in
   `DatabaseSpec` validation: forbidden terms, double purity
   multiplication, and Gregorian dates in Persian specs are rejected with
   the exact fix quoted, so a weak model self-corrects in one retry.

## Templates

| template | Dari | sheets |
|---|---|---|
| `fuel_station` | تانگ تیل | تانک‌ها (پترول/دیزل/گاز مایع/روغنیات، موجودی لیتر/کیلو)، پمپ‌ها (میتر)، فروش روزانه (نقد/قرضی)، مشتریان (پلیت موتر)، فروش قرضی، تأمین‌کنندگان، خرید تیل، مصارف |
| `gold_shop` | طلا فروشی | اجناس طلا (عیار، وزن ناخالص/سنگ/خالص گرام، اجرت ساخت فی گرام)، مشتریان (تذکره)، فروش، خرید طلا (کهنه/شمش/آب‌شده)، سفارش‌ها (پیش‌پرداخت)، مصارف |
| `grocery` | خوراکه فروشی | تأمین‌کنندگان، اجناس (کیلو/سیر/چارک/پاو/کارتن/دانه/لیتر/بسته/بوجی، تاریخ انقضا، حد کمبود)، مشتریان قرضی، فروش، خرید اجناس، مصارف |
| `pharmacy` | دواخانه | شرکت‌های دوایی، دواها (تابلیت/کپسول/شربت/پیچکاری/پماد/قطره، پته/کارتن/بوتل، نمبر بچ، انقضا), مشتریان، فروش، خرید دوا، مصارف |
| `mobile_shop` | موبایل فروشی | موبایل‌ها (برند، حافظه، IMEI، نو/مستعمل), مشتریان (تذکره), فروش (تخفیف، قسط), ترمیم (پیش‌پرداخت), تأمین‌کنندگان, خرید موبایل, مصارف |
| `restaurant` | رستورانت | منیو (قیمت فی پرس), مشتریان, سفارش‌ها (نمبر میز), تأمین‌کنندگان, خرید مواد, مصارف |

Conventions in every template: Dari headings with units
(«نرخ فی لیتر/کیلو (افغانی)», «وزن خالص طلا (گرام)»), money in افغانی,
Jalali dates, phones 07xx, ولایت drop-down (34 provinces) + ولسوالی,
قرض قبلی / پرداخت‌شده / باقی‌مانده formulas on every sale and purchase,
حالت فروش/حالت خرید (تکمیل/برگشتی/لغو) on sale and purchase sheets —
returned/cancelled rows stay for audit but leave stock, totals and
گزارش sums,
پیش‌پرداخت on orders/repairs, summary sheet (گزارش) with domain metrics,
sample rows clearly labelled (نمونه).

**Never invent prices/rates.** Sample amounts are round placeholders
labelled نمونه; the skill instructs the model to say so and to use the
user's exact numbers when given. Gold: عیار is a text choice
(۲۴ / ۲۱ کویتی-عربی / ۲۲ / ۱۸ ایرانی / ۱۴ روسی), so it can never enter a
formula — price = وزن خالص × نرخ فی گرام همان عیار + اجرت ساخت, and double
purity multiplication is structurally impossible (the validator also
rejects `{weight}*{rate}*{purity}`-style custom specs).

## Wiring

- `DatabaseTemplates.Names` lists all 13 templates (the 10 Afghan/business
  templates plus the government family `gov_payroll`, `correspondence`,
  `warehouse`);
  `DatabaseTemplates.Load` resolves Dari/transliterated/English template
  names via `AfghanIntent.ResolveTemplateName` (تانگ تیل, `tang_tel`,
  `gold shop`) and returns a domain-aware hint for known-but-template-less
  domains (لباس فروشی → shop/custom). This is the hook the
  `build_database` tool already calls, so no Tools/ changes were needed.
- `DatabaseTemplates.PromptSection()` (injected by the gateway) carries
  the domain→template map and the mandatory-terms rule.
- `KnowledgePack.BundledPack()` seeds recipes for all templates, so
  `knowledge/knowledge-pack.json` carries 78 recipes (13 template seeds +
  65 catalogue-category seeds from the 1,464-type template catalogue,
  incl. ISCO-08 Afghanistan occupations), checksum pinned in tests.
- Not wired (needs parent/other-owner change): free-text intent
  pre-routing in the gateway before the model call. `AfghanIntent.Detect`
  is ready for it: call it on the user request; if `Template` is set,
  inject `build_database {"template":"<Template>"}` guidance; if only
  `DomainFa`/`FallbackTemplate` are set, inject the fallback hint.

## Term verification and uncertain terms

Verified against Afghan sources (Tolo/Pajhwok fuel reporting, Kabul gold
market guides, Afghan units references) on 2026-12-19:

- پترول and دیزل are sold per لیتر; گاز مایع per کیلو — hence the combined
  «فی لیتر/کیلو» headings and per-tank واحد فروش.
- سیر کابل ≈ 7.07 kg (چارک ≈ 1.77 kg, پاو ≈ 0.44 kg); سیر varies by
  region (هرات/مزار differ), so templates record the unit name only and
  never convert. **Uncertain regionally** — do not add conversions.
- Gold عیار market names: ۲۱ کویتی/عربی (most common), ۱۸ ایرانی,
  ۲۲ (Indian/Pakistani work), ۲۴ شمش/آب‌شده, ۱۴ روسی; اجرت ساخت is quoted
  per gram or lump sum; مثقال (≈4.6 g in Kabul, varies) is in the lexicon
  but templates weigh in گرام to avoid مثقال ambiguity.
- تانگ تیل is the user's spelling; تانک تیل also appears in listings —
  both are lexicon aliases, output uses تانگ تیل.
- **Uncertain / to confirm with users:** پته as the blister-pack unit in
  دواخانه, پیچکاری for injection, نمبر بچ, بوجی for sacks, فی پرس in
  رستورانت, Pashto aliases (د تیلو ټانک، زرګري، درملتون). Medicine expiry
  is kept Gregorian-labelled («تاریخ انقضا (میلادی روی بسته)») because it
  is printed that way on packaging; grocery expiry is Jalali.
- Deliberately not templated yet (detected + fallback): لباس فروشی,
  ورکشاپ, مواد تعمیراتی, ترانسپورت, نانوایی, قصابی, صرافی/حواله, سلمانی.
  لباس فروشی and ورکشاپ are the best next candidates.

## Tests

`tests/OMNIX.DatabaseTests/AfghanTests.cs` (one call line in Program.cs):
golden sheets/headings/formulas/summary per template, compiled-plan
assertions, every lexicon alias detects its domain, sentence-level intent
(Dari/transliteration/English/wrong terms), weak-model simulation
(بنزین فروشی title, double-purity formula, Gregorian date, malformed and
partial specs → precise repair hints and a null spec, never a broken
plan; vague request → template fallback plan), and skill-pack content.
