# Afghan government offices — دفاتر دولتی

Research-based encoding of how Afghan government offices/branches
(شعبه‌ها، ریاست‌ها، وزارت‌ها) keep registers. Patterns only; official
rates/grades are **never invented** — where numbers are unverified
they are configurable fields the office fills per حکم/منظوری.

## What is encoded

Government digits (see `docs/COMPOSITIONAL-SKILL.md`):
`gov_employee`, `gov_payroll`, `leave`, `correspondence`,
`archive_file`, `budget_allotment`, `procurement`,
`warehouse_issue`, `travel_expense`, `cash_book` (دفتر نقدی),
`asset_register` (ثبت دارایی‌های ثابت), `petition` (عریضه‌ها) —
composable into any office
system, plus a template family:

| Template | Dari | Composes |
|---|---|---|
| `gov_payroll` | حاضری و معاش دولتی | gov_employee + attendance + leave + gov_payroll |
| `correspondence` | وارده و صادره | correspondence + archive_file + approval |
| `warehouse` | تحویلخانه | warehouse_issue + supplier + employee |

Aliases: شعبه، ریاست، وزارت، بست، قدم، معاش دولتی، وارده، صادره،
مکتوب، تحویلخانه، گدام resolve deterministically
(`AfghanIntent`). Dari headings, Jalali dates throughout.

## Attested structure used

- **Civil service** (قانون کارکنان خدمات ملکی): مامور vs قراردادی;
  **۸ بست × ۵ قدم**; بست ۱=ریاست عمومی … ۶=ماموریت; قدم ارتقا after
  annual ارزیابی اجراات. Encoded: بست choice ۱–۸, قدم, نوع استخدام,
  وظیفه، شعبه، ولد، نمبر تذکره، تاریخ تقرر.
- **معاشات**: اصل معاش بست (+قدم) + امتیازات (تحصیل، منطقه‌ای،
  اعاشه/غذا، کرایه/ترانسپورت، اضافه‌کاری) − کسرات (مالیات معاش،
  تقاعد، غیرحاضری) = **قابل تادیه**; مجموع استحقاق subtotal;
  حواله معاشاتی فورم م-۱۶ + راپور بانکی (نمبر حساب بانکی field);
  امضا sign-off. All amounts configurable.
- **حاضری/رخصتی**: راپور حاضری feeds payroll; leave types تفریحی،
  مریضی، ضروری، ولادی، حج، بدون معاش (Labour Law summaries:
  ۲۰/۲۰/۱۰/۹۰/۴۵ روز — shown only as editable استحقاق سالانه,
  مانده رخصتی formula; not hard-coded law).
- **وارده و صادره**: کتاب وارده و صادره with shared شماره مسلسل;
  نمبر/تاریخ مکتوب، مرسل/مرسل‌الیه، موضوع، تعداد ضمایم، شعبه
  ارجاع، اجراات status (ثبت شد → ارجاع → تحت اجرا → اجرا شد),
  نمبر دوسیه، ثبت‌کننده. «هیچ سند بدون ثبت مفهوم نمی‌داشته باشد».
- **آرشیف/دوسیه**: نمبر دوسیه، عنوان، شعبه، سال، محل نگهداری،
  تعداد اوراق, soft-delete حالت (فعال/آرشیف شده/حذف‌شده).
- **بودجه/تخصیص**: کود بودجه (۲۱ معاشات، ۲۲ اجناس و خدمات، ۲۵
  کسب دارایی‌ها), تخصیص B-27, مانده تخصیص + فیصدی مصرف formulas,
  ربع, سال مالی.
- **تدارکات**: قانون/طرزالعمل تدارکات methods — داوطلبی باز،
  داوطلبی مقید، منبع واحد، درخواست نرخ‌گیری; نمبر داوطلبی, نمبر
  قرارداد, status اعلان → ارزیابی → منظور → قرارداد → تسلیم شده.
  Monetary thresholds **not** encoded (unverified).
- **تحویلخانه**: معتمد جنسی, تحویل گرفته‌شده/تسلیم داده‌شده,
  موجودی formula (negative exposed), قیمت فی واحد, مجموع قیمت,
  امضای معتمد; موجودی فزیکی at least yearly.
- **سفر**: مقرره کرایه، سفریه و جیب خرچ; کرایه ترانسپورت + اقامت +
  سفریه/خوراکه + سایر = مجموع; پیشکی − مجموع = مانده/قابل بازگشت;
  منظوری. Daily rates **not** encoded (dated/unverified).
- **عریضه‌ها**: نمبر/تاریخ/اسم عارض/ولد/شماره تماس/موضوع/شعبه
  ارجاع/اجراات (ثبت شد → ارجاع → تحت اجرا → اجرا شد/رد)/ثبت‌کننده.
- **دفتر نقدی**: تاریخ/صندوق/نمبر رسید/شرح/دریافت/پرداخت/مانده
  نقدی cumulative formula per صندوق; one دفتر per currency
  (افغانی and دالر never share a مانده).
- **ثبت دارایی‌های ثابت**: نام دارایی/نمبر سریال/نوع/شعبه/تحویل‌گیرنده
  (lookup to gov_employee)/تاریخ تحویل/قیمت خرید/حالت
  (فعال/در ترمیم/از کار افتاده/حذف‌شده, soft-delete).
