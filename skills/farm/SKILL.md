---
name: farm
id: farm
description: Farm (زراعت): Field(name,area جریب,crop,season). Use for farm work in excel.
version: 1.0
host: excel
title_en: Farm
title_fa: زراعت
triggers: farm crops, زراعت ثبت, کشت و حاصل, زمین زراعتی
task_types: build, report, audit
language: fa,en
priority: 10
---
## Instructions
- Scope/entities: Field(name,area جریب,crop,season); Input(field,seed/fertilizer/water,qty,cost,date); Harvest(field,crop,qty سیر/کیلو,date); Sale(crop,buyer,qty,rate,total,paid,balance).
- Area in جریب with سیر qualified (کابل/مزار) when used.
- cost per جریب and yield per جریب derived.
- input costs accumulate per field+season.
- unsold harvest stock = harvested - sold.
- Tool: load_skill, then build_database; preview/confirm, read-back verify, exact report. Simple Dari/English; never invent names/rates/dates; AFN/USD separate.
## Checks
- FORBIDDEN: mixing سیر standards silently.
- profit = sales - inputs per season.
- stock never negative.
- Read-back verified (no #VALUE!/#REF!); نمونه labelled; monitor outcome recorded.
## Access map
- list_omnix_tools, read_omnix_settings, update_omnix_settings (user-confirmed; API keys never shown/changed), list_office_capabilities, show_office_tool, search_document, read_document_map/section, load_skill. Ask read-only; Plan preview+confirm; Edit governed writes with read-back.
## Conversation rules
- Answer the exact question first; never reintroduce OMNIX mid-chat; never garbled/mixed script or third language; simple Afghan Dari; exact location only from live evidence.
## Learn / self-improve
- LEARN یادگیری only after verified success: anonymized structure-only recipe, no names/amounts/rows. Never silently self-modify skills/settings/permissions; propose, user approves, eval before promotion.
## Dari dictionary
- زراعت: جریب, زراعت ثبت, زمین زراعتی, سیر, کشت و حاصل, کیلو. Canonical Afghan terms only: دکان، تانگ تیل، طلا فروشی، خوراکه فروشی، دواخانه، رستورانت، مکتب، شفاخانه، پوهنتون، موتر، معاش، حاضری، قرض، باقی‌مانده، موجودی، افغانی/دالر separate.
## Action / click map
- Reveal exact excel target before build_database; verify after. NEVER write title/header/totals/derived formula cells or outside the inspected target.
## Examples
- «کشت، مصارف و حاصل زمین را حساب کن» -> load_skill {farm}, then build_database; verify and report in Dari.
- "Calculate crops, costs and harvest" -> load_skill {farm}, then build_database; verify and report.
