using System;
using System.Collections.Generic;
using System.Linq;

namespace OMNIX.Core.Agent
{
    /// <summary>
    /// Host for quick-action chips. Deliberately separate from
    /// Context.HostType so this provider stays pure logic with no Office/UI
    /// dependency; the UI maps its host once, e.g.
    /// QuickActions.For(QuickActions.ParseHost(adapter.Host.ToString()), …).
    /// </summary>
    public enum QuickActionHost
    {
        Excel,
        Word,
        PowerPoint
    }

    /// <summary>One suggested-action chip: short label + the prompt it sends.</summary>
    public sealed class QuickAction
    {
        public string Id;            // stable kebab-case id, language-independent
        public string Label;         // short chip text (fa or en)
        public string Prompt;        // full prompt inserted/sent on tap
        public bool NeedsSelection;  // only offered when something is selected
    }

    /// <summary>
    /// Selection/host-aware suggested actions (Claude/Copilot-style chips) as a
    /// pure-logic provider. Given host + hasSelection + language it returns an
    /// ordered, capped list: selection actions first when the user has selected
    /// something, otherwise starter actions for that host. Rendering the chips
    /// is the UI's job; tapping a chip sends <see cref="QuickAction.Prompt"/>
    /// exactly as if the user typed it. fa/en only, short labels.
    /// </summary>
    public static class QuickActions
    {
        public const int MaxChips = 6;

