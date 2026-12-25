# OMNIX v0.2 — Release Notes / یادداشت انتشار

> Released 2026-12-23 as **v0.2** (Lite and Offline installers), including
> all overnight features consolidated for this release. Product version by
> owner decision: **v0.2** everywhere user-visible (installer `MyAppVersion`
> default `0.2`; the internal assembly version keeps the extra segments
> .NET requires and
> is never displayed; About/installer/tag show v0.2). Earlier preview tags
> were development previews, not product versions. Knowledge-pack
> and skill versions are independent content versions (see below).

## فارسی

OMNIX یک افزونهٔ هوش مصنوعی برای Microsoft Word، Excel و PowerPoint است:
تب و پنل چت داخل Office، ارائه‌دهنده و مدل دلخواه خودتان، و ساخت
دیتابیس و سند با دستور فارسی یا انگلیسی.

### تازه‌های این نسخه
- **موتور دیتابیس قطعی:** مدل فقط مشخصات کوتاه می‌دهد؛ برنامه خودش
  شیت‌ها، جدول‌ها، فرمول‌ها، مجموع‌ها و قالب‌بندی را دقیق می‌سازد و
  در پایان خودش بررسی و اصلاح می‌کند. ساخت مرحله‌ای جلوی چشم، با
  دکمهٔ توقف و سرعت قابل تنظیم.
- **قالب‌های افغانی:** تانگ تیل، طلا فروشی، خوراکه فروشی، دواخانه،
  موبایل فروشی، رستورانت، مکتب، کلینیک، حاضری و معاش، دکان و انبار —
  با سرستون دری، تاریخ شمسی، افغانی و ۳۴ ولایت.
- **دفاتر دولتی:** حاضری و معاش دولتی (بست و قدم)، وارده و صادره،
  تحویلخانه، رخصتی، تخصیص بودجه، تدارکات و سفریه.
- **اسکیل ترکیبی:** ۱۳۴ قطعهٔ پایه مثل رقم‌های صفر تا نه؛ دیتابیس
  ناشناخته از ترکیب قطعه‌ها ساخته می‌شود (کرایهٔ موتر، خیاطی، هوتل…).
- **لغت‌نامهٔ دری:** ۱۳۹ سرستون درست افغانی؛ کلمات غلط رد می‌شوند.
- **۳۲۳ قابلیت Office** (Excel ‏۱۶۱، Word ‏۸۳، PowerPoint ‏۷۹) با
  پیش‌نمایش، تأیید، قبول/رد هر تغییر و دفتر برگشت. ۶۹ قابلیت تازهٔ
  Excel دو زبانه‌اند (توضیح و پیش‌نمایش فارسی/انگلیسی).
- **فهرست بررسی تغییرات Word** در پنل: قبول/رد هر بازبینی یکی‌یکی
  (هر تصمیم اول تأیید می‌شود، فارسی/انگلیسی)، دستورهای ثابت هر برنامه
  در تنظیمات و اشارهٔ `@skill-id` در چت برای ثابت‌کردن یک اسکیل.
- **جستجوی هدفمند داخل سند:** مدل می‌تواند نام، مقدار، بند قرارداد یا
  فرمول را در تمام شیت‌ها، متن سند یا اسلایدها و یادداشت‌ها پیدا کند و
  جای دقیق و متن کوتاه اطراف آن را بگیرد، بدون حدس از روی بخش ناقص.
- **حالت‌های پرسش/برنامه/ویرایش**، ارجاع دقیق به خانه‌ها، عکس نهایی و
  بررسی ساختاری برای مدل‌های بدون بینایی.
- **ارائه‌دهنده‌های رایگان‌محور** + ارائه‌دهندهٔ سفارشی سازگار با
  OpenAI، Anthropic و Gemini.
- **نصب‌کنندهٔ سبک (Lite)** و نسخهٔ آفلاین؛ دروازهٔ نسخهٔ Office و ویندوز.
- **رابط کامل فارسی راست‌چین / انگلیسی چپ‌چین**، قابل انتخاب، بدون راه‌اندازی مجدد.
- **یادگیری ناشناس** ساختارها + بستهٔ دانش GitHub؛ اشتراک فقط با اجازهٔ شما.
- **نشان پیش‌نمایش** روی هر گفت‌وگوی خالی، پنل دسته‌بندی‌شده و
  قابل جست‌وجوی **ابزارها** در منوی ☰، و **بررسی به‌روزرسانی** در
  بالای برنامه: بررسی خودکار در پس‌زمینه، نشان به‌روزرسانی را نشان
  می‌دهد و با یک کلیک نصب‌کنندهٔ Lite دانلود، چک‌سام آن بررسی و
  اجرا می‌شود.
