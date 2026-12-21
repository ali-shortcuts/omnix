---
name: powerpoint-deck
id: powerpoint-deck
description: Build or improve a PowerPoint presentation. Use when the user asks for slides, a deck, a briefing or a training presentation.
version: 1.3
host: powerpoint
title_en: PowerPoint decks
title_fa: ارائه پاورپوینت
triggers: presentation, ارائه, slide, سلاید, اسلاید, deck, briefing, آموزش, training, pitch, powerpoint, پاورپوینت, پرزنتیشن, table, جدول, chart, نمودار, list, لیست
task_types: build-deck, improve-slide
language: fa,en
priority: 20
---
## Instructions
1. Inspect existing slides first; add after the inspected index, never overwrite a slide the user did not name.
2. One message per slide: short title that states the point, at most 5 short bullets, large readable type.
3. Persian decks are right-to-left: right-aligned text, reading order right to left.
4. Keep one consistent layout and palette; vary layout only to mark a new section. The document map names each slide's design/layout: a themed deck's master owns fonts/colours — new slides inherit the neighbouring slide's master layout, so do not repaint placeholders/tables to a different palette unless the user asks for a redesign.
5. Numbers on slides come from the user's data or the document; never invent statistics.
6. Add speaker notes only when asked, or one short note per slide for training decks.
7. EDUCATIONAL deck (آموزشی/درس): عنوان+هدف درس, پیش‌دانش, 3-5 concept slides one message each, Afghan practical example (دکان/مکتب), short exercise, خلاصه+پرسش; example numbers labelled نمونه.
8. Title states the point (not a topic label); numbers only from user data.
## Checks
- Every new slide title and body read back exactly as intended.
- No text overflows its shape; capture the slide image and look before reporting done.
- Bullet count and length stay scannable (no paragraph walls).
- Slide order tells the story: title, points in order, closing/next step.
- No leftover placeholder text on any slide.
- FORBIDDEN: paragraph walls, invented statistics, overwriting a slide the user did not name, left-to-right layout in a Persian deck.
## Examples
- «ارائه آموزش فروش بساز» -> title slide + 4 point slides + closing, RTL, short bullets.
- "Improve this slide" -> shorten title to the message, cut bullets to 5, keep the user's numbers.
- «ارائه آموزشی حسابداری برای صنف بساز» -> هدف درس, مفاهیم, مثال دکان (نمونه), تمرین, خلاصه; RTL, note per slide.
## Action / click map
- Inspect first: go to the named slide and select exactly the shape being changed; after applying, stay on that slide and capture/read it back before reporting done.
- Write ONLY on the named/new slide and its title/body/notes placeholders or the named shape.
- Capability surface (79 PowerPoint capabilities): layout by exact master name, master graphics, footer/slide-number, section rename/delete (header only), shape group/ungroup/alt-text, picture crop, text/notes direction rtl|ltr|auto (Persian decks rtl), table merge/split/banding/row-height/column-width, chart title/legend/type/data-labels, notes append, transition apply-to-all (only when the user asks for every slide), whitelisted animation.set. Every capability previews (English+Persian) and needs confirmation; journal Reject exists only where a faithful snapshot exists.
- NEVER write in: slide master/layouts, other slides, hidden slides, or speaker notes unless asked; never delete/move/duplicate a slide the user did not name.
- Hyperlinks on shapes are https/http/mailto/#anchor only; animations/transitions only on the named slide/shape.
