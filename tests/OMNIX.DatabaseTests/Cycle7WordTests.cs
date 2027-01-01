using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Agent;
using OMNIX.Core.Agent.Database;
using OMNIX.Core.Tools;

// Cycle7 Word lane: dedicated استعلام (document.template_inquiry) and
// پیشنهاد منظوری (document.template_proposal) templates, following the
// خلص سوانح CV pattern — fa RTL / en LTR, placeholders never invented,
// journal-reversible, routed from Dari/English/Pashto phrases.
internal static class Cycle7WordTests
{
    private static bool Throws(Action action)
    {
        try { action(); return false; }
        catch (ArgumentException) { return true; }
        catch (InvalidOperationException) { return true; }
    }

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppDomain.CurrentDomain.BaseDirectory);
        while (dir != null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "OMNIX.sln")))
                return dir.FullName;
            dir = dir.Parent;
        }
        string cwd = Directory.GetCurrentDirectory();
        return File.Exists(Path.Combine(cwd, "OMNIX.sln")) ? cwd : null;
    }

    private static string Read(string root, string relative)
    {
        string path = Path.Combine(root,
            relative.Replace('/', Path.DirectorySeparatorChar));
        return File.Exists(path) ? File.ReadAllText(path) : string.Empty;
    }

    public static void Run(Action<bool, string> check)
    {
        // --- whitelist / journal / dispatch ---
        foreach (string id in new[]
            { "document.template_inquiry", "document.template_proposal" })
        {
            check(WordLane.IsLaneCapability(id) &&
                  WordLane.IsLaneCapability(id.ToUpperInvariant()),
                "cycle7 word whitelisted " + id);
            check(WordLane.JournalReversible(id),
                "cycle7 word journal-reversible " + id);
        }

        // --- استعلام قیمت, fa RTL, items + questions + deadline ---
        var inquiry = WordLane.PlanInquiry(JObject.Parse(
            "{\"language\":\"fa\",\"organization\":\"ریاست معارف کابل\"," +
            "\"to\":\"شرکت تجارتی نور\",\"subject\":\"استعلام قیمت قرطاسیه\"," +
            "\"body\":\"خواهشمندیم نرخ اجناس ذیل را ارسال فرمایید.\"," +
            "\"questions\":[\"آیا تحویلی شامل قیمت است؟\"]," +
            "\"items\":[{\"name\":\"کاغذ A4\",\"quantity\":\"۱۰۰ بندل\"," +
            "\"specification\":\"۸۰ گرام\"},\"قلم خودکار\"]," +
            "\"replyBy\":\"1404/09/30\",\"attachments\":[\"لیست اجناس\"]}"));
        check(inquiry.Persian &&
              inquiry.CapabilityId == "document.template_inquiry",
            "cycle7 inquiry fa RTL plan");
        check(inquiry.Paragraphs[0].Text == "ریاست معارف کابل" &&
              inquiry.Paragraphs[1].Text == "استعلام",
            "cycle7 inquiry سربرگ + استعلام heading");
        check(inquiry.JoinedText.Contains("نمبر مکتوب: [نمبر مکتوب]") &&
              inquiry.JoinedText.Contains("تاریخ: [تاریخ جلالی]") &&
              inquiry.JoinedText.Contains("به: شرکت تجارتی نور") &&
              inquiry.JoinedText.Contains("موضوع: استعلام قیمت قرطاسیه"),
            "cycle7 inquiry head placeholders, never invented");
        check(inquiry.JoinedText.Contains("پرسش‌ها:") &&
              inquiry.JoinedText.Contains(
                  "۱. آیا تحویلی شامل قیمت است؟"),
            "cycle7 inquiry questions numbered in Dari digits");
        check(inquiry.JoinedText.Contains("اجناس/خدمات مورد استعلام:") &&
              inquiry.JoinedText.Contains(
                  "۱. کاغذ A4 — مقدار: ۱۰۰ بندل، مشخصات: ۸۰ گرام") &&
              inquiry.JoinedText.Contains("۲. قلم خودکار"),
            "cycle7 inquiry items keep مقدار/مشخصات verbatim");
        check(inquiry.JoinedText.Contains("مهلت جواب: 1404/09/30") &&
              inquiry.JoinedText.Contains("[امضا و مهر]") &&
              inquiry.JoinedText.Contains("ضمایم:"),
            "cycle7 inquiry deadline + signature + attachments");
        check(inquiry.Placeholders.Contains("[نمبر مکتوب]") &&
              inquiry.Placeholders.Contains("[تاریخ جلالی]") &&
              inquiry.Placeholders.Contains("[امضا و مهر]") &&
              !inquiry.Placeholders.Contains("[مهلت جواب]"),
            "cycle7 inquiry placeholders listed exactly");

        // Missing deadline stays a listed placeholder.
        var noDeadline = WordLane.PlanTemplate(
            "document.template_inquiry", JObject.Parse(
            "{\"subject\":\"معلومات حاضری\"," +
            "\"questions\":[\"حاضری ماه حمل چند نفر بود؟\"]}"));
        check(noDeadline.JoinedText.Contains("مهلت جواب: [مهلت جواب]") &&
              noDeadline.Placeholders.Contains("[مهلت جواب]") &&
              noDeadline.Placeholders.Contains("[مرسل‌الیه]"),
            "cycle7 inquiry missing deadline/recipient placeholders");

        // English inquiry is LTR with English labels.
        var inquiryEn = WordLane.PlanInquiry(JObject.Parse(
            "{\"language\":\"en\",\"organization\":\"Kabul Education\"," +
            "\"subject\":\"Price inquiry: laptops\"," +
            "\"items\":[{\"name\":\"Laptop\",\"quantity\":\"10\"}]," +
            "\"replyBy\":\"2027-01-15\"}"));
        check(!inquiryEn.Persian &&
              inquiryEn.JoinedText.Contains("Inquiry") &&
              inquiryEn.JoinedText.Contains(
                  "1. Laptop - quantity: 10") &&
              inquiryEn.JoinedText.Contains("Reply by: 2027-01-15") &&
              inquiryEn.JoinedText.Contains("[Signature and stamp]"),
            "cycle7 inquiry en LTR plan");

        // Inquiry refusals: nothing asked, unknown/duplicate keys,
        // bad or backwards deadline, nameless item.
        check(Throws(() => WordLane.PlanInquiry(JObject.Parse(
                "{\"subject\":\"استعلام\"}"))),
            "cycle7 inquiry with nothing asked refused");
        check(Throws(() => WordLane.PlanInquiry(JObject.Parse(
                "{\"subject\":\"x\",\"body\":\"y\",\"deadline\":\"z\"}"))),
            "cycle7 inquiry unknown key refused");
        check(Throws(() => WordLane.PlanInquiry(JObject.Parse(
                "{\"subject\":\"x\",\"Subject\":\"y\",\"body\":\"z\"}"))),
            "cycle7 inquiry duplicate case key refused");
        check(Throws(() => WordLane.PlanInquiry(JObject.Parse(
                "{\"subject\":\"x\",\"body\":\"y\"," +
                "\"replyBy\":\"tomorrow\"}"))),
            "cycle7 inquiry free-text deadline refused");
        check(Throws(() => WordLane.PlanInquiry(JObject.Parse(
                "{\"subject\":\"x\",\"body\":\"y\"," +
                "\"date\":\"1404/09/30\",\"replyBy\":\"1404/09/01\"}"))),
            "cycle7 inquiry deadline before date refused");
        check(Throws(() => WordLane.PlanInquiry(JObject.Parse(
                "{\"subject\":\"x\",\"items\":[{\"quantity\":\"5\"}]}"))),
            "cycle7 inquiry item without name refused");
        check(Throws(() => WordLane.PlanInquiry(JObject.Parse(
                "{\"subject\":\"x\",\"items\":[{\"name\":\"y\"," +
                "\"price\":\"100\"}]}"))),
            "cycle7 inquiry item unknown key refused");

        // --- پیشنهاد منظوری, fa RTL, numbered points + cost ---
        var proposal = WordLane.PlanProposal(JObject.Parse(
            "{\"language\":\"fa\",\"organization\":\"مدیریت مکتب\"," +
            "\"to\":\"ریاست معارف\",\"subject\":\"خرید موتر برای مکتب\"," +
            "\"background\":\"مکتب موتر ندارد.\"," +
            "\"proposal\":[\"خرید یک عراده موتر\",\"تخصیص بودجه تیل\"]," +
            "\"justification\":\"رفت‌وآمد شاگردان آسان می‌شود.\"," +
            "\"cost\":\"۵۰۰٬۰۰۰ افغانی\"," +
            "\"from\":\"احمد — مدیر مکتب\"}"));
        check(proposal.Persian &&
              proposal.CapabilityId == "document.template_proposal",
            "cycle7 proposal fa RTL plan");
        check(proposal.Paragraphs[1].Text == "پیشنهاد" &&
              proposal.JoinedText.Contains("به مقام: ریاست معارف") &&
              proposal.JoinedText.Contains("موضوع: خرید موتر برای مکتب"),
            "cycle7 proposal heading + مقام + موضوع");
        check(proposal.JoinedText.Contains("شرح موضوع:") &&
              proposal.JoinedText.Contains("۱. خرید یک عراده موتر") &&
              proposal.JoinedText.Contains("۲. تخصیص بودجه تیل") &&
              proposal.JoinedText.Contains("دلیل و فایده:"),
            "cycle7 proposal background + numbered points");
        check(proposal.JoinedText.Contains(
                  "مبلغ مورد نیاز: ۵۰۰٬۰۰۰ افغانی") &&
              proposal.JoinedText.Contains("منظوری آن را صادر فرمایید") &&
              proposal.JoinedText.Contains(
                  "منظوری مقام: [منظوری و امضا]"),
            "cycle7 proposal user amount + منظوری block");
        check(proposal.Placeholders.Contains("[منظوری و امضا]") &&
              proposal.Placeholders.Contains("[امضا و مهر]") &&
              !proposal.Placeholders.Contains(
                  "[نام و وظیفهٔ پیشنهاددهنده]"),
            "cycle7 proposal placeholders listed exactly");

        // English single-text proposal: no invented amount line.
        var proposalEn = WordLane.PlanTemplate(
            "document.template_proposal", JObject.Parse(
            "{\"language\":\"en\",\"subject\":\"Hire a guard\"," +
            "\"proposal\":\"Hire one night guard for the school.\"}"));
        check(!proposalEn.Persian &&
              proposalEn.JoinedText.Contains("To: [Approving authority]") &&
              proposalEn.JoinedText.Contains(
                  "Hire one night guard for the school.") &&
              !proposalEn.JoinedText.Contains("Amount required") &&
              proposalEn.JoinedText.Contains(
                  "Approval: [Approval and signature]"),
            "cycle7 proposal en LTR, amount never invented");

        // Proposal refusals: no proposal text, unknown key.
        check(Throws(() => WordLane.PlanProposal(JObject.Parse(
                "{\"subject\":\"پیشنهاد\"}"))),
            "cycle7 proposal with no proposal refused");
        check(Throws(() => WordLane.PlanProposal(JObject.Parse(
                "{\"subject\":\"x\",\"proposal\":\"y\"," +
                "\"amount\":\"100\"}"))),
            "cycle7 proposal unknown key refused (cost, not amount)");

        // --- preview naming + placeholder disclosure ---
        string inquiryPreview = WordLane.PreviewText(
            "document.template_inquiry", JObject.Parse(
            "{\"subject\":\"استعلام قیمت\",\"body\":\"نرخ را بفرستید.\"}"));
        check(inquiryPreview.Contains("official inquiry (استعلام)") &&
              inquiryPreview.Contains("[مهلت جواب]") &&
              inquiryPreview.Contains("Journal Reject"),
            "cycle7 inquiry preview names kind + placeholders");
        string proposalPreview = WordLane.PreviewText(
            "DOCUMENT.TEMPLATE_PROPOSAL", JObject.Parse(
            "{\"subject\":\"خرید کتاب\",\"proposal\":\"خرید ۱۰۰ جلد کتاب\"}"));
        check(proposalPreview.Contains("official proposal (پیشنهاد)") &&
              proposalPreview.Contains("[منظوری و امضا]"),
            "cycle7 proposal preview names kind + placeholders");

        // --- routing: Dari / English / Pashto phrases ---
        var packs = new List<SkillPack>
        {
            new SkillPack { Id = "word-document",
                Host = SkillHost.Word, Version = "1.4" },
            new SkillPack { Id = "proposal-writing",
                Host = SkillHost.Word, Version = "1.0" },
            new SkillPack { Id = "cv-resume",
                Host = SkillHost.Word, Version = "1.0" }
        };
        foreach (string phrase in new[]
            { "استعلام قیمت برای قرطاسیه بنویس",
              "یک استعلام رسمی به ریاست معارف بنویس",
              "price inquiry for stationery",
              "RFQ for laptops",
              "پیشنهاد رسمی منظوری بنویس",
              "پیشنهاد منظوری خرید موتر",
              "وړاندیزلیک جوړ کړه",
              "official proposal to the director" })
        {
            var routed = SkillSelector.Select(
                packs, SkillHost.Word, phrase);
            check(routed.Count > 0 && routed[0].Id == "word-document",
                "cycle7 routes word-document: " + phrase);
        }
        check(DariLexicon.NormalizeHeading("استعلام") == "استعلام" &&
              DariLexicon.NormalizeHeading("نرخ‌گیری") == "استعلام قیمت",
            "cycle7 lexicon استعلام canonical");

        // --- quick-action chips, fa + en ---
        check(QuickActions.For(QuickActionHost.Word, false, true)
                .Any(a => a.Id == "write-inquiry" &&
                     a.Label.Contains("استعلام")) &&
              QuickActions.For(QuickActionHost.Word, false, true)
                .Any(a => a.Id == "write-proposal" &&
                     a.Label.Contains("پیشنهاد")),
            "cycle7 Word chips offer استعلام/پیشنهاد (fa)");
        check(QuickActions.For(QuickActionHost.Word, false, false)
                .Any(a => a.Id == "write-inquiry") &&
              QuickActions.For(QuickActionHost.Word, false, false)
                .Any(a => a.Id == "write-proposal"),
            "cycle7 Word chips offer inquiry/proposal (en)");

        // --- source contracts: every wiring surface names both ids ---
        string root = RepoRoot();
        check(root != null, "cycle7 repo root found");
        if (root == null) return;
        foreach (string relative in new[]
            { "src/OMNIX.Core/Context/OfficeCapabilityWordLane.cs",
              "src/OMNIX.Core/Context/WordHostAdapter.cs",
              "src/OMNIX.Core/Context/OfficeRibbonMap.cs",
              "src/OMNIX.Core/Tools/ChangeJournal.cs",
              "src/OMNIX.Core/Agent/Playbooks/Word.md",
              "skills/word-document/SKILL.md" })
        {
            string text = Read(root, relative);
            check(text.Contains("document.template_inquiry") &&
                  text.Contains("document.template_proposal"),
                "cycle7 wired in " + relative);
        }
        string gateway = Read(root,
            "src/OMNIX.Core/AiGateway/AiGateway.cs");
        check(gateway.Contains("document.template_inquiry") &&
              gateway.Contains("document.template_proposal"),
            "cycle7 gateway playbook routes inquiry/proposal");
        string proposalSkill = Read(root,
            "skills/proposal-writing/SKILL.md");
        check(proposalSkill.Contains("document.template_proposal"),
            "cycle7 proposal skill splits official پیشنهاد");
    }
}
