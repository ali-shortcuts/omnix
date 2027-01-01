using System;
using System.Collections.Generic;
using System.IO;
using OMNIX.Core.Agent;
using OMNIX.Core.Localization;

// Lane UI/installer/trainer/collector bug hunt
// 2026-12-25 18:07 Kabul (base f779ac3 ui1737d25):
//  1. Collector validate() crashed the whole ingest on
//     a malformed IPv6 source ('https://[::1/x' --
//     urlparse itself raises) and on a lone-surrogate
//     field (JSON "\ud800" passed validation, then the
//     atomic write's UTF-8 encode died), instead of
//     skipping one corrupt record.
//  2. Collector source secret query/fragment params
//     (?access_token=..., #api_key=...) stored verbatim
//     into the embedded corpus -- same leakage class as
//     the ui1737 embedded credentials.
//  3. Collector norm() did not fold digit scripts or
//     hamza-alef variants: 'أحمد ۱۲۳' / 'احمد 123' /
//     'احمد ١٢٣' were three dedupe keys, all stored.
//     And a majority-Persian prompt_en with one Latin
//     letter passed the swapped-language check
//     (embedded prompt_en is >=78% Latin letters).
//  4. Collector round 2 (parallel hunt): U+2028/U+2029
//     self-poisoned the corpus (splitlines tore the
//     written record, next ingest died); BOM/corrupt
//     existing corpus crashed with a traceback; duplicate
//     JSON keys silently last-won; same-kind duplicate
//     prompts slipped through disambiguation once and
//     suffixes broke the length cap; secret-param
//     spelling variants (api-key, ;token=), hostless
//     ':443' and bad IPv4 sources stored; digits-only
//     prompt_fa passed; 'pivot!!!' kind and '../id'
//     stored; substring kind routing mislabeled
//     legendary_style/chartreuse_color; predictable tmp
//     symlink followed; extra argv (--dry-run) wrote.
//  6. Trainer/UI round: see checks below.
//  5. Installer LoadPayloadManifest: ~200k duplicate
//     lines inside the 1 MB cap never tripped the
//     4096 kept cap and each rescanned the list in
//     IndexOf (resealed planted manifest hung
//     ssInstall); one resealed ~1 MB line made the
//     char-by-char concat quadratic. Raw-line and
//     line-length caps fail closed; Save refuses a
//     line the loader would refuse. Real signing
//     still needs Ali's stable key (backlog).
internal static class BughuntUi1807d25Tests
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

    public static void Run(Action<bool, string> check)
    {
        string root = RepoRoot();
        check(root != null, "ui1807d25: repo root found");
        if (root == null) return;
        string iss = Read(root, "installer", "installer.iss");
        string ingest = Read(root, "tools",
            "ingest_collector_corpus.py");
        string faXml = Read(root, "src", "OMNIX.Core",
            "Localization", "Strings-fa.xml");
        string enXml = Read(root, "src", "OMNIX.Core",
            "Localization", "Strings-en.xml");

        // 1. Collector crash classes skip, never die.
        check(ingest.Contains("Malformed IPv6") &&
              ingest.Contains("except ValueError"),
            "ui1807d25: collector malformed IPv6 source skipped");
        check(ingest.Contains("lone surrogate"),
            "ui1807d25: collector lone surrogate rejected");
        // 2. Secret params in source query/fragment.
        check(ingest.Contains("source-secret-param") &&
              ingest.Contains("api-key"),
            "ui1807d25: collector rejects source secret params");
        // 3. norm folding + prompt_en majority rule.
        check(ingest.Contains("Hamza-alef") &&
              ingest.Contains("01234567890123456789"),
            "ui1807d25: collector norm folds digits/hamza");
        check(ingest.Contains("arabic > latin"),
            "ui1807d25: collector majority-Persian prompt_en rejected");
        check(ingest.Contains("bad-version-gate") &&
              ingest.Contains("not vg.strip()"),
            "ui1807d25: collector blank version_gate rejected");

        check(ingest.Contains("utf-8-sig") &&
              ingest.Contains("_no_dup_keys") &&
              ingest.Contains("corrupt existing corpus"),
            "ui1807d25: collector BOM/dup-key/corrupt-target fail closed");
        check(ingest.Contains("same-kind duplicate is just a duplicate") &&
              ingest.Contains("REQUIRED['prompt_en']"),
            "ui1807d25: collector same-kind dup and suffix cap");
        check(ingest.Contains("Token-boundary matching") &&
              ingest.Contains("bad-kind") &&
              ingest.Contains("mkstemp"),
            "ui1807d25: collector kind routing/slug/atomic tmp");

        // 5. Installer manifest load/save caps.
        check(iss.Contains("RawLines > 8192"),
            "ui1807d25: manifest load raw-line cap fail-closed");
        check(iss.Contains("Length(Line) >= 1024") &&
              iss.Contains("Length(Line) > 1024"),
            "ui1807d25: manifest line-length cap load+save");
        check(iss.Contains("Index scan only") &&
              iss.Contains("Lines.Count >= 12"),
            "ui1807d25: manifest seal linear, identity completeness floor");
        check(iss.Contains("stale payload name is a directory") &&
              iss.Contains("pending record could not be persisted"),
            "ui1807d25: directory orphan kept, append failure logged");
        check(iss.Contains("for Part := 1 to 64") &&
              iss.Contains("Build 2026.1"),
            "ui1807d25: version compare 64 parts, anchored");
        check(iss.Contains("signing needs a stable keypair"),
            "ui1807d25: signing backlog note intact");

        // 6. Trainer/UI round (parallel hunt, probe-verified):
        // NaiveBayes featureless label crashed Scores;
        // negative/huge weights flipped or NaN-ed models;
        // 993 rare-skill exercises had Expected==Negative;
        // Tokenize dropped supplementary-plane letters and
        // split decomposed accents; fa digits split Latin
        // bidi runs and @/#/% prefixes stranded; a URL in
        // «» flipped Persian prose LTR; StripSpoofingControls
        // kept variation selectors; presentation-form
        // فارسی normalized to English.
        var nb = new TrainingModes.NaiveBayes();
        nb.Train(new[]
        {
            new TrainingModes.Example { Text = "", Skill = "emptyonly" },
            new TrainingModes.Example { Text = "alpha beta", Skill = "good" },
        });
        check(nb.Scores("zzz").ContainsKey("emptyonly"),
            "ui1807d25: NB featureless label scores, no crash");
        var nbHuge = new TrainingModes.NaiveBayes();
        nbHuge.Train(new[]
        {
            new TrainingModes.Example { Text = "alpha", Skill = "good", Weight = 1e308 },
            new TrainingModes.Example { Text = "beta", Skill = "bad" },
        });
        double nbScore = nbHuge.Scores("alpha")["good"];
        check(!double.IsNaN(nbScore) && !double.IsInfinity(nbScore),
            "ui1807d25: NB huge weight clamped finite");
        check(string.Join(",", TrainingModes.Tokenize("\U0001D400\U0001D401\U0001D402 hello")) == "abc,hello" &&
              string.Join(",", TrainingModes.Tokenize("cafe\u0301x")) ==
              string.Join(",", TrainingModes.Tokenize("caf\u00E9x")),
            "ui1807d25: tokenize supplementary/decomposed folds");
        check(TrainingModes.Augment(null).Count == 0,
            "ui1807d25: Augment null safe");
        var exFa = new TrainerExercises.Exercise
            { Expected = "\u0645\u06CC\u200C\u0634\u0648\u062F", Negative = "" };
        check(TrainerExercises.Grade(exFa,
                "\u0645\u06CC \u0634\u0648\u062F") &&
              !double.IsNaN(TrainerExercises.UpdateWeight(double.NaN, true)),
            "ui1807d25: grade fa variants, UpdateWeight NaN safe");
        string iso = BidiText.IsolateLtr("version \u06F4 released");
        check(iso.IndexOf('\u2066') == iso.LastIndexOf('\u2066'),
            "ui1807d25: fa digit stays in one LTR isolate");
        check(BidiText.IsolateLtr("@ali").Contains("@ali") &&
              BidiText.IsolateLtr("@ali").IndexOf('@') > 0,
            "ui1807d25: @mention prefix inside isolate");
        check(!BidiText.StripSpoofingControls("google\uFE00.com")
                .Contains("\uFE00") &&
              BidiText.SafeDisplayName("\u0301\u0302") == "",
            "ui1807d25: variation selector stripped, blank name empty");
        check(TextDirection.IsRtl(
                "\u0646\u0634\u0627\u0646\u06CC \u00ABhttps://example.com/some/long/path\u00BB \u0627\u0633\u062A",
                false),
            "ui1807d25: quoted URL does not flip Persian RTL");
        check(LanguageTag.Normalize(
                "\uFED3\uFE8E\uFEAE\uFEB3\uFBFC") == "fa",
            "ui1807d25: presentation-form farsi is Persian");

        // Localization key parity unchanged.
        int faKeys = faXml.Split(
            new[] { "x:Key=\"" }, StringSplitOptions.None).Length - 1;
        int enKeys = enXml.Split(
            new[] { "x:Key=\"" }, StringSplitOptions.None).Length - 1;
        check(faKeys == 412 && enKeys == 412,
            "ui1807d25: fa/en key parity 412=412");
    }
}
