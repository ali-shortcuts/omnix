---
name: afghan-business
id: afghan-business
description: Afghan business rules and Dari terms for تانگ تیل, طلا فروشی, خوراکه فروشی, دواخانه, موبایل فروشی, رستورانت and shops. Use for any Afghan shop, sales, قرض, stock, gold or AFN work.
version: 2.6
host: any
title_en: Afghan business
title_fa: کسب‌وکار افغانستانی
triggers: shop, عریضه, دفتر نقدی, دارایی ثابت, خیاطی, کتابخانه, لابراتوار, کرایه موتر, مدرسه, بیمارستان, دانشگاه, صرافی, نانوایی, قصابی, شعبه, ریاست, وزارت, دولتی, بست و قدم, وارده, صادره, مکتوب, تحویلخانه, تدارکات, تخصیص, دوسیه, رخصتی, بودجه, آرشیف, سفر دولتی, تانگ تیل, تانک تیل, پترول, دیزل, بنزین, طلا, زرگری, خوراکه, دواخانه, داروخانه, موبایل فروشی, رستورانت, رستوران, هوتل, دکان, دوکان, فروشگاه, مغازه, dokan, قرض, باقی‌مانده, پیش‌پرداخت, اجرت ساخت, افغانی, مشتری, فروش, انبار, afn, gold, fuel station, grocery, pharmacy, invoice, فاکتور, رسید, بدهی, stock
task_types: business, invoice, inventory
language: fa,en
priority: 20
---
## Instructions
Follow this checklist in order; do not improvise structure, terms or numbers.
1. DOMAIN from the user's words: تانگ تیل/پترول/دیزل/گاز=fuel_station, طلا فروشی/زرگری=gold_shop, خوراکه فروشی=grocery, دواخانه=pharmacy, موبایل فروشی=mobile_shop, رستورانت/هوتل=restaurant, مکتب=school, کلینیک=clinic, حاضری/معاشات=attendance_payroll, معاش دولتی/شعبه/ریاست/وزارت/بست و قدم=gov_payroll, وارده و صادره/مکتوب=correspondence, تحویلخانه/گدام=warehouse, دکان=shop.
2. DATABASE request: call build_database ONCE with that template (+organization only if named, sampleData:true). Never hand-build sheets. No template fits (کرایه موتر، خیاطی، هوتل اتاق‌ها، کتابخانه...): COMPOSE from primitives like digits 0-9 — call load_skill with the domain words, pick actors/things/transactions/money/time/status digits, then build_database {"spec":{"title":"دیتابیس ...","language":"fa","compose":["customer","rental","payment"]}}. Never force a wrong template.
3. TERMS (mandatory Dari): تانگ تیل NEVER بنزین فروشی/پمپ بنزین; پترول not بنزین; دواخانه not داروخانه; رستورانت not رستوران; شفاخانه not بیمارستان; پوهنتون not دانشگاه; موتر not خودرو; موبایل not تلفن همراه; دکان not مغازه; مکتب not مدرسه; تذکره not شناسنامه; رخصتی not مرخصی; معاش not حقوق; طلا فروشی، خوراکه فروشی، تأمین‌کننده، مشتری، قرض، باقی‌مانده، پیش‌پرداخت، اجرت ساخت، عیار، مثقال، تذکره، ولایت، ولسوالی.
4. DEFAULTS: money افغانی (AFN) with unit in every heading; Jalali dates 1403/07/15 (میلادی only for printed medicine expiry, labelled so); phones 07xx as typed; units in headings: لیتر (گاز مایع: کیلو), گرام, کیلو/سیر/چارک/پاو/کارتن/دانه/بوجی.
5. NEVER invent prices/rates. Use the user's exact numbers; template sample amounts are نمونه placeholders — say so. Never hardcode a total: مجموع, باقی‌مانده={total}-{paid}, قرضی are formulas code generates. Sale/purchase/fee rates are نرخ ثابت هر فروش snapshots (snapshotFrom): each row stores its own rate and totals read it, while the نرخ فعلی helper only defaults a new row — changing an item/menu price must never rewrite past sales; never pull a live price into a total (autoFrom is display-only for money).
6. ALWAYS track قرض: every sale/purchase has پرداخت‌شده + باقی‌مانده formula; orders/repairs/installments have پیش‌پرداخت + باقی‌مانده. A system without قرض tracking is wrong.
7. GOLD: قیمت = وزن خالص (گرام, after وزن سنگ) x نرخ فی گرام همان عیار + اجرت ساخت. عیار (۲۴/۲۱ کویتی/۲۲/۱۸ ایرانی/۱۴ روسی) is a label only — NEVER multiply by purity again.
8. Custom spec skeleton: {"title":"دیتابیس ...","language":"fa","capacity":300,"entities":[{"key":"sales","sheet":"فروش","title":"فروش روزانه","fields":[{"key":"date","label":"تاریخ","type":"jalali-date"},{"key":"qty","label":"مقدار (لیتر)","type":"number"},{"key":"rate","label":"نرخ فی لیتر (افغانی)","type":"money"},{"key":"total","label":"مجموع (افغانی)","type":"formula","formula":"{qty}*{rate}","total":true},{"key":"paid","label":"پرداخت‌شده (افغانی)","type":"money","total":true},{"key":"balance","label":"باقی‌مانده (افغانی)","type":"formula","formula":"{total}-{paid}","total":true}],"rows":[{"date":"1403/07/15","qty":10,"rate":70,"paid":500}]}]} — keys ASCII snake_case, labels Dari with units, sample rows labelled نمونه, computed fields omitted from rows.
9. GOVERNMENT (دفاتر دولتی): compose gov_employee/gov_payroll/leave/correspondence/archive_file/budget_allotment/procurement/warehouse_issue/travel_expense/cash_book/asset_register/petition digits or use gov templates. بست ۱-۸ + قدم structure only — NEVER invent معاش/مالیات/تقاعد/سفریه rates or تدارکات thresholds; amounts are configurable fields entered per حکم/منظوری. قابل تادیه, موجودی, مانده تخصیص are formulas. دفتر نقدی مانده is a cumulative formula per صندوق (one دفتر per currency); عریضه keeps عارض+ولد+اجراات; دارایی ثابت keeps نمبر سریال+تحویل‌گیرنده+حالت. Gov-only registers get NO customer/payment sheet. Registers keep نمبر+تاریخ+اجراات+ثبت‌کننده+امضا; never erase a row — soft-delete حالت=حذف‌شده. Duplicate names: add ولد+نمبر تذکره. افغانی and دالر never summed together.
10. On SPEC ERRORS fix exactly what each error names (it quotes the correct term/formula) and retry, max 3; never fall back to manual tables. Report sheets + exact citations from the result; invent no addresses or values.
## Checks
- No forbidden term anywhere: بنزین فروشی, پمپ بنزین, بنزین (پطرول), داروخانه, رستوران, بیمارستان, دانشگاه, خودرو, تلفن همراه, مغازه, نام خانوادگی (تخلص).
- Every money heading says (افغانی) — or (افغانی/دالر) when the sheet mixes currencies, never one currency alone; every quantity heading names its unit.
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
