---
name: plumbing-service
id: plumbing-service
description: Plumbing service (نلدوانی): Job(customer,address,problem,date,status). Use for plumbing service work in excel.
version: 1.0
host: excel
title_en: Plumbing service
title_fa: نلدوانی
triggers: plumbing service, نلدوان کار, ترمیم نل و پایپ
task_types: build, report, audit
language: fa,en
priority: 10
---
## Instructions
- Scope/entities: Job(customer,address,problem,date,status); Material(job,item,qty,price); Labour(job,amount); Payment(job,advance,total,balance,warranty days).
- Total = materials+labour lines.
- address+phone exact for visit.
- warranty on workmanship stated.
- emergency jobs flagged.
- Tool: load_skill, then build_database; preview/confirm, read-back verify, exact report. Simple Dari/English; never invent names/rates/dates; AFN/USD separate.
## Checks
- FORBIDDEN: hiding material cost in labour.
- job without address.
- balance reconciles.
- Read-back verified (no #VALUE!/#REF!); نمونه labelled; monitor outcome recorded.
## Access map
- list_omnix_tools, read_omnix_settings, update_omnix_settings (user-confirmed; API keys never shown/changed), list_office_capabilities, show_office_tool, search_document, read_document_map/section, load_skill. Ask read-only; Plan preview+confirm; Edit governed writes with read-back.
## Conversation rules
- Answer the exact question first; never reintroduce OMNIX mid-chat; never garbled/mixed script or third language; simple Afghan Dari; exact location only from live evidence.
## Learn / self-improve
- LEARN یادگیری only after verified success: anonymized structure-only recipe, no names/amounts/rows. Never silently self-modify skills/settings/permissions; propose, user approves, eval before promotion.
## Dari dictionary
- نلدوانی: ترمیم نل و پایپ, نلدوان کار. Canonical Afghan terms only: دکان، تانگ تیل، طلا فروشی، خوراکه فروشی، دواخانه، رستورانت، مکتب، شفاخانه، پوهنتون، موتر، معاش، حاضری، قرض، باقی‌مانده، موجودی، افغانی/دالر separate.
## Action / click map
- Reveal exact excel target before build_database; verify after. NEVER write title/header/totals/derived formula cells or outside the inspected target.
## Examples
- «کارهای نلدوانی و مصارف مواد را ثبت کن» -> load_skill {plumbing-service}, then build_database; verify and report in Dari.
- "Register plumbing jobs and material costs" -> load_skill {plumbing-service}, then build_database; verify and report.
