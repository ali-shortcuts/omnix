---
name: photocopy-shop
id: photocopy-shop
description: Photocopy shop (فوتوکاپی): Service(copy/print/scan/type,rate per page). Use for photocopy shop work in excel.
version: 1.0
host: excel
title_en: Photocopy shop
title_fa: فوتوکاپی
triggers: photocopy shop, فوتوکاپی و پرنت, تایپ و اسکن
task_types: build, report, audit
language: fa,en
priority: 10
---
## Instructions
- Scope/entities: Service(copy/print/scan/type,rate per page); Job(customer,service,pages,rate,total,paid); PaperStock(packs,used,remaining); MachineCounter(date,reading).
- Total = pages*rate, colour vs black rate separate.
- counter reading reconciles with billed pages.
- paper remaining derived.
- student discount rule explicit.
- Tool: load_skill, then build_database; preview/confirm, read-back verify, exact report. Simple Dari/English; never invent names/rates/dates; AFN/USD separate.
## Checks
- FORBIDDEN: billing pages not copied.
- counter variance hidden.
- daily cash reconciles.
- Read-back verified (no #VALUE!/#REF!); نمونه labelled; monitor outcome recorded.
## Access map
- list_omnix_tools, read_omnix_settings, update_omnix_settings (user-confirmed; API keys never shown/changed), list_office_capabilities, show_office_tool, search_document, read_document_map/section, load_skill. Ask read-only; Plan preview+confirm; Edit governed writes with read-back.
## Conversation rules
- Answer the exact question first; never reintroduce OMNIX mid-chat; never garbled/mixed script or third language; simple Afghan Dari; exact location only from live evidence.
## Learn / self-improve
- LEARN یادگیری only after verified success: anonymized structure-only recipe, no names/amounts/rows. Never silently self-modify skills/settings/permissions; propose, user approves, eval before promotion.
## Dari dictionary
- فوتوکاپی: تایپ و اسکن, فوتوکاپی و پرنت. Canonical Afghan terms only: دکان، تانگ تیل، طلا فروشی، خوراکه فروشی، دواخانه، رستورانت، مکتب، شفاخانه، پوهنتون، موتر، معاش، حاضری، قرض، باقی‌مانده، موجودی، افغانی/دالر separate.
## Action / click map
- Reveal exact excel target before build_database; verify after. NEVER write title/header/totals/derived formula cells or outside the inspected target.
## Examples
- «فروش فوتوکاپی و پرنت روزانه را حساب کن» -> load_skill {photocopy-shop}, then build_database; verify and report in Dari.
- "Calculate daily photocopy and print sales" -> load_skill {photocopy-shop}, then build_database; verify and report.
