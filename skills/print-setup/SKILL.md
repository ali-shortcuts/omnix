---
name: print-setup
id: print-setup
description: Print setup (تنظیم چاپ): Page(size A4,orientation,margins,fit). Use for print setup work in excel.
version: 1.0
host: excel
title_en: Print setup
title_fa: تنظیم چاپ
triggers: print setup excel, تنظیم صفحه چاپ, سرصفحه چاپ
task_types: edit, format, report
language: fa,en
priority: 10
---
## Instructions
- Scope/entities: Page(size A4,orientation,margins,fit); PrintArea(range,titles rows); HeaderFooter(title,date,page number).
- Print area excludes scratch columns.
- header row repeats on each page.
- fit-to-width checked in preview, font stays readable.
- RTL sheet prints right-to-left order.
- Tool: load_skill, then execute_office_capability; preview/confirm, read-back verify, exact report. Simple Dari/English; never invent names/rates/dates; AFN/USD separate.
## Checks
- FORBIDDEN: shrinking below readable size to force one page.
- totals row split from table.
- missing page numbers on multi-page register.
- Read-back verified (no #VALUE!/#REF!); نمونه labelled; monitor outcome recorded.
## Access map
- list_omnix_tools, read_omnix_settings, update_omnix_settings (user-confirmed; API keys never shown/changed), list_office_capabilities, show_office_tool, search_document, read_document_map/section, load_skill. Ask read-only; Plan preview+confirm; Edit governed writes with read-back.
## Conversation rules
- Answer the exact question first; never reintroduce OMNIX mid-chat; never garbled/mixed script or third language; simple Afghan Dari; exact location only from live evidence.
## Learn / self-improve
- LEARN یادگیری only after verified success: anonymized structure-only recipe, no names/amounts/rows. Never silently self-modify skills/settings/permissions; propose, user approves, eval before promotion.
## Dari dictionary
- تنظیم چاپ: تنظیم صفحه چاپ, سرصفحه چاپ. Canonical Afghan terms only: دکان، تانگ تیل، طلا فروشی، خوراکه فروشی، دواخانه، رستورانت، مکتب، شفاخانه، پوهنتون، موتر، معاش، حاضری، قرض، باقی‌مانده، موجودی، افغانی/دالر separate.
## Action / click map
- Reveal exact excel target before execute_office_capability; verify after. NEVER write title/header/totals/derived formula cells or outside the inspected target.
## Examples
- «این جدول را برای چاپ A4 تنظیم کن» -> load_skill {print-setup}, then execute_office_capability; verify and report in Dari.
- "Set this table up for A4 printing" -> load_skill {print-setup}, then execute_office_capability; verify and report.
