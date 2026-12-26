using System;
using System.Collections.Generic;
using System.IO;
using OMNIX.Core.Agent;
using OMNIX.Core.Settings;
using OMNIX.Core.Tools;

// Competitor-gaps lane (docs/COMPETITOR-RESEARCH.md §12 ranks 1+4, P9):
// Word tracked-changes review list with per-revision accept/reject,
// per-app standing instructions, and "@skill-id" mentions. Pure logic
// plus source-contract checks for the COM/WPF wiring that cannot run
// here (real Word behaviour stays unproven until a Windows machine).
internal static class CompetitorLaneTests
{
    private static Action<bool, string, string> _check;
    private static Action<object, object, string> _eq;

    private static void Check(bool condition, string name, string detail = null)
    {
        _check(condition, name, detail);
    }

    private static void Eq(object expected, object actual, string name)
    {
        _eq(expected, actual, name);
    }

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppDomain.CurrentDomain.BaseDirectory);
        while (dir != null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "OMNIX.sln")) &&
                File.Exists(Path.Combine(dir.FullName, "README.md")))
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

    public static void Run(Action<bool, string, string> check,
        Action<object, object, string> eq)
    {
        _check = check;
        _eq = eq;

        StandingInstructionTests();
        SkillMentionTests();
        RevisionKeyTests();
        ContractTests();
    }

    private static void StandingInstructionTests()
    {
        var map = new Dictionary<string, string>();
        Eq("", StandingInstructions.For(map, "Excel"),
            "competitor: no standing instruction by default");
        Eq("", StandingInstructions.Render(map, "Excel"),
            "competitor: empty standing renders no prompt block");

        StandingInstructions.Set(map, "Excel",
            "  همیشه افغانی و تاریخ هجری شمسی  ");
        StandingInstructions.Set(map, "Word", "Formal Dari letters.");
        Eq("همیشه افغانی و تاریخ هجری شمسی",
            StandingInstructions.For(map, "excel"),
            "competitor: excel instruction stored trimmed");
        Eq("", StandingInstructions.For(map, "PowerPoint"),
            "competitor: excel/word instructions do not leak to PowerPoint");
        string render = StandingInstructions.Render(map, "Excel");
        Check(render.Contains("USER STANDING INSTRUCTIONS FOR EXCEL") &&
              render.Contains("همیشه افغانی") &&
              !render.Contains("Formal Dari"),
            "competitor: render carries only the active app", render);
        Check(render.Contains("never override OMNIX safety") &&
              render.Contains("current request wins"),
            "competitor: render ranks below safety/confirmation", render);
        Eq(null, StandingInstructions.HostKey("Outlook"),
            "competitor: unknown host has no standing key");
        Eq("powerpoint", StandingInstructions.HostKey("PPT"),
            "competitor: ppt alias maps to powerpoint");

        // Clearing removes the key; caps and spoof chars are stripped.
        StandingInstructions.Set(map, "Word", "   ");
        Check(!map.ContainsKey("word"),
            "competitor: blank standing instruction clears the key");
        string capped = StandingInstructions.Normalize(
            new string('a', StandingInstructions.MaxChars + 500));
        Eq(StandingInstructions.MaxChars, capped.Length,
            "competitor: standing instruction capped");
        Eq("ab\ncd", StandingInstructions.Normalize("a\u202Eb\r\nc\u0007d"),
            "competitor: bidi/control chars stripped, newline kept");

        // Settings clamp sanitizes a hand-edited file.
        var settings = OmnixSettings.CreateDefaults();
        settings.StandingInstructions = new Dictionary<string, string>
        {
            { "Excel", "  AFN only  " },
            { "outlook", "must drop" },
            { "word", "" },
            { "powerpoint", new string('x', 3000) }
        };
        Check(settings.ClampLimits(),
            "competitor: clamp reports standing cleanup");
        Eq("AFN only", StandingInstructions.For(
            settings.StandingInstructions, "Excel"),
            "competitor: clamp canonicalizes host key casing");
        Check(!settings.StandingInstructions.ContainsKey("outlook") &&
              !settings.StandingInstructions.ContainsKey("word"),
            "competitor: clamp drops unknown/empty standing keys");
        Eq(StandingInstructions.MaxChars,
            settings.StandingInstructions["powerpoint"].Length,
            "competitor: clamp caps standing length");
        var legacy = new OmnixSettings(); // pre-feature file: null map
        legacy.ClampLimits();
        Eq("", StandingInstructions.For(legacy.StandingInstructions, "Word"),
            "competitor: legacy null standing map is safe");
    }

    private static SkillPack Pack(string id, SkillHost host)
    {
        return new SkillPack
        {
            Id = id, Host = host, Version = "0.1",
            TitleEn = id, TitleFa = id
        };
    }

    private static void SkillMentionTests()
    {
        var packs = new List<SkillPack>
        {
            Pack("excel-database", SkillHost.Excel),
            Pack("word-document", SkillHost.Word),
            Pack("afghan-business", SkillHost.Any)
        };
        Eq("excel-database", SkillMention.ResolveId(
            "@excel-database دیتابیس بساز", packs, SkillHost.Excel),
            "competitor: @mention pins the named skill");
        Eq("excel-database", SkillMention.ResolveId(
            "please use /excel-database here", packs, SkillHost.Excel),
            "competitor: /mention also pins");
        Eq("afghan-business", SkillMention.ResolveId(
            "@afghan-business report", packs, SkillHost.PowerPoint),
            "competitor: any-host mention resolves in PowerPoint");
        Eq(null, SkillMention.ResolveId(
            "@word-document نامه بنویس", packs, SkillHost.Excel),
            "competitor: other-host mention is ignored, never widened");
        Eq(null, SkillMention.ResolveId(
            "@no-such-skill hello", packs, SkillHost.Excel),
            "competitor: unknown mention is ignored");
        Eq(null, SkillMention.ResolveId(
            "mail ali@excel-database.example", packs, SkillHost.Excel),
            "competitor: email address is not a mention");
        Eq(null, SkillMention.ResolveId(
            "@auto hello", packs, SkillHost.Excel),
            "competitor: @auto is not a pin");
        Eq("word-document", SkillMention.ResolveId(
            "@nope @word-document نامه", packs, SkillHost.Word),
            "competitor: first resolving mention wins");
        Eq(0, SkillMention.Tokens(null).Count,
            "competitor: null text has no mentions");
        Eq(0, SkillMention.Tokens("قیمت @ ۱۰۰ افغانی").Count,
            "competitor: bare @ is not a mention");
    }

    private static void RevisionKeyTests()
    {
        var revision = new WordRevisionInfo
        {
            Index = 3, Type = "insert", Author = "Ali",
            DateText = "2026-12-21 09:00", Start = 10, End = 15,
            Story = "main", Text = "hello"
        };
        string key = WordReview.RevisionKey(revision);
        Eq(32, key.Length, "competitor: revision key is a short fingerprint");
        Check(WordReview.MatchesKey(revision, key),
            "competitor: revision matches its own key");
        Check(WordReview.MatchesKey(revision, null) &&
              WordReview.MatchesKey(revision, "  "),
            "competitor: absent key means index-only targeting");
        var shifted = new WordRevisionInfo
        {
            Index = 3, Type = "delete", Author = "Ali",
            DateText = "2026-12-21 09:00", Start = 10, End = 15,
            Story = "main", Text = "hello"
        };
        Check(!WordReview.MatchesKey(shifted, key),
            "competitor: shifted revision fails the key guard");
        Check(!WordReview.MatchesKey(null, key),
            "competitor: missing revision never matches");
        string list = WordReview.FormatReviewList(
            new List<WordRevisionInfo> { revision }, 1, true);
        Check(list.Contains("key=" + key),
            "competitor: review list carries the identity key", list);
        Eq("درج", WordReview.TypeLabel("insert", true),
            "competitor: fa revision type label");
        Eq("insert", WordReview.TypeLabel("insert", false),
            "competitor: en revision type label");
        Eq("type-99", WordReview.TypeLabel("type-99", true),
            "competitor: unknown type keeps its name in fa");
        string faRow = WordReview.RowText(revision, true);
        Check(faRow.Contains("#3 درج") && faRow.Contains("Ali") &&
              faRow.Contains("«hello»"),
            "competitor: fa review row", faRow);
        string enRow = WordReview.RowText(revision, false);
        Check(enRow.Contains("#3 insert") && enRow.Contains("\"hello\""),
            "competitor: en review row", enRow);

        // Per-revision accept/reject confirms in EVERY mode (Edit too):
        // it consumes revision history and cannot be journal-reverted.
        foreach (string capability in new[]
                 { "review.accept_one", "review.reject_one" })
        {
            string args = "{\"capability\":\"" + capability +
                "\",\"args\":{\"index\":3,\"key\":\"" + key + "\"}}";
            Check(AgentModePolicy.RequiresConfirmation(
                    AgentMode.Edit, ToolNames.ExecuteOfficeCapability, args),
                "competitor: " + capability + " confirms even in Edit");
            Check(AgentModePolicy.RequiresConfirmation(
                    AgentMode.Plan, ToolNames.ExecuteOfficeCapability, args),
                "competitor: " + capability + " confirms in Plan");
            Check(AgentModePolicy.IsWriteBlocked(
                    AgentMode.Ask, ToolNames.ExecuteOfficeCapability),
                "competitor: capability writes blocked in Ask");
        }
    }

    private static void ContractTests()
    {
        string root = RepoRoot();
        Check(root != null, "competitor: repo root located");
        if (root == null) return;

        string engine = Read(root,
            "src/OMNIX.Core/Context/OfficeCapabilityEngine.cs");
        Check(engine.Contains("\"review.accept_one\"") &&
              engine.Contains("\"review.reject_one\"") &&
              engine.Contains("DecideRevision") &&
              engine.Contains("MatchesKey"),
            "competitor: accept_one/reject_one capabilities with key guard");
        string adapter = Read(root, "src/OMNIX.Core/Context/WordHostAdapter.cs");
        Check(adapter.Contains("IWordReviewHost") &&
              adapter.Contains("ReadTrackedChanges") &&
              adapter.Contains("TryDecideRevision"),
            "competitor: Word adapter serves the pane review list");
        string chat = Read(root, "src/OMNIX.Core/Ui/Views/ChatView.xaml.cs");
        Check(chat.Contains("RefreshReviewPanel") &&
              chat.Contains("ConfirmDestructive") &&
              chat.Contains("S.Review.AcceptOneTitle") &&
              chat.Contains("S.Review.RejectOneTitle"),
            "competitor: pane review rows confirm before deciding");
        string chatXaml = Read(root, "src/OMNIX.Core/Ui/Views/ChatView.xaml");
        Check(chatXaml.Contains("ReviewBorder") &&
              chatXaml.Contains("S.Review.Button"),
            "competitor: review panel + button in chat XAML");
        string settingsXaml = Read(root,
            "src/OMNIX.Core/Ui/Views/SettingsView.xaml");
        Check(settingsXaml.Contains("StandingExcelBox") &&
              settingsXaml.Contains("StandingWordBox") &&
              settingsXaml.Contains("StandingPowerPointBox") &&
              settingsXaml.Contains("S.Settings.Standing"),
            "competitor: per-app standing boxes in Settings");
        string gateway = Read(root, "src/OMNIX.Core/AiGateway/AiGateway.cs");
        Check(gateway.Contains("SkillMention.ResolveId") &&
              gateway.Contains("StandingInstructions.Render") &&
              gateway.Contains("review.accept_one"),
            "competitor: gateway wires @mention, standing, review prompt");
        string en = Read(root, "src/OMNIX.Core/Localization/Strings-en.xml");
        string fa = Read(root, "src/OMNIX.Core/Localization/Strings-fa.xml");
        foreach (string key in new[]
                 {
                     "S.Review.Button", "S.Review.Title", "S.Review.Empty",
                     "S.Review.Changed", "S.Settings.Standing",
                     "S.Settings.StandingExcel", "S.Settings.StandingWord",
                     "S.Settings.StandingPowerPoint"
                 })
            Check(en.Contains("x:Key=\"" + key + "\"") &&
                  fa.Contains("x:Key=\"" + key + "\""),
                "competitor: fa/en key present: " + key);
        string docs = Read(root, "docs/COMPETITOR-RESEARCH.md");
        Check(docs.Contains("review.accept_one") &&
              docs.Contains("standing instructions"),
            "competitor: research doc records the implemented gaps");
    }
}
