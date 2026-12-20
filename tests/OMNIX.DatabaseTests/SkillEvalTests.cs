using System;
using System.Collections.Generic;
using System.Linq;
using OMNIX.Core.Agent;
using OMNIX.Core.Tools;

// Skill evaluation harness (v0.1 hardening): fixed fa/en prompts with expected pack,
// slice must-fit and must-contain rules. Scores routing + slicing quality
// per skill version; a regression here means a skill edit made weak-model
// guidance worse. Pure logic, no live model.
internal static class SkillEvalTests
{
    private sealed class Case
    {
        public string Prompt; public SkillHost Host;
        public string ExpectPack; public string[] SliceMustContain;
    }

    public static void Run(Action<bool, string, string> check,
                           Action<object, object, string> eq)
    {
        var packs = SkillLoader.Merge(
            SkillLoader.BundledTexts(typeof(SkillEvalTests).Assembly),
            new List<KeyValuePair<string, string>>());
        SkillLoader.AttachReferences(packs,
            SkillLoader.BundledReferences(typeof(SkillEvalTests).Assembly));

        check(packs.All(p => p.References != null), "skilleval: references attached", null);
        var word = packs.FirstOrDefault(p => p.Id == "word-document");
        check(word != null && word.References.ContainsKey("afghan-official-letter")
              && word.References.ContainsKey("meeting-minutes"),
            "skilleval: word references bundled", null);
        var ppt = packs.FirstOrDefault(p => p.Id == "powerpoint-deck");
        check(ppt != null && ppt.References.ContainsKey("educational-deck"),
            "skilleval: ppt reference bundled", null);

        var cases = new[]
        {
            new Case { Prompt="برای تانگ تیلم دیتابیس بساز", Host=SkillHost.Excel,
                ExpectPack="afghan-business",
                SliceMustContain=new[]{"تانگ تیل","بنزین فروشی"} },
            new Case { Prompt="دیتابیس طلا فروشی احمد", Host=SkillHost.Excel,
                ExpectPack="afghan-business",
                SliceMustContain=new[]{"عیار","اجرت"} },
            new Case { Prompt="معاش دولتی کارمندان شعبه را بساز", Host=SkillHost.Excel,
                ExpectPack="afghan-business",
                SliceMustContain=new[]{"بست","قابل تادیه"} },
            new Case { Prompt="وارده و صادره مکتوب‌ها", Host=SkillHost.Excel,
                ExpectPack="afghan-business",
                SliceMustContain=new[]{"وارده","صادره"} },
            new Case { Prompt="مکتوب رسمی به ریاست معارف بنویس", Host=SkillHost.Word,
                ExpectPack="word-document",
                SliceMustContain=new[]{"مکتوب","موضوع"} },
            new Case { Prompt="صورت‌جلسه امروز را بساز", Host=SkillHost.Word,
                ExpectPack="word-document",
                SliceMustContain=new[]{"فیصله"} },
            new Case { Prompt="ارائه آموزشی حسابداری برای صنف بساز", Host=SkillHost.PowerPoint,
                ExpectPack="powerpoint-deck",
                SliceMustContain=new[]{"هدف درس"} },
            new Case { Prompt="build a shop database", Host=SkillHost.Excel,
                ExpectPack="afghan-business",
                SliceMustContain=new[]{"قرض"} },
            // Semantic fallback: concept words, no trigger noun.
            new Case { Prompt="یک عریضه برای اداره آماده کن", Host=SkillHost.Word,
                ExpectPack="word-document", SliceMustContain=new string[0] },
            new Case { Prompt="برای تدریس در صنف اسلاید می‌خواهم", Host=SkillHost.PowerPoint,
                ExpectPack="powerpoint-deck", SliceMustContain=new string[0] },
        };

        int routed = 0;
        foreach (var c in cases)
        {
            var selected = SkillSelector.Select(packs, c.Host, c.Prompt);
            bool ok = selected.Any(p => p.Id == c.ExpectPack);
            if (ok) routed++;
            check(ok, "skilleval route: " + c.Prompt,
                string.Join(",", selected.Select(p => p.Id).ToArray()));
            var pack = packs.FirstOrDefault(p => p.Id == c.ExpectPack);
            string slice = SkillGate.RenderSlice(pack, c.Prompt, true);
            check(slice.Length <= 2600, "skilleval slice cap: " + c.Prompt,
                slice.Length.ToString());
            foreach (string must in c.SliceMustContain)
                check(slice.Contains(must),
                    "skilleval slice contains " + must + ": " + c.Prompt, null);
        }
        eq(cases.Length, routed, "skilleval: routing score full");

        // Forbidden rules survive slicing for every pack/query.
        foreach (var pack in packs)
        {
            string slice = SkillGate.RenderSlice(pack, pack.Id, true);
            check(slice.Length <= 2600, "skilleval cap " + pack.Id, slice.Length.ToString());
            bool hasForbidden = (pack.Checks ?? new string[0]).Any(x =>
                x.IndexOf("FORBIDDEN", StringComparison.OrdinalIgnoreCase) >= 0 ||
                x.IndexOf("No forbidden", StringComparison.OrdinalIgnoreCase) >= 0);
            if (hasForbidden)
                check(slice.IndexOf("FORBIDDEN", StringComparison.OrdinalIgnoreCase) >= 0 ||
                      slice.IndexOf("No forbidden", StringComparison.OrdinalIgnoreCase) >= 0,
                    "skilleval forbidden survives " + pack.Id, null);
        }

        // Typo tolerance: one-letter typo in a trigger still routes.
        var typo = SkillSelector.Select(packs, SkillHost.PowerPoint,
            "presentaton for training");
        check(typo.Any(p => p.Id == "powerpoint-deck"),
            "skilleval: typo routing", string.Join(",", typo.Select(p => p.Id).ToArray()));

        // Risk tiers: Edit confirms destructive/password ops, not routine.
        check(AgentModePolicy.RequiresConfirmation(AgentMode.Edit,
                "execute_office_capability",
                "{\"capability\":\"workbook.protect\"}"),
            "risk: Edit confirms protect", null);
        check(AgentModePolicy.RequiresConfirmation(AgentMode.Edit,
                "execute_office_capability",
                "{\"capability\":\"slide.delete\"}"),
            "risk: Edit confirms slide.delete", null);
        check(!AgentModePolicy.RequiresConfirmation(AgentMode.Edit,
                "write_to_cell", "{}"),
            "risk: Edit routine write no confirm", null);
        check(AgentModePolicy.RequiresConfirmation(AgentMode.Plan,
                "write_to_cell", "{}"),
            "risk: Plan confirms routine write", null);

        // References are text-only: script files in references/ are ignored
        // by loader contract (only *.md globbed / .md resources accepted).
        check(SkillLoader.BundledReferences(typeof(SkillEvalTests).Assembly)
                .Values.All(r => r.Keys.All(k => !k.Contains("."))),
            "skilleval: reference names clean", null);
    }
}
