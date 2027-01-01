# OMNIX v0.4 — Release Notes / یادداشت انتشار

> Prepared as **v0.4** (Lite and Offline installers:
> `OMNIX-Setup-0.4-Lite.exe` / `OMNIX-Setup-0.4-Offline.exe`). This is
> the fix release for the real-Excel failures found in v0.3: the model
> now emits a validated plan and deterministic batched code builds it,
> tool calling is hardened against raw-text JSON and weak-model
> dialects, databases compose from primitives with top navigation
> tabs, the chat stays responsive while the model works, live
> progress shows the real sheet/cell/tool on Excel itself, long
> prompts are handled as files, and a one-line PowerShell install
> (`install.ps1`) verifies SHA-256 before running the installer.
> Automated tests (90,492) pass locally; a full green Windows CI run
> for this build and real desktop Excel/Word/PowerPoint validation of
> v0.4 are still pending — v0.4 is **not yet proven on real Excel**,
> tracked in issue #53.

## فارسی — نسخهٔ v0.4

- **ساخت دیتابیس از نو:** مدل فقط پلان بررسی‌شده می‌دهد و کد قطعی و
  دسته‌ای آن را می‌سازد؛ فراخوانی ابزار در برابر JSON خام و لهجه‌های
  مدل‌های ضعیف سخت‌گیری شده است.
- **تب‌های بالا و بدون ردیف خالی:** بخش‌ها به‌صورت تب در بالای یک
  ورک‌بوک باز می‌شوند و ردیف‌های صفر/ناتمام داشبورد حذف شده‌اند.
- **چت پاسخ‌گو و پیشرفت زندهٔ دقیق:** هنگام کار مدل چت هنگ نمی‌کند و
  شیت/خانه/ابزار واقعی روی خود Excel دیده می‌شود.
- **پرامپت بلند و نصب یک‌خطی:** پرامپت بلند خودکار فایل متنی می‌شود و
  نصب با یک دستور PowerShell با بررسی SHA-256 انجام می‌شود؛ به‌روزرسانی
  بعدی از داخل خود OMNIX است.
- تست خودکار (۹۰٬۴۹۲ تست) محلی سبز است؛ CI کامل ویندوز و آزمایش v0.4
  روی Excel واقعی هنوز انجام نشده و v0.4 روی Excel واقعی اثبات نشده است.

## English — v0.4

- **Database building rebuilt:** the model emits a validated plan
  only and deterministic batched code builds it; tool calling is
  hardened against raw-text JSON and weak-model dialects.
- **Top tabs, no filler:** sections open as tabs at the top of one
  workbook and dashboard zero/incomplete filler rows are gone.
- **Responsive chat, exact live progress:** the pane stays responsive
  while the model works and the real sheet/cell/tool shows live on
  Excel itself.
- **Long prompts and one-line install:** long prompts are converted
  to a text file automatically, and the one-line PowerShell install
  verifies SHA-256 before running; later updates happen inside OMNIX.
- Automated tests (90,492) pass locally; full Windows CI and testing
  v0.4 on real Excel are still pending — v0.4 is not yet proven on
  real Excel.

---

# OMNIX v0.3 — Release Notes / یادداشت انتشار (previous release)

> Released 2026-12-31 as **v0.3** (Lite and Offline installers:
> `OMNIX-Setup-0.3-Lite.exe` / `OMNIX-Setup-0.3-Offline.exe`). This is
> the fix release for the real-Excel failures found in v0.2: database
> builds no longer loop on repeated re-checks, formulas and totals are
> built early and verified numerically, a failed or stopped build rolls
> back its own sheets instead of leaving `_s2` duplicates, Ctrl+C stops
> between stages, live progress shows on Excel itself (active sheet/cell
> and ribbon), the chat shows only elapsed seconds (no thinking box),
> the installer is English-only, and the bug monitor captures the full
> prompt/response with expected versus actual (keys redacted).
> Automated tests (90,492) and the full Windows CI run are green for
> this build; real desktop Excel/Word/PowerPoint validation of v0.3 is
> the next step, tracked in issue #53.

## فارسی — نسخهٔ v0.3

- **ساخت دیتابیس اصلاح شد:** بررسی‌های تکراری که ساخت را در حلقه
  می‌انداخت حذف شد؛ فرمول‌ها و مجموع‌ها زود ساخته و با عدد آزمایش
  می‌شوند، نه در مرحلهٔ آخر.
- **بدون شیت تکراری:** اگر ساخت متوقف یا ناکام شود، شیت‌های خودش
  برگردانده می‌شوند و شیت `_s2` ساخته نمی‌شود.
- **پیشرفت زنده روی خود Excel:** شیت و خانهٔ در حال کار فعال و دیده
  می‌شود و تب‌ها و ابزارهای ریبون زنده عوض می‌شوند؛ در چت فقط
  ثانیه‌های گذشته دیده می‌شود و باکس فکرکردن حذف شده است.
- **توقف سریع:** Ctrl+C بین مرحله‌ها ساخت را متوقف می‌کند.
- **بدون قالب اجباری:** هر دیتابیسی از قطعه‌های پایه ساخته می‌شود و
  هیچ‌چیز ساخته‌شده حساب نمی‌شود مگر در Excel بررسی شده باشد.
- **نصاب فقط انگلیسی** و **مانیتور باگ کامل:** پرامپت و پاسخ کامل،
  مورد انتظار در برابر واقعی، و کلیدها پنهان‌شده ثبت می‌شود.
- تست خودکار (۹۰٬۴۹۲ تست) و CI کامل ویندوز سبز است؛ آزمایش v0.3 روی
  Excel واقعی قدم بعدی است.

## English — v0.3

- **Database building fixed:** the repeated re-checks that looped the
  build are gone; formulas and totals are built early and verified
  numerically, not left to a final stage an incomplete build never
  reaches.
- **No duplicate sheets:** a stopped or failed build rolls back its
  own sheets instead of leaving `_s2` collisions behind.
- **Live progress on Excel itself:** the sheet and cell being worked
  on stay active and visible and the ribbon tabs/tools switch live;
  chat shows only elapsed seconds — the thinking box is removed.
- **Fast stop:** Ctrl+C stops between stages.
- **No template cage:** any database is composed from primitives, and
  nothing counts as built unless verified in Excel.
- **English-only installer** and a **complete bug monitor:** full
  prompt/response, expected versus actual, keys redacted.
- Automated tests (90,492) and full Windows CI are green; testing
  v0.3 on real Excel is the next step.

---

# OMNIX v0.2 — Release Notes / یادداشت انتشار (previous release)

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
- **۳۴۰ قابلیت Office** (Excel ‏۱۶۳، Word ‏۹۸، PowerPoint ‏۷۹) با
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
  نشده است؛ تست خودکار (۹۰٬۴۹۲ تست) و بیلد ویندوز در CI انجام شده، اما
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
- **340 Office capabilities** (Excel 163, Word 98, PowerPoint 79) with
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
  validation; automated tests (90,492) and Windows CI builds pass, and the
  five-prompt real-Office test is the next step.
- Official government rates that could not be verified from reliable
  sources were not invented; they are configurable fields.
- API keys and model costs are yours; free providers may have limits.
