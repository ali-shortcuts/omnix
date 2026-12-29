using System;
using System.Collections.Generic;
using System.IO;
using OMNIX.Core.Agent;
using OMNIX.Core.Localization;

// Lane UI/installer/trainer/collector bug hunt
// 2026-12-25 16:37 Kabul (base e4e0ba6 ui1607dec25):
//  1. Fresh fa activity leaks from real emitters the
//     earlier cycles had not covered: "reading model
//     reply", "repairing tool call" (+ raw XML segment),
//     "alignment · execute now, no more listing",
//     "plan required", load_skill auto/none/composition
//     values, "next build_database", context none, and
//     trailing evidence segments category=/boundSeconds=/
//     stallSeconds= plus detail=/finish=/images= values.
//     Exact tool names/ids must pass through untouched.
//  2. Trainer degenerate adjacent to Train(null
//     vectorizer): a manually populated Centroid Proto
//     with a null entry (or Proto itself null), null
//     Label/TextOf delegates, and Logistic Scores over a
//     weights map with a null entry all threw.
//  3. Collector adjacent to kind/source/version_gate:
//     a whitespace-padded id bypassed duplicate-id
//     detection, cycle was unbounded (10^40 accepted),
//     punctuation-only prompts (normalized empty) were
//     ingested, and canonical_kind left "pivot__table"
//     non-canonical in the stored record.
//  4. Installer manifest load: the 1 MB size cap still
//     allowed ~500k tiny lines driving the orphan sweep
//     (and repeated pending-manifest load/save per
//     duplicate locked orphan). Load now dedupes and
//     fails closed past a generous line cap. Real
//     signing still needs Ali's stable key (backlog,
//     not attempted).
internal static class BughuntUi1637Dec25Tests
{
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

    private static string Read(string root, params string[] parts)
    {
        var all = new List<string> { root };
        all.AddRange(parts);
        return File.ReadAllText(Path.Combine(all.ToArray()));
    }

    private static TrainingModesMax.Ex Ex(
        string id, string text, string skill)
    {
        return new TrainingModesMax.Ex
        {
            Id = id, Text = text, Fa = "", En = text, Name = "",
            Skill = skill, Tool = "", Kind = "", Host = "any",
            Weight = 1.0,
        };
    }

