---
name: excel-formulas
id: excel-formulas
description: Write, fix or explain Excel formulas and totals. Use when the user asks for a formula, sum, average, percentage, lookup or calculation in a sheet.
version: 1.0.0
host: excel
title_en: Excel formulas
title_fa: فرمول‌های اکسل
triggers: formula, فرمول, sum, مجموع, average, اوسط, percentage, فیصدی, lookup, محاسبه, calculate, total, جمع
task_types: formula, calculate, explain-formula
language: fa,en
priority: 20
---
## Instructions
1. Read the actual cells first; derive every reference from the inspected layout, never from a guessed row or column.
2. Derived values are always formulas, never typed results, so the sheet recalculates when inputs change.
3. Prefer widely supported functions (SUM, SUMIFS, COUNTIF, IFERROR, INDEX/MATCH) over newer ones (XLOOKUP, FILTER) unless the user asks.
4. Put rates and constants in a labelled input cell and reference it; do not bury magic numbers inside formulas.
5. Guard division and lookups (IFERROR) so empty rows show blank or 0, not an error.
6. Explain a formula in the user's language, naming the real cells it reads.
## Checks
- Formula cell contains a formula, not a pasted value.
- Computed result matches an independent hand calculation on the sample rows.
- No #DIV/0!, #REF!, #VALUE! or #NAME? anywhere in the new range.
- Copying the formula down keeps correct relative/absolute references.
- Money cells show AFN-friendly number format; percentages show %.
## Examples
- «مجموع فروش را حساب کن» with amounts in F5:F104 -> =SUM(F5:F104), then verify against two sample rows by hand.
- Balance per row: fee in D, paid in E -> =D5-E5 filled down, never a typed remainder.
