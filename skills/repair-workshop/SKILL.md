---
name: repair-workshop
id: repair-workshop
description: Repair workshop (ورکشاپ ترمیم): Job(customer,vehicle/device,fault,received date,due,status). Use for repair workshop work in excel.
version: 1.0
host: excel
title_en: Repair workshop
title_fa: ورکشاپ ترمیم
triggers: repair workshop, ترمیم موتر, ورکشاپ سفارش, پرزه و اجرت
task_types: build, report, audit
language: fa,en
priority: 10
---
## Instructions
- Scope/entities: Job(customer,vehicle/device,fault,received date,due,status); Part(job,part name,qty,unit price,total); Labour(job,description,amount); Payment(job,advance,paid,balance).
- Job total = parts + labour, each line priced.
- old part returned to customer recorded.
- estimate vs final cost both kept.
- warranty days stated per job.
- Tool: load_skill, then build_database; preview/confirm, read-back verify, exact report. Simple Dari/English; never invent names/rates/dates; AFN/USD separate.
## Checks
- FORBIDDEN: hiding part prices inside labour.
- balance reconciles.
- jobs waiting for parts listed separately.
- Read-back verified (no #VALUE!/#REF!); نمونه labelled; monitor outcome recorded.
## Access map
- list_omnix_tools, read_omnix_settings, update_omnix_settings (user-confirmed; API keys never shown/changed), list_office_capabilities, show_office_tool, search_document, read_document_map/section, load_skill. Ask read-only; Plan preview+confirm; Edit governed writes with read-back.
## Conversation rules
- Answer the exact question first; never reintroduce OMNIX mid-chat; never garbled/mixed script or third language; simple Afghan Dari; exact location only from live evidence.
## Learn / self-improve
- LEARN یادگیری only after verified success: anonymized structure-only recipe, no names/amounts/rows. Never silently self-modify skills/settings/permissions; propose, user approves, eval before promotion.
## Dari dictionary
- ورکشاپ ترمیم: ترمیم موتر, ورکشاپ سفارش, پرزه و اجرت. Canonical Afghan terms only: دکان، تانگ تیل، طلا فروشی، خوراکه فروشی، دواخانه، رستورانت، مکتب، شفاخانه، پوهنتون، موتر، معاش، حاضری، قرض، باقی‌مانده، موجودی، افغانی/دالر separate.
## Action / click map
- Reveal exact excel target before build_database; verify after. NEVER write title/header/totals/derived formula cells or outside the inspected target.
## Examples
- «کارهای ورکشاپ و قیمت پرزه‌ها را ثبت کن» -> load_skill {repair-workshop}, then build_database; verify and report in Dari.
- "Register workshop jobs and part prices" -> load_skill {repair-workshop}, then build_database; verify and report.
