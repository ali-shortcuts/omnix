# Database engine — real-machine test checklist (Windows + Office)

The deterministic engine is proven by automated tests on Linux
(`tests/OMNIX.DatabaseTests`). What only your machine can prove: VSTO load,
ribbon/pane, staged COM execution in real Excel, installer behaviour.
Please run this once and report back exactly what happens.

## Setup

1. Note your Windows version (10/11) and Office version + bitness
   (File → Account → About Excel), e.g. "Windows 11, Microsoft 365 64-bit".
2. Build/install this branch's development installer as usual
   (`build/package.ps1` / CI artifact), close Excel first, run Setup.
3. Open a **new blank workbook**, open the OMNIX pane, connect your usual
   provider/model, test the connection.

## Five prompts (run in order, new blank workbook for each)

| # | Prompt (type exactly) | Expected |
|---|---|---|
| 1 | `یک دیتابیس مکتب برای مکتب نور بساز` | One preview listing صنف‌ها/شاگردان/استادان/حاضری/گزارش; after confirm, sheets build stage by stage with the pane showing each stage in Persian; drop-downs work; باقی‌مانده computes; گزارش totals match sample rows. |
| 2 | `یک دیتابیس کلینیک بساز` | مریضان/داکتران/نوبت‌ها/دوا/نسخه‌ها + گزارش; prescription unit price auto-pulls from medicine; totals compute. |
| 3 | `دیتابیس حاضری و معاش کارمندان را بساز` | کارمندان/حاضری/معاش; Jalali month drop-down (حمل…حوت); net pay = base + overtime − deduction. |
| 4 | `برای دکانم یک دیتابیس فروش و انبار بساز` | اجناس/مشتریان/فروش/مصارف + گزارش; sale unit price auto-pulls from products; balance = total − paid. |
| 5 | `Build a small library database with books, members and loans` | Custom spec path: English sheets, lookup from members/books, summary counts. |

Also try once: press **Stop** mid-build (build must halt between stages and
say what completed), and change the **سرعت اجرا / Speed** control in the pane
(آهسته/عادی/سریع/فوری) during a build.

## Report back

For each prompt: ✅ worked / ❌ failed + the exact error text or a screenshot,
your Windows/Office versions, provider + model used, and whether the staged
build looked smooth or froze Excel. That report decides the next fix round;
nothing here is called production-ready until it passes on your machine.
