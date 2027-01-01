using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using OMNIX.Core.Agent;
using OMNIX.Core.Agent.Database;
using OMNIX.Core.Localization;
using OMNIX.Core.Storage;
using OMNIX.Core.Theming;
using OMNIX.Core.Ui;
using OMNIX.Core.Util;

// Lane UI/installer/trainer bug hunt 2026-12-25 11:37 Kabul
// (base 3f73c00). Backlog: TrainAll still ~110s+88s with
// MarginPerceptron repeats next. Profiled on this box: one
// 6-epoch MarginPerceptron train on the 5,771-row train split
// took 12.8s wall; TrainAll trains seven perceptrons. Scoring
// hashed strings four times per (feature,label) pair through
// nested dictionaries and materialized a 165-entry dictionary
// per training example. Fix: interned label/feature ids and
// per-feature slot arrays (label, live weight, averaged weight)
// so scoring is flat array accumulation in the identical
// feature order, updates touch slots directly, and Train scans
// the score array for the hardest negative instead of building
// a dictionary. Identical arithmetic: golden synthetic scores,
// corpus update count, held-out correct count and first-row
// prediction/sum/max below were captured from the pre-fix code.
// Fresh structural flaws:
//  1. SettingsInput scientific form THREW OverflowException
//     ("5e30", "1e29", "-5e30") instead of saturating: a pasted
//     value crashed the settings parse instead of clamping.
//  2. LanguageTag: tab/newline/NBSP/em-space separators were
//     stripped as controls/non-space, joining "fa<TAB>AF" into
//     "faAF" and falling back to English; Accept-Language
//     quality weights were ignored ("en;q=0.8,fa;q=0.9" chose
//     English, "fa;q=0" still chose Persian).
//  3. Theme registry: octal "0o0"/"0o1" and signed hex/binary
//     ("-0x1", "+0b1") did not parse, though the settings
//     parser accepts the same shapes.
//  4. AppDataPaths: an unexpanded %VAR% mid-path
//     ("C:\Users\%UNKNOWN%\AppData\Local", "${UNKNOWN}" form)
//     was accepted as a literal folder, building the OMNIX
//     tree where uninstall never sweeps; only a leading
//     unexpanded variable was rejected.
//  5. DocKeySanitizer: file://127.0.0.2/C:/... and the IPv4-
//     mapped file://[::ffff:127.0.0.1]/C:/... drive forms
//     hashed apart from the same file (only 127.0.0.1 and the
//     C$ admin-share form were loopback-rewritten); an https
//     document URL's scheme/host case split its history.
//  6. AppDataPaths: when every candidate base is unrooted,
//     ResolveBase returned "" and Combine manufactured the
//     relative path "OMNIX" under the Office working
//     directory -- the exact failure the file exists to
//     prevent. DocKeySanitizer: a plain key already shaped
//     like a hash-suffixed transformed key ("a_b-<12hex>")
//     collided with the transformed key it mimics, and plain
//     relative document paths were not normalized at all
//     (case/separator/dot-segment forms split history).
//     Theme: "hex:,," (only empty tokens) parsed as dark
//     instead of falling through as unparsable.
//  7. installer HasSetupParam: consent cancellation was a
//     denylist, so an unrecognized withhold value
//     (/NAME=2, /NAME=maybe, /NAME=) after a bare granting
//     switch left the grant standing. Any /NAME<boundary>
//     form that is not an explicit grant now withholds
//     (longer switch names stay distinct). Inno Pascal:
//     source-assert + gate.
//  8. Update/installer follow-ups: KnowledgePack prerelease
//     suffixes compared ordinally (beta2 > beta10, offered
//     as an update over beta10; empty suffix sorted as the
//     release); installer VersionPart let any punctuation
//     grow a phantom part ("0.2 [64-bit]", "0.2_1", "0..3"
//     as 0.3) blocking same-version repair; forward-slash
//     TEMP failed the uninstall sweep-base guard, leaving
//     the temp tree; the VSTO download consent prompt
//     defaulted to Yes. (Pascal: source-assert + gate.)
// Backlog: 8.3 short names still need GetLongPathName on real
// Windows (UNPROVEN here), pinned distinct below.
internal static class BughuntUi1137Dec25Tests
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

    private static bool Near(double a, double b)
    {
        return Math.Abs(a - b) <= 1e-6 * Math.Max(1.0, Math.Abs(b));
    }

    public static void Run(Action<bool, string> check)
    {
        string root = RepoRoot();
        check(root != null, "ui1137dec25: repo root found");
        if (root == null) return;

        // Backlog: MarginPerceptron slot-array scoring in place.
        string modes = File.ReadAllText(Path.Combine(
            root, "src", "OMNIX.Core", "Agent", "TrainingModes.cs"));
        check(modes.Contains("_slotLabels") &&
              modes.Contains("_slotWeights") &&
              modes.Contains("_slotAvgWeights"),
            "ui1137dec25: perceptron per-feature slot arrays");

        // Identical-output golden: synthetic set with duplicate
        // features, weights and an empty text; values captured
        // from the pre-fix dictionary implementation.
        var synth = new List<TrainingModes.Example>
        {
            new TrainingModes.Example { Id = "s1", Text = "alpha beta beta", Skill = "skill-b", Weight = 1.5 },
            new TrainingModes.Example { Id = "s2", Text = "alpha gamma", Skill = "skill-a", Weight = 1.0 },
            new TrainingModes.Example { Id = "s3", Text = "beta delta", Skill = "skill-c", Weight = 2.0 },
            new TrainingModes.Example { Id = "s4", Text = "", Skill = "skill-a", Weight = 1.0 },
            new TrainingModes.Example { Id = "s5", Text = "alpha beta gamma delta", Skill = "skill-b", Weight = 0.5 },
            new TrainingModes.Example { Id = "s6", Text = "delta delta delta", Skill = "skill-c", Weight = 1.0 },
        };
        var synthModel = new TrainingModes.MarginPerceptron();
        synthModel.Train(synth, 3);
        var synthScores = synthModel.Scores("alpha beta", true);
        var synthRaw = synthModel.Scores("gamma alpha", false);
        Console.WriteLine("ui1137dec25: perceptron golden updates=" +
            synthModel.ContrastiveUpdates + " scores=" +
            string.Join(",", synthScores.OrderBy(kv => kv.Key,
                StringComparer.Ordinal).Select(kv => kv.Key + "=" +
                    kv.Value.ToString("R",
                        System.Globalization.CultureInfo
                            .InvariantCulture))) + " raw=" +
            string.Join(",", synthRaw.OrderBy(kv => kv.Key,
                StringComparer.Ordinal).Select(kv => kv.Key + "=" +
                    kv.Value.ToString("R",
                        System.Globalization.CultureInfo
                            .InvariantCulture))) + " predDelta=" +
            synthModel.Predict("delta") + " predUnseen=" +
            synthModel.Predict("unseen words here"));
        check(synthModel.ContrastiveUpdates == 7 &&
              synthScores.Count == 3 &&
              Near(synthScores["skill-a"], 163.79168097217718) &&
              Near(synthScores["skill-b"], 890.3072734493555) &&
              Near(synthScores["skill-c"], -636.3524530941396) &&
              Near(synthRaw["skill-a"], 127.99449725648978) &&
              Near(synthRaw["skill-b"], 81.89584048608859) &&
              Near(synthRaw["skill-c"], -209.89033774257837) &&
              synthModel.Predict("delta") == "skill-c" &&
              synthModel.Predict("unseen words here") == "skill-a",
            "ui1137dec25: perceptron golden scores unchanged");

        // Corpus-scale identical output + bounded timing: one
        // 6-epoch train on the TrainAll train split. Pre-fix
        // measured 12.8s wall on this throttled box.
        var all = TrainingModes.FromCorpus();
        var train = all.Where(
            e => !TrainingModes.IsHeldOutText(e.Text)).ToList();
        var test = all.Where(
            e => TrainingModes.IsHeldOutText(e.Text)).ToList();
        var sw = Stopwatch.StartNew();
        var model = new TrainingModes.MarginPerceptron();
        model.Train(train, 6);
        sw.Stop();
        long trainMs = sw.ElapsedMilliseconds;
        int correct = test.Count(e => model.Predict(e.Text) == e.Skill);
        var firstScores = model.Scores(test[0].Text, true);
        double sortedSum = firstScores
            .OrderBy(kv => kv.Key, StringComparer.Ordinal)
            .Sum(kv => kv.Value);
        Console.WriteLine("ui1137dec25: perceptron train6 ms=" +
            trainMs + " updates=" + model.ContrastiveUpdates +
            " correct=" + correct + "/" + test.Count +
            " firstCount=" + firstScores.Count +
            " firstSum=" + sortedSum.ToString("R",
                System.Globalization.CultureInfo.InvariantCulture) +
            " firstMax=" + firstScores.Values.Max().ToString("R",
                System.Globalization.CultureInfo.InvariantCulture) +
            " firstTop=" + model.Predict(test[0].Text));
        // Re-baselined 2026-12-27 final integration: corpus
        // 7,263 -> 21,021, split 5770/1493 -> 16760/4261.
        // Re-baselined 2026-12-31: page.setup record makes
        // 21,022, held-out stays 4261 (record trains), golden
        // follows (correct 3924/4261 = 92.1%).
        check(model.ContrastiveUpdates == 3857 &&
              correct == 3924 && test.Count == 4261 &&
              model.Predict(test[0].Text) == "excel-formulas" &&
              firstScores.Count == 138 &&
              Near(sortedSum, 65.15310390726668) &&
              Near(firstScores.Values.Max(), 14772.42582267793),
            "ui1137dec25: perceptron corpus results unchanged");
        // Bound re-baselined 2026-12-27: train split grew
        // 5,770 -> 15,606 rows (2.7x) with the 21,021 corpus.
        // Measured train6: 5,715ms (full-suite run 2),
        // 12,613 / 14,122 / 25,084ms on this box under parallel
        // integration load -- wall time here is load-dominated,
        // so the bound is a regression guard (~5x the quiet
        // measurement; the pre-slot dictionary form scaled to
        // this corpus would exceed it), not a perf SLA.
        check(trainMs < 30000,
            "ui1137dec25: perceptron train6 bounded " + trainMs + "ms");

        // 1. Scientific overflow saturates, never throws.
        int v;
        bool scientificOk;
        try
        {
            scientificOk =
                SettingsInput.TryParseLocalizedInt("5e30", out v) &&
                    v == int.MaxValue &&
                SettingsInput.TryParseLocalizedInt("1e29", out v) &&
                    v == int.MaxValue &&
                SettingsInput.TryParseLocalizedInt("-5e30", out v) &&
                    v == int.MinValue &&
                SettingsInput.TryParseLocalizedInt("0e30", out v) &&
                    v == 0 &&
                SettingsInput.TryParseLocalizedInt("5e2", out v) &&
                    v == 500;
        }
        catch (OverflowException) { scientificOk = false; }
        check(scientificOk, "ui1137dec25: scientific overflow saturates");

        // 2. Whitespace separators and Accept-Language quality.
        check(LanguageTag.Normalize("fa\tAF") == "fa" &&
              LanguageTag.Normalize("fa\nAF") == "fa" &&
              LanguageTag.Normalize("fa\u00A0AF") == "fa" &&
              LanguageTag.Normalize("fa\u2003AF") == "fa" &&
              LanguageTag.Normalize("prs\tAF") == "fa" &&
              LanguageTag.Normalize("false\tAF") == "en",
            "ui1137dec25: whitespace-separated fa stays Persian");
        check(LanguageTag.Normalize("en;q=0.8,fa;q=0.9") == "fa" &&
              LanguageTag.Normalize("fa;q=0,en;q=0.5") == "en" &&
              LanguageTag.Normalize("en,fa") == "en" &&
              LanguageTag.Normalize("fa-AF,fa;q=0.9,en;q=0.8") == "fa" &&
              LanguageTag.Normalize("en-US,en;q=0.9") == "en",
            "ui1137dec25: accept-language quality honoured");

        // 3. Theme octal and signed hex/binary.
        bool dark;
        check(ThemeRegistryValue.TryReadLightTheme("0o0", out dark) &&
                  dark &&
              ThemeRegistryValue.TryReadLightTheme("0o1", out dark) &&
                  !dark &&
              !ThemeRegistryValue.TryReadLightTheme("0o8", out dark),
            "ui1137dec25: octal theme parses");
        check(ThemeRegistryValue.TryReadLightTheme("-0x1", out dark) &&
                  !dark &&
              ThemeRegistryValue.TryReadLightTheme("-0x0", out dark) &&
                  dark &&
              ThemeRegistryValue.TryReadLightTheme("+0b1", out dark) &&
                  !dark &&
              ThemeRegistryValue.TryReadLightTheme("+0o0", out dark) &&
                  dark,
            "ui1137dec25: signed hex/binary/octal theme parses");

        // 4. Unexpanded %VAR% mid-path falls back; a literal
        // percent folder is not a variable reference.
        string profileLocal = "C:\\Users\\Ali\\AppData\\Local";
        // Profile fallback joins with Path.Combine, whose
        // separator is the host OS's; compare canonical form.
        Func<string, string> canon =
            s => (s ?? "").Replace('/', '\\');
        check(canon(AppDataPaths.ResolveBase(
                  "C:\\Users\\%UNKNOWNVAR%\\AppData\\Local",
                  "C:\\Users\\Ali", false, "C:\\Temp")) == profileLocal &&
              canon(AppDataPaths.ResolveBase(
                  "C:\\Users\\Ali\\AppData\\%UNKNOWNVAR%",
                  "C:\\Users\\Ali", false, "C:\\Temp")) == profileLocal &&
              canon(AppDataPaths.ResolveBase(
                  "C:\\Users\\${UNKNOWNVAR}\\AppData\\Local",
                  "C:\\Users\\Ali", false, "C:\\Temp")) == profileLocal,
            "ui1137dec25: unexpanded var base falls back");
        check(AppDataPaths.ResolveBase(
                  "C:\\Users\\100%\\AppData\\Local",
                  "C:\\Users\\Ali", false, "C:\\Temp") ==
              "C:\\Users\\100%\\AppData\\Local" &&
              AppDataPaths.ResolveBase(
                  "%USERPROFILE%\\AppData\\Local",
                  "C:\\Users\\Ali", false, "C:\\Temp") == profileLocal,
            "ui1137dec25: literal percent/known var base resolves");

        // 5. File-URI loopback drive forms and URL host case.
        string plain = DocKeySanitizer.StableKey(
            "excel", "C:\\Users\\Ali\\Docs\\Book.xlsx", "Book.xlsx");
        check(DocKeySanitizer.StableKey(
                  "excel",
                  "file://127.0.0.2/C:/Users/Ali/Docs/Book.xlsx",
                  "Book.xlsx") == plain &&
              DocKeySanitizer.StableKey(
                  "excel",
                  "file://[::ffff:127.0.0.1]/C:/Users/Ali/Docs/Book.xlsx",
                  "Book.xlsx") == plain &&
              DocKeySanitizer.StableKey(
                  "excel",
                  "file://128.0.0.1/C:/Users/Ali/Docs/Book.xlsx",
                  "Book.xlsx") != plain,
            "ui1137dec25: file-uri loopback drive shares key");
        check(DocKeySanitizer.StableKey(
                  "excel",
                  "HTTPS://Contoso.SharePoint.com/sites/x/Book.xlsx",
                  "Book.xlsx") ==
              DocKeySanitizer.StableKey(
                  "excel",
                  "https://contoso.sharepoint.com/sites/x/Book.xlsx",
                  "Book.xlsx") &&
              DocKeySanitizer.StableKey(
                  "excel",
                  "https://contoso.sharepoint.com/Sites/X/Book.xlsx",
                  "Book.xlsx") !=
              DocKeySanitizer.StableKey(
                  "excel",
                  "https://contoso.sharepoint.com/sites/x/Book.xlsx",
                  "Book.xlsx"),
            "ui1137dec25: url scheme/host case shares key");

        // 6. All-unrooted bases never yield a relative tree;
        // hash-suffix namespace cannot be mimicked; relative
        // document paths normalize like rooted ones; empty
        // hex tokens are unparsable, not dark.
        string appDataSrc = File.ReadAllText(Path.Combine(
            root, "src", "OMNIX.Core", "Util", "AppDataPaths.cs"));
        check(AppDataPaths.ResolveBase("", "Users\\Ali", false,
                  "C:temp") == "" &&
              appDataSrc.Contains("baseDir.Length == 0") &&
              (Environment.OSVersion.Platform ==
                   PlatformID.Win32NT ||
               AppDataPaths.ResolveBase("", "", false, "/tmp") ==
                   "/tmp"),
            "ui1137dec25: unrooted bases never relative");
        check(DocKeySanitizer.Sanitize("a/b") !=
                  DocKeySanitizer.Sanitize("a_b-c14cddc033f6") &&
              DocKeySanitizer.Sanitize("excel-0123456789abcdef01234567") ==
                  "excel-0123456789abcdef01234567",
            "ui1137dec25: sanitize suffix namespace reserved");
        check(DocKeySanitizer.StableKey(
                  "excel", "Docs\\Sub\\..\\Book.xlsx", "Book.xlsx") ==
              DocKeySanitizer.StableKey(
                  "excel", "docs/book.xlsx", "Book.xlsx") &&
              DocKeySanitizer.StableKey(
                  "excel", "Docs\\\\.\\Book.xlsx", "Book.xlsx") ==
              DocKeySanitizer.StableKey(
                  "excel", "Docs\\Book.xlsx", "Book.xlsx") &&
              DocKeySanitizer.StableKey(
                  "excel", "Docs\\Other.xlsx", "Other.xlsx") !=
              DocKeySanitizer.StableKey(
                  "excel", "Docs\\Book.xlsx", "Book.xlsx"),
            "ui1137dec25: relative doc path shares key");
        check(!ThemeRegistryValue.TryReadLightTheme("hex:,,", out dark) &&
              !ThemeRegistryValue.TryReadLightTheme("hex(7):,,", out dark) &&
              ThemeRegistryValue.TryReadLightTheme(
                  "hex:00,00,00,00", out dark) && dark,
            "ui1137dec25: empty hex theme unparsable");

        // 7. Installer consent fails closed on unrecognized
        // spellings of the switch.
        string iss = File.ReadAllText(Path.Combine(
            root, "installer", "installer.iss"));
        check(iss.Contains("BoundaryForm") &&
              iss.Contains("Grant :=") &&
              iss.Contains("'=DENY'"),
            "ui1137dec25: installer unrecognized consent withholds");

        // 8. Prerelease suffix ordering and installer
        // version/sweep/consent shapes.
        check(KnowledgePack.CompareVersions(
                  "1.2.0-beta2", "1.2.0-beta10") < 0 &&
              KnowledgePack.CompareVersions(
                  "1.2.0-beta10", "1.2.0-beta2") > 0 &&
              KnowledgePack.CompareVersions(
                  "1.2.0-beta.2", "1.2.0-beta.10") < 0 &&
              KnowledgePack.CompareVersions(
                  "1.2.0-beta", "1.2.0") < 0 &&
              KnowledgePack.CompareVersions(
                  "1.2.0-", "1.2.0") < 0 &&
              KnowledgePack.CompareVersions(
                  "1.2.0+build", "1.2.0") == 0,
            "ui1137dec25: prerelease suffix compares numerically");
        check(iss.Contains("WasInNumber") &&
              iss.Contains("Only '.' separates version parts") &&
              iss.Contains("StringChange(S, '/', '\\')") &&
              iss.Contains("MB_YESNO or MB_DEFBUTTON2"),
            "ui1137dec25: installer version/sweep/consent shapes");

        // Backlog pin: 8.3 short name stays distinct lexically;
        // only real-Windows GetLongPathName can unify it
        // (UNPROVEN here).
        check(DocKeySanitizer.StableKey(
                  "excel", "C:\\Users\\ALI~1\\Docs\\Book.xlsx",
                  "Book.xlsx") != plain,
            "ui1137dec25: 8.3 short name pinned distinct (backlog)");
    }
}
