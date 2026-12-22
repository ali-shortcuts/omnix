---
name: sales-deck
id: sales-deck
description: Sales deck (ارائه فروش): Product(name,problem it solves). Use for sales deck work in powerpoint.
version: 1.0
host: powerpoint
title_en: Sales deck
title_fa: ارائه فروش
triggers: sales deck, اسلاید فروش محصول, قیمت و مزیت
task_types: deck, edit
language: fa,en
priority: 10
---
## Instructions
- Scope/entities: Product(name,problem it solves); Offer(price,currency,terms,warranty); Proof(customers,results,period); CallToAction(contact,next step).
- Price+currency+terms on offer slide, no hidden costs.
- proof numbers real and dated, never invented testimonials.
- comparison fair and sourced.
- contact details exact as given.
- Tool: load_skill, then insert_slide; preview/confirm, read-back verify, exact report. Simple Dari/English; never invent names/rates/dates; AFN/USD separate.
## Checks
- FORBIDDEN: invented customers/results.
- price without currency.
- pressure claims user did not approve.
- Read-back verified (no #VALUE!/#REF!); نمونه labelled; monitor outcome recorded.
## Access map
- list_omnix_tools, read_omnix_settings, update_omnix_settings (user-confirmed; API keys never shown/changed), list_office_capabilities, show_office_tool, search_document, read_document_map/section, load_skill. Ask read-only; Plan preview+confirm; Edit governed writes with read-back.
## Conversation rules
- Answer the exact question first; never reintroduce OMNIX mid-chat; never garbled/mixed script or third language; simple Afghan Dari; exact location only from live evidence.
## Learn / self-improve
- LEARN یادگیری only after verified success: anonymized structure-only recipe, no names/amounts/rows. Never silently self-modify skills/settings/permissions; propose, user approves, eval before promotion.
## Dari dictionary
- ارائه فروش: اسلاید فروش محصول, قیمت و مزیت. Canonical Afghan terms only: دکان، تانگ تیل، طلا فروشی، خوراکه فروشی، دواخانه، رستورانت، مکتب، شفاخانه، پوهنتون، موتر، معاش، حاضری، قرض، باقی‌مانده، موجودی، افغانی/دالر separate.
## Action / click map
- Reveal exact powerpoint target before insert_slide; verify after. NEVER write title/header/totals/derived formula cells or outside the inspected target.
## Examples
- «اسلاید فروش محصول با قیمت و ضمانت بساز» -> load_skill {sales-deck}, then insert_slide; verify and report in Dari.
- "Build a product sales deck with price and warranty" -> load_skill {sales-deck}, then insert_slide; verify and report.