        public static QuickActionHost ParseHost(string hostName)
        {
            // Trim first: "Word " must not fall through to the Excel chips.
            string name = (hostName ?? "").Trim();
            if (string.Equals(name, "Word", StringComparison.OrdinalIgnoreCase))
                return QuickActionHost.Word;
            if (string.Equals(name, "PowerPoint", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(name, "Power Point", StringComparison.OrdinalIgnoreCase))
                return QuickActionHost.PowerPoint;
            return QuickActionHost.Excel;
        }

        public static List<QuickAction> For(QuickActionHost host, bool hasSelection, bool persian)
        {
            var all = Catalog(host, persian);
            var ordered = hasSelection
                ? all.Where(a => a.NeedsSelection).Concat(all.Where(a => !a.NeedsSelection))
                : all.Where(a => !a.NeedsSelection);
            return ordered.Take(MaxChips).ToList();
        }

        private static QuickAction Chip(string id, bool needsSelection,
            string labelFa, string promptFa, string labelEn, string promptEn, bool persian)
        {
            return new QuickAction
            {
                Id = id,
                NeedsSelection = needsSelection,
                Label = persian ? labelFa : labelEn,
                Prompt = persian ? promptFa : promptEn
            };
        }

        private static List<QuickAction> Catalog(QuickActionHost host, bool fa)
        {
            switch (host)
            {
                case QuickActionHost.Word:
                    return new List<QuickAction>
                    {
                        Chip("rewrite-selection", true,
                            "بازنویسی کن", "این متن انتخاب‌شده را بهتر و روان‌تر بازنویسی کن.",
                            "Rewrite this", "Rewrite the selected text more clearly.", fa),
                        Chip("summarize-selection", true,
                            "خلاصه‌اش کن", "این متن انتخاب‌شده را در چند جمله خلاصه کن.",
                            "Summarize this", "Summarize the selected text in a few sentences.", fa),
                        Chip("formalize-selection", true,
                            "رسمی‌ترش کن", "این متن انتخاب‌شده را رسمی و اداری کن.",
                            "Make it formal", "Make the selected text formal and official.", fa),
                        Chip("fix-selection", true,
                            "غلط‌هایش را بگیر", "غلط‌های املایی و نگارشی این متن انتخاب‌شده را اصلاح کن.",
                            "Fix mistakes", "Fix the spelling and grammar of the selected text.", fa),
                        Chip("write-letter", false,
                            "نامه رسمی بنویس", "یک نامه رسمی اداری برایم بنویس؛ اول موضوع و گیرنده را بپرس.",
                            "Write a letter", "Write me a formal official letter; ask the subject and recipient first.", fa),
                        Chip("make-cv", false,
                            "خلص سوانح بساز", "برایم خلص سوانح (سی‌وی) بساز؛ اول نام، وظیفه، تجربه کاری و تحصیلاتم را بپرس و چیزی از خودت اضافه نکن.",
                            "Make my CV", "Make my CV; ask my name, profession, work experience and education first, and invent nothing.", fa),
                        Chip("write-inquiry", false,
                            "استعلام بنویس", "یک استعلام رسمی برایم بنویس؛ اول موضوع، اداره گیرنده، پرسش‌ها یا اجناس و مهلت جواب را بپرس و چیزی از خودت اضافه نکن.",
                            "Write an inquiry", "Write me an official inquiry; ask the subject, recipient, questions or items and reply deadline first, and invent nothing.", fa),
                        Chip("write-proposal", false,
                            "پیشنهاد رسمی بنویس", "یک پیشنهاد رسمی منظوری برایم بنویس؛ اول موضوع، مقام گیرنده و متن پیشنهاد را بپرس و چیزی از خودت اضافه نکن.",
                            "Write a proposal", "Write me an official approval proposal; ask the subject, approving authority and the proposal itself first, and invent nothing.", fa),
                        Chip("write-certificate", false,
                            "تقدیرنامه بنویس", "یک تقدیرنامه برایم بنویس؛ اول نام گیرنده، دلیل تقدیر و اداره اعطاکننده را بپرس و چیزی از خودت اضافه نکن.",
                            "Write a certificate", "Write me a certificate of appreciation; ask the recipient, the achievement and the awarding organization first, and invent nothing.", fa),
                        Chip("make-contract", false,
                            "قرارداد بساز", "یک قرارداد برایم بساز؛ اول طرفین، موضوع، مبلغ، مدت و شرایط را بپرس و چیزی از خودت اضافه نکن.",
                            "Make a contract", "Make me a contract; ask the parties, subject, amount, duration and terms first, and invent nothing.", fa),
                        Chip("summarize-document", false,
                            "سند را خلاصه کن", "این سند را خلاصه کن و نکته‌های مهمش را بگو.",
                            "Summarize document", "Summarize this document and list its key points.", fa),
                        Chip("add-headings", false,
                            "عنوان‌بندی کن", "برای این سند عنوان‌های مرتب و فهرست مطالب بساز.",
                            "Add headings", "Add tidy headings and a table of contents to this document.", fa),
                    };
                case QuickActionHost.PowerPoint:
                    return new List<QuickAction>
                    {
                        Chip("improve-slide", true,
                            "این اسلاید را بهتر کن", "این اسلاید انتخاب‌شده را از نظر متن و چیدمان بهتر کن.",
                            "Improve this slide", "Improve the selected slide's text and layout.", fa),
                        Chip("shorten-slide", true,
                            "متنش را کوتاه کن", "متن این اسلاید را کوتاه و نکته‌ای کن.",
                            "Shorten text", "Shorten this slide's text into clear bullet points.", fa),
                        Chip("speaker-notes", true,
                            "یادداشت سخنران", "برای این اسلاید یادداشت سخنران بنویس.",
                            "Speaker notes", "Write speaker notes for this slide.", fa),
                        Chip("new-presentation", false,
                            "ارائه جدید بساز", "یک ارائه جدید برایم بساز؛ اول موضوع و تعداد اسلاید را بپرس.",
                            "New presentation", "Make me a new presentation; ask the topic and slide count first.", fa),
                        Chip("title-slide", false,
                            "اسلاید عنوان بساز", "یک اسلاید عنوان زیبا برای این ارائه بساز.",
                            "Title slide", "Make a beautiful title slide for this presentation.", fa),
                        Chip("review-presentation", false,
                            "ارائه را بررسی کن", "این ارائه را بررسی کن و مشکل‌هایش را بگو.",
                            "Review presentation", "Review this presentation and tell me its problems.", fa),
                        Chip("notes-all-slides", false,
                            "یادداشت همه اسلایدها", "برای همه اسلایدها یادداشت سخنران اضافه کن.",
                            "Notes for all slides", "Add speaker notes to every slide.", fa),
                    };
                default: // Excel
                    return new List<QuickAction>
                    {
                        Chip("check-table", true,
                            "این جدول را بررسی کن", "این جدول انتخاب‌شده را بررسی کن؛ فرمول‌ها، مجموع‌ها و خطاها را چک کن و نشانی دقیق هر مشکل را بگو.",
                            "Check this table", "Check the selected table: verify formulas, totals and errors, and give the exact location of any problem.", fa),
                        Chip("explain-formula", true,
                            "فرمول را توضیح بده", "فرمول سلول انتخاب‌شده را ساده توضیح بده؛ از کدام سلول‌ها می‌خواند و چه حساب می‌کند؟",
                            "Explain formula", "Explain the selected cell's formula simply: which cells it reads and what it calculates.", fa),
                        Chip("sum-column", true,
                            "مجموع این ستون", "مجموع ستون انتخاب‌شده را حساب کن و در سلول زیر آن بنویس.",
                            "Sum this column", "Calculate the total of the selected column and write it below it.", fa),
                        Chip("report-from-table", true,
                            "از این جدول گزارش بساز", "از این جدول انتخاب‌شده یک شیت گزارش با مجموع‌ها و تعدادها بساز.",
                            "Report from table", "Build a summary sheet with totals and counts from the selected table.", fa),
                        Chip("build-school-db", false,
                            "دیتابیس مکتب بساز", "یک دیتابیس مکتب بساز: شاگردان، صنف‌ها، فیس و پرداخت‌ها، با گزارش کلی.",
                            "Build school database", "Build a school database: students, classes, fees and payments, with a summary.", fa),
                        Chip("build-shop-db", false,
                            "دیتابیس دکان بساز", "یک دیتابیس دکان بساز: اجناس، فروش، خرید و موجودی، با گزارش کلی.",
                            "Build shop database", "Build a shop database: products, sales, purchases and stock, with a summary.", fa),
                        Chip("new-table", false,
                            "جدول جدید بساز", "یک جدول جدید برایم بساز؛ اول بگو چه ستون‌هایی لازم است.",
                            "New table", "Make me a new table; first ask which columns I need.", fa),
                        Chip("check-sheet", false,
                            "این شیت را بررسی کن", "این شیت را بررسی کن؛ فرمول‌ها و خطاها را چک کن و نشانی دقیق هر مشکل را بگو.",
                            "Check this sheet", "Check this sheet: verify formulas and errors, and give the exact location of any problem.", fa),
                    };
            }
        }
    }
}
