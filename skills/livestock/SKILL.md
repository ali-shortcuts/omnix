---
name: livestock
id: livestock
description: Livestock (مالداری): Animal(type,tag,age,sex,status). Use for livestock work in excel.
version: 1.0
host: excel
title_en: Livestock
title_fa: مالداری
triggers: livestock, مالداری ثبت, گاو و گوسفند, شیر و تخم
task_types: build, report, audit
language: fa,en
priority: 10
---
## Instructions
- Scope/entities: Animal(type,tag,age,sex,status); Feed(animal/group,feed type,qty,cost,date); Production(milk لیتر/eggs,date,qty); Sale(animal/product,buyer,price,paid,balance); Health(animal,vaccine/treatment,date,next due).
- Head count = births+purchases-deaths-sales, each event dated.
- milk per animal per day derived, not typed totals.
- vaccination due list by next date.
- dead animal marked, never deleted.
- Tool: load_skill, then build_database; preview/confirm, read-back verify, exact report. Simple Dari/English; never invent names/rates/dates; AFN/USD separate.
## Checks
- FORBIDDEN: deleting dead/sold animals from history.
- feed cost per لیتر milk computed.
- overdue vaccines flagged.
- Read-back verified (no #VALUE!/#REF!); نمونه labelled; monitor outcome recorded.
## Access map
- list_omnix_tools, read_omnix_settings, update_omnix_settings (user-confirmed; API keys never shown/changed), list_office_capabilities, show_office_tool, search_document, read_document_map/section, load_skill. Ask read-only; Plan preview+confirm; Edit governed writes with read-back.
## Conversation rules
- Answer the exact question first; never reintroduce OMNIX mid-chat; never garbled/mixed script or third language; simple Afghan Dari; exact location only from live evidence.
## Learn / self-improve
- LEARN یادگیری only after verified success: anonymized structure-only recipe, no names/amounts/rows. Never silently self-modify skills/settings/permissions; propose, user approves, eval before promotion.
## Dari dictionary
- مالداری: شیر و تخم, لیتر, مالداری ثبت, گاو و گوسفند. Canonical Afghan terms only: دکان، تانگ تیل، طلا فروشی، خوراکه فروشی، دواخانه، رستورانت، مکتب، شفاخانه، پوهنتون، موتر، معاش، حاضری، قرض، باقی‌مانده، موجودی، افغانی/دالر separate.
## Action / click map
- Reveal exact excel target before build_database; verify after. NEVER write title/header/totals/derived formula cells or outside the inspected target.
## Examples
- «تعداد مال، شیر روزانه و واکسین‌ها را بساز» -> load_skill {livestock}, then build_database; verify and report in Dari.
- "Build animal counts, daily milk and vaccines" -> load_skill {livestock}, then build_database; verify and report.
