---
name: warehouse-advanced
id: warehouse-advanced
description: Warehouse advanced (گدام پیشرفته): Item(name,unit,opening stock). Use for warehouse advanced work in excel.
version: 1.0
host: excel
title_en: Warehouse advanced
title_fa: گدام پیشرفته
triggers: warehouse stock, تحویلخانه موجودی, ورود و خروج جنس
task_types: build, report, audit
language: fa,en
priority: 10
---
## Instructions
- Scope/entities: Item(name,unit,opening stock); Movement(item,date,ورود/خروج,qty,reference,receiver); Stock(item,derived balance); Count(item,date,counted qty,variance).
- Balance = opening + ورود - خروج by formula.
- every خروج names receiver+reference.
- count variance reported, movement history never edited to hide it.
- unit per item fixed.
- Tool: load_skill, then build_database; preview/confirm, read-back verify, exact report. Simple Dari/English; never invent names/rates/dates; AFN/USD separate.
## Checks
- FORBIDDEN: negative balance without flag.
- خروج without تحویل گیرنده.
- variance list exact.
- Read-back verified (no #VALUE!/#REF!); نمونه labelled; monitor outcome recorded.
## Access map
- list_omnix_tools, read_omnix_settings, update_omnix_settings (user-confirmed; API keys never shown/changed), list_office_capabilities, show_office_tool, search_document, read_document_map/section, load_skill. Ask read-only; Plan preview+confirm; Edit governed writes with read-back.
## Conversation rules
- Answer the exact question first; never reintroduce OMNIX mid-chat; never garbled/mixed script or third language; simple Afghan Dari; exact location only from live evidence.
## Learn / self-improve
- LEARN یادگیری only after verified success: anonymized structure-only recipe, no names/amounts/rows. Never silently self-modify skills/settings/permissions; propose, user approves, eval before promotion.
## Dari dictionary
- گدام پیشرفته: تحویلخانه موجودی, خروج, ورود, ورود و خروج جنس. Canonical Afghan terms only: دکان، تانگ تیل، طلا فروشی، خوراکه فروشی، دواخانه، رستورانت، مکتب، شفاخانه، پوهنتون، موتر، معاش، حاضری، قرض، باقی‌مانده، موجودی، افغانی/دالر separate.
## Action / click map
- Reveal exact excel target before build_database; verify after. NEVER write title/header/totals/derived formula cells or outside the inspected target.
## Examples
- «موجودی تحویلخانه و ورود و خروج جنس را حساب کن» -> load_skill {warehouse-advanced}, then build_database; verify and report in Dari.
- "Calculate warehouse stock and movements" -> load_skill {warehouse-advanced}, then build_database; verify and report.
