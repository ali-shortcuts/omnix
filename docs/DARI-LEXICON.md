# Dari lexicon — words used in Afghan register writing

Canonical Afghan Dari headings for databases/registers, with the
variants, spellings and transliterations users type. Encoded in
`src/OMNIX.Core/Agent/Database/DariLexicon.cs` (130+ entries);
`NormalizeHeading` maps a typed variant to the canonical heading,
and the spec validator rejects forbidden Iranian/foreign
substitutes in generated output (`AfghanIntent.ForbiddenTerms`).
Every primitive/template heading is tested free of forbidden terms.

## Canonical headings (selection)

Identity/person: نمبر، تاریخ، اسم، ولد (father's name — duplicate-name
disambiguation), سکونت، تذکره (نمبر تذکره), امضا، مهر، ملاحظات،
ثبت‌کننده، تاریخ ثبت.
Money: مجموع، باقی/باقی‌مانده، قرض، رسید، بل، فی (per unit), نرخ،
مقدار، واحد، فروش، خرید، مشتری، دکاندار، فیس، جریمه، تخفیف،
بیعانه/پیش‌پرداخت، ضمانت، شاهد، افغانی (AFN), دالر (USD).
Stock/store: تحویل، تسلیم، موجودی، اجناس، تحویلخانه، گدام، معتمد.
Attendance/payroll: حاضری، غیابت، رخصتی، بست، قدم، معاش، اصل معاش،
امتیازات، کسرات، مالیات، تقاعد، مجموع استحقاق، قابل تادیه.
Correspondence/archive: وارده، صادره، مکتوب، مرسل/مرسل‌الیه،
تعداد ضمایم، حکم، منظور، اجراات، شعبه، ریاست، وزارت، دوسیه، آرشیف.
Budget/procurement: تخصیص، کود بودجه، تدارکات، داوطلبی، قرارداد.
School/clinic: مکتب، شاگرد، استاد، شفاخانه، مریض، داکتر، نسخه، دوا.
Everyday: موتر، دکان، کرایه، گروی/رهن، خوراکه، تانگ تیل، دواخانه،
رستورانت، موبایل، پوهنتون.

Printed headings normalize to themselves (پیش‌پرداخت, باقی‌مانده,
قابل تادیه, مجموع استحقاق, اصل معاش, شماره تماس, ثبت‌کننده,
مرسل‌الیه, تعداد ضمایم, امضای معتمد, مانده رخصتی/نقدی, عریضه,
دفتر نقدی, دارایی ثابت, تحویل‌گیرنده), and a trailing unit suffix
is stripped before lookup (مبلغ (افغانی) → مبلغ, نرخ فی واحد
(افغانی) → نرخ فی واحد).

Variants accepted on input include Arabic-script spellings
(ي/ك/ة normalized), ZWNJ variants, common synonyms (نام→اسم,
شماره→نمبر, آدرس→سکونت, پرونده→دوسیه) and transliterations
(baqi→باقی, hazeri→حاضری, tazkira→تذکره, dokan→دکان…).

## Forbidden substitutes (never generated)

| Never | Afghan canonical |
|---|---|
| بنزین فروشی / پمپ بنزین | تانگ تیل |
| بنزین | پطرول |
| گازوئیل | دیزل |
| نام خانوادگی | تخلص |
| داروخانه | دواخانه |
| رستوران | رستورانت |
| بیمارستان | شفاخانه |
| دانشگاه | پوهنتون |
| خودرو | موتر |
| تلفن همراه | موبایل |
| مغازه | دکان |

User input containing these still resolves to the correct domain;
only generated output is policed. (مدرسه→مکتب and شناسنامه→تذکره,
مرخصی→رخصتی, حقوق→معاش normalize on input but are not hard-rejected
in output, since مدرسه دینی etc. can be legitimate names.)

## Conventions

