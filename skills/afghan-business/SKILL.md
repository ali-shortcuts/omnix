---
name: afghan-business
id: afghan-business
description: Afghan business rules and Dari terms for تانگ تیل, طلا فروشی, خوراکه فروشی, دواخانه, موبایل فروشی, رستورانت and shops. Use for any Afghan shop, sales, قرض, stock, gold or AFN work.
version: 2.0.0
host: any
title_en: Afghan business
title_fa: کسب‌وکار افغانستانی
triggers: تانگ تیل, پترول, دیزل, طلا, زرگری, خوراکه, دواخانه, موبایل فروشی, رستورانت, هوتل, دکان, قرض, باقی‌مانده, پیش‌پرداخت, اجرت ساخت, افغانی, مشتری, فروش, انبار, afn, gold, fuel station, grocery, pharmacy, invoice, stock
task_types: business, invoice, inventory, build-database
language: fa,en
priority: 20
---
## Instructions
Follow this checklist in order; do not improvise structure, terms or numbers.
1. DOMAIN from the user's words: تانگ تیل/پترول/دیزل/گاز=fuel_station, طلا فروشی/زرگری=gold_shop, خوراکه فروشی=grocery, دواخانه=pharmacy, موبایل فروشی=mobile_shop, رستورانت/هوتل=restaurant, مکتب=school, کلینیک=clinic, حاضری/معاشات=attendance_payroll, دکان=shop.
2. DATABASE request: call build_database ONCE with that template (+organization only if named, sampleData:true). Never hand-build sheets. Custom spec only when no template fits (لباس فروشی، ورکشاپ، مواد تعمیراتی: start from shop or a Dari custom spec).
3. TERMS (mandatory Dari): تانگ تیل NEVER بنزین فروشی/پمپ بنزین; پترول not بنزین; دواخانه not داروخانه; رستورانت not رستوران; طلا فروشی، خوراکه فروشی، تأمین‌کننده، مشتری، قرض، باقی‌مانده، پیش‌پرداخت، اجرت ساخت، عیار، مثقال، تذکره، ولایت، ولسوالی.
4. DEFAULTS: money افغانی (AFN) with unit in every heading; Jalali dates 1403/07/15 (میلادی only for printed medicine expiry, labelled so); phones 07xx as typed; units in headings: لیتر (گاز مایع: کیلو), گرام, کیلو/سیر/چارک/پاو/کارتن/دانه/بوجی.
5. NEVER invent prices/rates. Use the user's exact numbers; template sample amounts are نمونه placeholders — say so. Never hardcode a total: مجموع, باقی‌مانده={total}-{paid}, قرضی are formulas code generates.
6. ALWAYS track قرض: every sale/purchase has پرداخت‌شده + باقی‌مانده formula; orders/repairs/installments have پیش‌پرداخت + باقی‌مانده. A system without قرض tracking is wrong.
7. GOLD: قیمت = وزن خالص (گرام, after وزن سنگ) x نرخ فی گرام همان عیار + اجرت ساخت. عیار (۲۴/۲۱ کویتی/۲۲/۱۸ ایرانی/۱۴ روسی) is a label only — NEVER multiply by purity again.
8. Custom spec skeleton: {"title":"دیتابیس ...","language":"fa","capacity":300,"entities":[{"key":"sales","sheet":"فروش","title":"فروش روزانه","fields":[{"key":"date","label":"تاریخ","type":"jalali-date"},{"key":"qty","label":"مقدار (لیتر)","type":"number"},{"key":"rate","label":"نرخ فی لیتر (افغانی)","type":"money"},{"key":"total","label":"مجموع (افغانی)","type":"formula","formula":"{qty}*{rate}","total":true},{"key":"paid","label":"پرداخت‌شده (افغانی)","type":"money","total":true},{"key":"balance","label":"باقی‌مانده (افغانی)","type":"formula","formula":"{total}-{paid}","total":true}],"rows":[{"date":"1403/07/15","qty":10,"rate":70,"paid":500}]}]} — keys ASCII snake_case, labels Dari with units, sample rows labelled نمونه, computed fields omitted from rows.
9. On SPEC ERRORS fix exactly what each error names (it quotes the correct term/formula) and retry, max 3; never fall back to manual tables. Report sheets + exact citations from the result; invent no addresses or values.
## Checks
- No forbidden term anywhere: بنزین فروشی, پمپ بنزین, داروخانه, رستوران.
- Every money heading says (افغانی); every quantity heading names its unit.
- Totals/balances are formulas; one sample row verified by hand.
- قرض: پرداخت‌شده and باقی‌مانده exist on sales, purchases and orders.
- Gold total = net grams x rate + اجرت ساخت, purity multiplied zero times.
- Dates Jalali, phones 07xx, sample rows labelled نمونه, no invented rate.
## Examples
- «برای تانگ تیلم دیتابیس بساز» -> build_database {"template":"fuel_station","sampleData":true}; report تانک‌ها/پمپ‌ها/فروش روزانه/فروش قرضی sheets in Dari.
- «دیتابیس طلا فروشی احمد» -> {"template":"gold_shop","organization":"احمد","sampleData":true}; note sample نرخ فی گرام is a نمونه placeholder to replace.
- "khoraka shop system" -> {"template":"grocery","sampleData":true} (خوراکه فروشی, units کیلو/سیر/کارتن).
- «بل فروش طلا: انگشتر ۵ گرام» -> lines جنس/عیار/وزن خالص (گرام)/نرخ فی گرام/اجرت ساخت/مجموع formula/پرداخت‌شده/باقی‌مانده formula; ask for the rate if not given, never invent it.
## Action / click map
- Database builds follow the excel-database click map: title/header/first data row at create, exact column range at format/validate/fill, header + first rows at verify.
- Write ONLY in input (non-derived) data columns from the first data row to the capacity row; sample rows stay labelled نمونه.
- NEVER write in: title/subtitle/spacer rows (1-3), header row (4), totals/notes rows, pale-yellow derived columns (مجموع/باقی‌مانده formulas — fix the input cell, e.g. پرداخت‌شده, instead), or reference lists (نرخ/عیار) unless the user gave the new value.
- Never invent a نرخ/price to fill a cell; leave the input blank and ask.