- **گزارش‌دهی ولایتی**: ماهوار/ربعوار/شش‌ماهه/سالانه cycle
  (جمع‌آوری → توحید → ارسال مرکز → فیدبک) — composable from
  correspondence + approval + summary; no dedicated template yet.

## Honesty — not publicly documented / unverified

Current official salary نورم table (بست×قدم amounts, امتیاز تحصیل)
exists only in circulated images/press analysis — not hard-coded.
امتیازات rates, salary-tax bands (secondary source citing Income
Tax Law), pension practice after the FY1403 deduction stop, exact
printed column sets of جدول معاشات/کتاب حاضری/کتاب رسیدات,
procurement thresholds, current سفریه rates, archive retention
periods, and whether pre-2021 laws apply unchanged in each office
today are all unverified; templates keep every such number an
editable field and label samples نمونه.

## Sources

- قانون کارکنان خدمات ملکی (Dari text, unofficial host):
  https://maqsoodi.blogfa.com/tag/%d9%82%d8%a7%d9%86%d9%88%d9%86-%da%a9%d8%a7%d8%b1%da%a9%d9%86%d8%a7%d9%86-%d8%ae%d8%af%d9%85%d8%a7%d8%aa-%d9%85%d9%84%da%a9%db%8c
- ILO NATLEX amendment record (Gazette 1258, 2017):
  https://natlex.ilo.org/dyn/natlex2/r/natlex/fe/details?p3_isn=105004
- World Bank, Managing the Civilian Wage Bill (2018):
  http://documents1.worldbank.org/curated/en/225341531481888297/txt/Afghanistan-Issues-Note-Managing-the-Civilian-Wage-Bill.txt
- MoMP vacancy notices (اصل معاش بست + امتیاز… قدم اول الی پنجم):
  https://momp.gov.af/dr/%D8%B1%DB%8C%D8%A7%D8%B3%D8%AA-%D9%87%D8%A7%DB%8C-%D9%85%D8%B9%D8%A7%D8%AF%D9%86-%D9%88%D9%84%D8%A7%DB%8C%D8%A7%D8%AA-%D9%86%D9%86%DA%AF%D8%B1%D9%87%D8%A7%D8%B1%D8%8C-%D8%B3%D9%85%D9%86%DA%AF%D8%A7%D9%86%D8%8C-%D8%BA%D8%B2%D9%86%DB%8C%D8%8C-%D8%A8%D8%AF%D8%AE%D8%B4%D8%A7%D9%86%D8%8C-%D9%85%DB%8C%D8%AF%D8%A7%D9%86-%D9%88%D8%B1%D8%AF%DA%A9%D8%8C-%D9%88-%D8%A8%D8%BA%D9%84%D8%A7%D9%86
- MoF, فورم م-۱۶ حواله معاشاتی: https://old.mof.gov.af/dr/node/8025
- MoPW budget job description (راپور حاضری → حواله معاشاتی):
  https://www.mopw.gov.af/sites/default/files/2021-06/amryt_bwdjh_ady.pdf
- Leave summaries (Labour Law No. 35):
  https://vacationtracker.io/leave-laws/asia/afghanistan/ ·
  https://calculatorsverified.com/af/en/afghanistan-annual-leave/
- کتاب وارده و صادره training monograph + admin exam Q&A:
  http://www.aminzay.blogfa.com/post/463 ·
  https://hektips.com/wp-content/uploads/2020/05/200-sawal-edari-da-basthai-engineering.pdf
- National Archives of Afghanistan:
  https://en.wikipedia.org/wiki/National_Archives_of_Afghanistan
- MoF budget/allotment structure: https://mof.gov.af/fa-AF/about/merfy-wzart
- شرطنامه معیاری تدارکات (NPA):
  https://dab.gov.af/sites/default/files/2022-03/shrtnamh_myary_tdark_ghyr_mshwrty.pdf
- ANDMA گدامداری procedure (تحویلخانه):
  https://andma.gov.af/sites/default/files/2020-01/%D8%B7%D8%B1%D8%B2%D8%A7%D9%84%D8%B9%D9%85%D9%84%20%D9%85%D8%AF%DB%8C%D8%B1%DB%8C%D8%AA%20%D8%A7%D9%85%D9%88%D8%B1%20%DA%AF%D8%AF%D8%A7%D9%85%20%D8%AF%D8%A7%D8%B1%DB%8C.pdf
- مقرره تنظیم امور کرایه، سفریه و جیب خرچ (جریده رسمی ۱۱۳۸):
  https://www.scribd.com/document/667448288/مقرره-تنظیم-امور-کرایه-سفریه-و-جیب-خرچ
- Pension 8% + FY1403 stop (US SSA summary):
  https://Www.Ssa.gov/policy/docs/progdesc/intl_update/2024-05/index.html
- MoE provincial reporting example:
  https://moe.gov.af/sites/default/files/2025-08/%DA%AF%D8%B2%D8%A7%D8%B1%D8%B4%20%D9%86%D9%87%D8%A7%DB%8C%DB%8C%20%D8%B1%DB%8C%D8%A7%D8%B3%D8%AA%20%D9%85%D8%B9%D8%A7%D8%B1%D9%81%20%D9%BE%D9%86%D8%AC%D8%B4%DB%8C%D8%B1%201403%29.pdf

Tests: `GovLexiconTests.cs` (templates load/compile, قابل تادیه /
موجودی / مانده تخصیص / مانده سفر reconciled, aliases, no invented
rates).