Jalali (هجری شمسی) dates حمل…حوت, year rollover حوت→حمل, leap
years handled by `JalaliCalendar` (1403 leap: حوت ۳۰ valid; 1404
not). Money افغانی default with unit in heading; دالر kept in a
separate واحد پول choice and never summed with افغانی. Units:
کیلو، سیر، چارک، پاو، لیتر، متر، دانه، کارتن، بوجی، جریب (land).
Phones 07xx as typed, validated. Persian digits (۱۲۳) accepted in
input normalization; generated numbers stay machine-readable.

## Coverage honesty

The lexicon covers the register vocabulary attested in the sources
below plus the Afghan business pack (`AFGHAN-SKILL.md`,
`AFGHAN-EXAMPLES.md`). It is not a complete Dari dictionary:
regional terms, Pashto administrative vocabulary, and exact printed
form headings for every ministry remain partially documented.
New terms should be added with a source, a variant list, and a
test — never guessed.

More attested register words encoded: تخلص (surname, not نام
خانوادگی), شهرت block, صنف (not کلاس), متعلم/محصل, پوهنځی, گدام
(shop store; تحویلخانه is the government store), پیشکی (spoken
advance), غیرحاضری, پطرول/دیزل/تیل (not بنزین/گازوئیل/نفت),
تیلفون, نرس, عاجل, شاروالی, ولایت/ولسوالی, منظوری, پیشنهاد,
مرسل/مرسل‌الیه, مصارف, مفاد, طلب, تصفیه, کلدار (PKR).
Units: سیر کابل ≈۷ کیلو vs سیر مزار ≈۱۴ کیلو (always qualify),
چارک/پاو, جریب = ۲٬۰۰۰ m² = ۲۰ بسوه, مثقال ≈۴٫۴–۴٫۶ گرام;
لک = ۱۰۰٬۰۰۰, کرور = ۱۰٬۰۰۰٬۰۰۰. Phones 07X XXX XXXX (+93),
e-Tazkira 13 digits stored as text. Transliterations/misspellings
are input aliases only, never output. Regional variation (Herat
closer to Iran) — Kabul/standard official Dari is canonical;
native-speaker review still needed for regional variants.

## Sources

- MoPH form (اسم، تخلص، ولدیت، سکونت، نمبر تذکره، امضاء، مهر):
  https://moph.gov.af/sites/default/files/2025-06/%D9%81%D9%88%D8%B1%D9%85%20%D8%AE%D8%AF%D9%85%D8%AA%DB%8C%20%DA%A9%D8%A7%D8%B1%DA%A9%D9%86%20%282%29.pdf
- MoE forms: https://moe.gov.af/sites/default/files/2025-05/%D9%81%D9%88%D8%B1%D9%85%20%D8%A7%D9%85%D8%AA%D8%AD%D8%A7%D9%86%20%D8%B3%D8%A7%D9%85%D8%B9%20%D8%B5%D9%86%D9%88%D9%81%207%20%D8%A7%D9%84%DB%8C%2011.pdf
- MCIT procurement RFQ (جدول اقالم، قیمت فی واحد، نرخ‌گیری):
  https://mcit.gov.af/sites/default/files/2023-12/1506.pdf
- Civil-service office-procedure Q&A (وارده/صادره/مکتوب/رسیدات):
  http://www.aminzay.blogfa.com/post/463
- Qarznama shop ledger (بل/باقی/موجودی/واحدها): https://qarznama.com/fa/
- Wiktionary Dari–Iranian terminology:
  https://en.wiktionary.org/wiki/Appendix:Terminology_differences_between_Dari_and_Iranian_Persian
- fa.Wikipedia Dari/Iranian word list:
  https://fa.wikipedia.org/wiki/فهرست_واژه‌های_متفاوت_در_فارسی_افغانستان_و_ایران
- Afghan units: https://en.wikipedia.org/wiki/Afghan_units_of_measurement
- Afghan government register research: `docs/AFGHAN-GOVERNMENT.md`.
- Afghan business terms/examples: `docs/AFGHAN-SKILL.md`,
  `docs/AFGHAN-EXAMPLES.md`.

Tests: `GovLexiconTests.cs` — normalization pairs, validator
flags/replacements, all primitive headings clean.