    public static void Run(Action<bool, string> check)
    {
        string root = RepoRoot();
        check(root != null, "ui1637dec25: repo root found");
        if (root == null) return;
        string iss = Read(root, "installer", "installer.iss");
        string ingest = Read(root, "tools",
            "ingest_collector_corpus.py");
        string faXml = Read(root, "src", "OMNIX.Core",
            "Localization", "Strings-fa.xml");
        string enXml = Read(root, "src", "OMNIX.Core",
            "Localization", "Strings-en.xml");

        // 1. fa activity leaks (exact tool names kept).
        string reading = ActivityLabels.Localize(
            "reading model reply · tool=build_database" +
            " · at=omnix_tools · why=text_protocol_call", "fa");
        check(!reading.Contains("reading model reply") &&
              reading.Contains("build_database"),
            "ui1637dec25: fa reading-model-reply localized");
        string repairing = ActivityLabels.Localize(
            "repairing tool call · build_database" +
            " · at=omnix_tools · why=malformed_arguments", "fa");
        check(!repairing.Contains("repairing tool call") &&
              repairing.Contains("build_database"),
            "ui1637dec25: fa repairing-tool-call localized");
        string rawXml = ActivityLabels.Localize(
            "repairing tool call · raw XML", "fa");
        check(!rawXml.Contains("repairing") &&
              !rawXml.Contains("raw XML"),
            "ui1637dec25: fa raw-XML segment localized");
        string alignment = ActivityLabels.Localize(
            "alignment · execute now, no more listing", "fa");
        check(!alignment.Contains("alignment") &&
              !alignment.Contains("execute now"),
            "ui1637dec25: fa alignment label localized");
        string plan = ActivityLabels.Localize(
            "plan required · submit_execution_plan", "fa");
        check(!plan.Contains("plan required") &&
              plan.Contains("submit_execution_plan"),
            "ui1637dec25: fa plan-required localized");
        string auto = ActivityLabels.Localize(
            "load_skill · auto · at=skill_library" +
            " · why=load_know_how", "fa");
        string none = ActivityLabels.Localize(
            "load_skill · none · at=skill_library" +
            " · why=load_know_how", "fa");
        check(!auto.Contains("auto") && !none.Contains("none"),
            "ui1637dec25: fa load_skill auto/none localized");
        string composition = ActivityLabels.Localize(
            "load_skill · composition · at=skill_library" +
            " · why=load_know_how", "fa");
        string next = ActivityLabels.Localize(
            "load_skill ✓ · next build_database", "fa");
        check(!composition.Contains("composition") &&
              !next.Contains("build_database") &&
              !next.Contains("next"),
            "ui1637dec25: fa composition/next-build localized");
        string context = ActivityLabels.Localize(
            "context · none · at=office_context" +
            " · why=read_context", "fa");
        check(!context.Contains("none"),
            "ui1637dec25: fa context none localized");
        string category = ActivityLabels.Localize(
            "no valid answer · Groq · why=provider_error" +
            " · evidence=error=PROVIDER_ERROR · HTTP=429" +
            " · category=provider_unavailable", "fa");
        check(!category.Contains("category=") &&
              !category.Contains("provider_unavailable") &&
              category.Contains("429"),
            "ui1637dec25: fa evidence category localized");
        string bound = ActivityLabels.Localize(
            "no valid answer · Groq · why=provider_timeout" +
            " · evidence=error=TIMEOUT · boundSeconds=90", "fa");
        string stall = ActivityLabels.Localize(
            "no valid answer · Groq · why=provider_timeout" +
            " · evidence=error=TIMEOUT · stallSeconds=75", "fa");
        check(!bound.Contains("boundSeconds") &&
              !stall.Contains("stallSeconds") &&
              bound.Contains("90") && stall.Contains("75"),
            "ui1637dec25: fa timeout bound/stall localized");
        string detail = ActivityLabels.Localize(
            "no valid answer · Groq · why=malformed_tool_args" +
            " · evidence=tool=build_database" +
            " · detail=arguments_too_large", "fa");
        check(!detail.Contains("arguments_too_large") &&
              detail.Contains("build_database"),
            "ui1637dec25: fa detail value localized");
        string finish = ActivityLabels.Localize(
            "no valid answer · Groq · why=output_truncated" +
            " · evidence=finish=length · tool=build_database",
            "fa");
        string images = ActivityLabels.Localize(
            "no valid answer · Groq · why=vision_not_supported" +
            " · evidence=error=MODEL_ERROR · images=True", "fa");
        check(!finish.Contains("finish=length") &&
              !images.Contains("images=True") &&
              !images.Contains("=True"),
            "ui1637dec25: fa finish/images values localized");
        // Guards: en stays readable; a sheet/target segment
        // named "none" is exact text, never rewritten.
        string en = ActivityLabels.Localize(
            "plan required · submit_execution_plan", "en");
        string sheet = ActivityLabels.Localize(
            "search_document · none · at=document" +
            " · why=find_in_document", "fa");
        check(en.Contains("submit_execution_plan") &&
              !en.Contains("برنامه") && sheet.Contains("none"),
            "ui1637dec25: en readable, target none untouched");

        // 2. Trainer degenerate inputs abstain/skip.
        var data = new List<TrainingModesMax.Ex>
        {
            Ex("1", "alpha beta gamma", "skill-a"),
            Ex("2", "epsilon zeta eta", "skill-b"),
        };
        var vec = new TrainingModesMax.Vectorizer(data, false);
        var trained = new TrainingModesMax.Centroid();
        trained.Train(data, vec);
        var manual = new TrainingModesMax.Centroid { Vec = vec };
        foreach (var kv in trained.Proto)
            manual.Proto[kv.Key] =
                new Dictionary<string, double>(kv.Value);
        manual.Proto["skill-null"] = null;
        bool threw = false;
        string manualPred = null;
        try { manualPred = manual.Predict("alpha beta gamma"); }
        catch { threw = true; }
        check(!threw && manualPred == "skill-a",
            "ui1637dec25: centroid null Proto entry skipped");
        var nullProto = new TrainingModesMax.Centroid
        {
            Vec = vec, Proto = null,
        };
        threw = false;
        try
        {
            nullProto.Scores("alpha");
            nullProto.Train(data, vec);
        }
        catch { threw = true; }
        check(!threw &&
              nullProto.Predict("epsilon zeta") == "skill-b",
            "ui1637dec25: centroid null Proto abstains/retrains");
        var nullDelegates = new TrainingModesMax.Centroid
        {
            Label = null, TextOf = null,
        };
        threw = false;
        try { nullDelegates.Train(data, vec); }
        catch { threw = true; }
        check(!threw &&
              nullDelegates.Predict("alpha beta") == "skill-a",
            "ui1637dec25: centroid null Label/TextOf defaulted");
        var logistic = new TrainingModesMax.Logistic();
        logistic.Train(data, 2, 0.5, 0.0, false);
        var weights = new Dictionary<string,
            Dictionary<string, double>>
        {
            { "skill-a", null },
            { "skill-b", new Dictionary<string, double>() },
        };
        threw = false;
        try { logistic.Scores("alpha beta", weights); }
        catch { threw = true; }
        check(!threw,
            "ui1637dec25: logistic null weights entry skipped");

        // 3. Collector ingestion contract.
        check(ingest.Contains("r['id'] = r['id'].strip()"),
            "ui1637dec25: collector trims id before dedupe");
        check(ingest.Contains("empty-prompt") &&
              ingest.Contains("bad-cycle"),
            "ui1637dec25: collector rejects empty prompt/huge cycle");
        check(ingest.Contains("[\\s\\-_./]+"),
            "ui1637dec25: collector canonical_kind collapses drift");

        // 4. Installer manifest load cap + dedupe; real
        // signing backlog note stays (Ali's key, not ours).
        check(iss.Contains("MANIFEST_LINE_CAP") &&
              iss.Contains("Lines.IndexOf(Trim(Line)) < 0"),
            "ui1637dec25: manifest load dedupes and caps lines");
        check(iss.Contains("Real") &&
              iss.Contains("signing needs a stable keypair"),
            "ui1637dec25: signing backlog note intact");

        // Localization key parity unchanged (BuiltIn only).
        int faKeys = faXml.Split(
            new[] { "x:Key=\"" }, StringSplitOptions.None).Length - 1;
        int enKeys = enXml.Split(
            new[] { "x:Key=\"" }, StringSplitOptions.None).Length - 1;
        check(faKeys == 410 && enKeys == 410,
            "ui1637dec25: fa/en key parity 410=410");
    }
}
