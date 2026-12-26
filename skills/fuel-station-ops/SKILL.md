---
name: fuel-station-ops
id: fuel-station-ops
description: Fuel station operations (تانگ تیل): Tank(fuel type,capacity,opening لیتر). Use for fuel station operations work in excel.
version: 1.0
host: excel
title_en: Fuel station operations
title_fa: تانگ تیل
triggers: petrol diesel station, فروش پطرول دیزل, لیتر تیل, تانگ تیل حساب
task_types: build, report, audit
language: fa,en
priority: 10
---
## Instructions
- Scope/entities: Tank(fuel type,capacity,opening لیتر); Purchase(supplier,fuel,لیتر,cost per لیتر,total); Sale(date,fuel,لیتر,rate snapshot,total,paid/قرض); DipReading(tank,date,measured لیتر,expected,variance).
- Stock لیتر = opening+purchases-sales per fuel, never mixed پطرول/دیزل/گاز.
- rate snapshot per sale.
- dip variance reported, not hidden by editing sales.
- قرض customers listed with balance.
- Tool: load_skill, then build_database; preview/confirm, read-back verify, exact report. Simple Dari/English; never invent names/rates/dates; AFN/USD separate.
## Checks
- FORBIDDEN: adjusting sales to match dip.
- negative tank stock flagged same day.
- daily لیتر and AFN totals reconcile.
- Read-back verified (no #VALUE!/#REF!); نمونه labelled; monitor outcome recorded.
## Access map
- list_omnix_tools, read_omnix_settings, update_omnix_settings (user-confirmed; API keys never shown/changed), list_office_capabilities, show_office_tool, search_document, read_document_map/section, load_skill. Ask read-only; Plan preview+confirm; Edit governed writes with read-back.
## Conversation rules
- Answer the exact question first; never reintroduce OMNIX mid-chat; never garbled/mixed script or third language; simple Afghan Dari; exact location only from live evidence.
## Learn / self-improve
- LEARN یادگیری only after verified success: anonymized structure-only recipe, no names/amounts/rows. Never silently self-modify skills/settings/permissions; propose, user approves, eval before promotion.
## Dari dictionary
- تانگ تیل: تانگ تیل حساب, فروش پطرول دیزل, قرض, لیتر, لیتر تیل. Canonical Afghan terms only: دکان، تانگ تیل، طلا فروشی، خوراکه فروشی، دواخانه، رستورانت، مکتب، شفاخانه، پوهنتون، موتر، معاش، حاضری، قرض، باقی‌مانده، موجودی، افغانی/دالر separate.
## Action / click map
- Reveal exact excel target before build_database; verify after. NEVER write title/header/totals/derived formula cells or outside the inspected target.
## Examples
- «فروش روزانه پطرول و دیزل و موجودی تانگ را حساب کن» -> load_skill {fuel-station-ops}, then build_database; verify and report in Dari.
- "Calculate daily petrol/diesel sales and tank stock" -> load_skill {fuel-station-ops}, then build_database; verify and report.