- **مانیتور باگ:** خطاها خودکار در `%LOCALAPPDATA%\OMNIX\logs\omnix-bugs.json` ثبت می‌شوند؛ اگر تب OMNIX نیامد، همین فایل را کامل بفرستید. هیچ داده‌ای خودکار فرستاده نمی‌شود.

### صادقانه بدانید
- رفتار واقعی داخل Windows/Office هنوز روی کامپیوتر واقعی آزمایش نهایی
  نشده است؛ تست خودکار (۴۹٬۳۹۰ تست) و بیلد ویندوز در CI انجام شده، اما
  آزمایش پنج دستور روی Office واقعی قدم بعدی است.
- نرخ‌ها و اعداد رسمی دولتی که از منبع مطمئن ثابت نشده، ساخته نشده‌اند؛
  فیلد قابل تنظیم‌اند.
- کلید API و هزینهٔ مدل با خودتان است؛ ارائه‌دهنده‌های رایگان ممکن است
  محدودیت داشته باشند.

## English

OMNIX is an AI add-in for Microsoft Word, Excel and PowerPoint: a ribbon
tab and chat pane inside Office, your own provider and model, and database
and document building from Persian or English instructions.

### What's new
- **Deterministic database engine:** the model supplies a short spec; the
  program builds sheets, tables, formulas, totals and formatting exactly,
  then self-verifies and repairs. Staged visible building with Stop and
  adjustable speed.
- **Afghan templates:** fuel station (تانگ تیل), gold shop, grocery,
  pharmacy, mobile shop, restaurant, school, clinic, attendance/payroll,
  shop/inventory — Dari headings, Jalali dates, AFN, 34 provinces.
- **Government offices:** government attendance/payroll (بست/قدم),
  incoming/outgoing correspondence, warehouse, leave, budget allotment,
  procurement, travel expenses.
- **Compositional skill:** 134 primitives like digits 0–9; unknown
  databases are composed from pieces (car rental, tailoring, hotel…).
- **Dari lexicon:** 139 canonical Afghan headings; wrong substitutes rejected.
- **323 Office capabilities** (Excel 161, Word 83, PowerPoint 79) with
  preview, confirmation, accept/reject per change and an undo journal.
  The 69 newest Excel capabilities are bilingual (fa/en descriptions and
  previews), validated before confirmation and read back after applying.
- **Targeted in-document search:** the model can find a name, value,
  contract clause, or formula across all sheets, document text, or
  slides and speaker notes, with exact locations and short snippets
  instead of guessing from a partial extract.
- **Ask/Plan/Edit modes**, precise cell citations, final screenshot and
  structural verification for non-vision models.
- **Word tracked-changes review list** in the pane: accept/reject each
  revision one by one (every decision confirms first, fa/en), plus
  per-app **standing instructions** in Settings and `@skill-id` mentions
  in the chat to pin a skill for one message.
- **Free-first providers** plus custom OpenAI-, Anthropic- and
  Gemini-compatible providers.
- **Lite installer** and Offline variant; Office/Windows version gate.
- **Full Persian RTL / English LTR UI**, selectable without restart.
- **Anonymized structural learning** + GitHub knowledge pack; sharing only
  with your permission.
- **Preview badge** on every empty chat, categorized searchable
  **Tools** panel in the ☰ menu, and **Check for updates** at the top:
  background auto-check shows an Update badge when a newer release
  exists; one click downloads the Lite installer, verifies SHA-256,
  and starts it.
- **Bug monitor:** failures are recorded automatically to `%LOCALAPPDATA%\OMNIX\logs\omnix-bugs.json`; if the OMNIX tab never appears, send that file complete (or About → Save complete bug report). Nothing is uploaded automatically.

### Honest notes
- Real Windows/Office behaviour has not yet had its final real-machine
  validation; automated tests (49,390) and Windows CI builds pass, and the
  five-prompt real-Office test is the next step.
- Official government rates that could not be verified from reliable
  sources were not invented; they are configurable fields.
- API keys and model costs are yours; free providers may have limits.
