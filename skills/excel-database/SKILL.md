---
name: excel-database
id: excel-database
description: Build a multi-sheet record system (database) in Excel. Use when the user asks for a database or records system for a school, clinic, shop, payroll or similar.
version: 1.4
host: excel
title_en: Excel database builder
title_fa: ساخت دیتابیس در اکسل
triggers: database, دیتابیس, table, جدول, records, سیستم, ثبت, لیست, list, chart, نمودار, چارت, pivot, پیوت, excel, اکسل, spreadsheet, فورم, form, school, مکتب, clinic, کلینیک, payroll, معاش, attendance, حاضری
task_types: build-database, create-system
language: fa,en
priority: 30
---
## Instructions
1. For any database/system request call build_database ONCE; never hand-build sheets cell by cell and never submit an execution plan first.
2. Prefer a template (school, clinic, attendance_payroll, shop, fuel_station, gold_shop, grocery, pharmacy, mobile_shop, restaurant, gov_payroll, correspondence, warehouse) and pass the organization name only if the user gave one. No template fits: compose primitives like digits (load_skill returns the composition slice) via {"spec":{"title":...,"compose":["customer","order","payment"]}}; hand-written custom spec only when composition cannot express it.
3. Keep sampleData on unless the user says no examples, so formulas and drop-downs are visibly proven.
4. If the tool returns SPEC ERRORS, fix exactly what each error names and retry, at most 3 attempts; never fall back to manual tables. A LEARNING hint in the errors names a proven template shape — prefer it on retry.
4b. Stock (موجودی) is derived, never typed: opening_stock + purchases − sales (aggregate formula); cancelled/returned sale AND purchase rows (حالت فروش/حالت خرید = لغو/برگشتی) never count in stock or totals — mark the status, never delete the row; افغانی and دالر totals are always separate rows, never summed together, and mixed-currency money headings read (افغانی/دالر), never (افغانی) alone.
5. After success, name every sheet created and quote the exact sheet/range citations from the tool result; do not invent addresses or values.
## Checks
- Every entity sheet exists with its title, headers and first data row where the result says.
- Formula columns compute (balance/total cells show numbers, no #VALUE! or #REF!).
- Drop-down fields (choice/lookup) are present on the data rows.
- The summary sheet totals match the sample rows.
- Sample rows are clearly labelled as examples in the reply.
- FORBIDDEN: hand-building sheets cell by cell, typing over derived/formula columns, inventing sheet names, addresses or totals not in the tool result.
## Examples
- User: «دیتابیس مکتب بساز» -> build_database {template:"school", sampleData:true}, then report sheets + citations in Persian.
- User: "database for my clinic, name Shifa" -> build_database {template:"clinic", organization:"Shifa", sampleData:true}.
## Design (deterministic — never improvise styling)
- The compiler applies the OMNIX design system itself: teal header (white bold, centred, wrap), title banner, banded rows, pale-yellow italic derived/formula columns, totals row with live SUMs, tab colours (teal=data, gold=summary, grey=reference), freeze panes, filters, print orientation. Do not recolour, realign or "improve" it afterwards; at most the bounded visual-loop layout fixes.
- Alignment is fixed: Persian text right, English text left, money/numbers always right (digit columns align by place value), ID/phone/dates/choices centred, headers centred.
- Money is whole afghanis with thousand separators; negatives show red in parentheses; zero balance shows 0. Percent fields store a fraction (0.1 = 10%). Phone and Jalali dates are text.
- Persian sheets are RTL. Column widths come from field type (name wide, phone/ID/date fixed, money medium); do not autofit a designed sheet into different widths unless text is visibly clipped.
## Action / click map
- Create stage: select the title + header + first data row. Format/validate/fill stages: select exactly that column's data range. Verify stage: select header + first data rows and read them back.
- Write ONLY in input (non-derived) data columns, from the first data row to the capacity row.
- NEVER write in: title/subtitle/spacer rows (1-3), the header row (4), the totals or notes rows, derived pale-yellow italic columns (formulas — typing destroys them), or anywhere outside the table columns.
- If a value looks wrong, fix the input cell it depends on, never the derived cell.
