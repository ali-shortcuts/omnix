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

// Lane UI/installer/trainer bug hunt 2026-12-25 12:37 Kabul
// (base 3ec670c). Fresh structural flaws:
//  1. LanguageTag Accept-Language negotiation picked the
//     highest-q entry overall, so an unsupported language
//     ("de;q=1,fa;q=0.9") hid the supported Persian and fell
//     to English; q parsing also missed "q = 0" spacing and
//     let q=2 / q=Infinity outrank every real weight while
//     q=NaN silently dropped the entry.
//  2. ThemeRegistryValue: huge decimal/hex/dword values
//     overflowed long.TryParse and read as unparsable
//     (pinning System mode to the fallback) instead of
//     light; scientific "0e5"/"1e0", a localized-digit char
//     and "light mode"/"dark_mode" word forms did not parse.
//  3. Version compare >4 parts / huge digits (backlog):
//     installer CompareVersionText stopped at 4 parts and
//     saturated huge parts to one value, so an installed
//     0.2.0.0.1 or 1000000000.0 read as the setup version
//     and the downgrade gate never fired. C# side:
//     KnowledgePack rejected >4 parts / parts >9999 as
//     version 0 (a 1.2.3.4.5 pack read older than 1.2.3.4),
//     prerelease suffix case split beta/BETA, SkillPack
//     compared only 3 parts, localized digits ordinally,
//     and DisplayVersion could emit "", "1" or "01.02"
//     instead of exactly two numbers.
//  4. DocKeySanitizer URL identity: default port
//     (https://host:443), trailing-dot host, unreserved
//     percent-escapes (%7E/%41) and dot segments split one
//     SharePoint document's history into several.
//  5. ChatStorage.MakeSession threw on a null turn, kept
//     default/future/out-of-order timestamps and an
//     untrimmed id; DeriveTitle kept bidi overrides and
//     invisible-only text as the All-chats title.
//  6. Installer uninstall recursively swept {app} on a
//     root-like check alone: a folder whose OMNIX payload
//     identity was gone (repurposed folder, user files
//     added) was deleted whole. Identity must be captured
//     in usUninstall (payload still present) and gate the
//     usPostUninstall recursive sweep. (Pascal: source
//     assert + gate; real Inno UNPROVEN here.)
//  7. Trainer backlog: NaiveBayes Scores/Complement
//     recomputed Math.Log and dictionary lookups per
//     (label, feature) on every call. Cache the exact
//     log terms after training; scores must stay
//     bit-identical (golden below captured pre-fix).
internal static class BughuntUi1237Dec25Tests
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

    public static void Run(Action<bool, string> check)
    {
        string root = RepoRoot();
        check(root != null, "ui1237dec25: repo root found");
        if (root == null) return;

        // 1. Accept-Language negotiation among supported.
        check(LanguageTag.Normalize("de;q=1,fa;q=0.9") == "fa" &&
              LanguageTag.Normalize("de,fa") == "fa" &&
              LanguageTag.Normalize("fr-CA;q=0.9,prs;q=0.8,en;q=0.7") == "fa" &&
              LanguageTag.Normalize("de;q=1,en;q=0.9,fa;q=0.8") == "en" &&
              LanguageTag.Normalize("de;q=1,fr;q=0.9") == "en" &&
              LanguageTag.Normalize("false;q=1,fa;q=0.5") == "fa",
            "ui1237dec25: unsupported language hides no supported one");
        check(LanguageTag.Normalize("fa;q = 0,en;q=0.5") == "en" &&
              LanguageTag.Normalize("en;q=0.9,fa;q=2") == "fa" &&
              LanguageTag.Normalize("fa;q=Infinity,en;q=0.5") == "fa" &&
              LanguageTag.Normalize("fa;q=NaN,en;q=0.5") == "en" &&
              LanguageTag.Normalize("fa;q=-1,en;q=0.5") == "en" &&
              LanguageTag.Normalize("*;q=0.9,fa;q=0.8") == "en" &&
              LanguageTag.Normalize("*;q=0,fa;q=0.5") == "fa",
            "ui1237dec25: q spacing/clamp/wildcard honoured");

        // 2. Theme overflow / scientific / char / word forms.
        bool dark;
        check(ThemeRegistryValue.TryReadLightTheme(
                  "99999999999999999999999", out dark) && !dark &&
              ThemeRegistryValue.TryReadLightTheme(
                  "0x10000000000000000", out dark) && !dark &&
              ThemeRegistryValue.TryReadLightTheme(
                  "dword:10000000000000000", out dark) && !dark &&
              ThemeRegistryValue.TryReadLightTheme(
                  "00000000000000000000000", out dark) && dark &&
              ThemeRegistryValue.TryReadLightTheme(
                  "0x0000000000000000000", out dark) && dark,
            "ui1237dec25: huge theme value saturates not unparsable");
        check(ThemeRegistryValue.TryReadLightTheme("0e5", out dark) &&
                  dark &&
              ThemeRegistryValue.TryReadLightTheme("1e0", out dark) &&
                  !dark &&
              ThemeRegistryValue.TryReadLightTheme("0.0e3", out dark) &&
                  dark &&
              !ThemeRegistryValue.TryReadLightTheme("0.5", out dark),
            "ui1237dec25: scientific theme parses integral only");
        check(ThemeRegistryValue.TryReadLightTheme('\u06F0', out dark) &&
                  dark &&
              ThemeRegistryValue.TryReadLightTheme('\u0661', out dark) &&
                  !dark &&
              ThemeRegistryValue.TryReadLightTheme('\uFF10', out dark) &&
                  dark,
            "ui1237dec25: localized-digit char theme parses");
        check(ThemeRegistryValue.TryReadLightTheme("light mode", out dark) &&
                  !dark &&
              ThemeRegistryValue.TryReadLightTheme("dark_mode", out dark) &&
                  dark &&
              ThemeRegistryValue.TryReadLightTheme("DarkMode", out dark) &&
                  dark &&
              ThemeRegistryValue.TryReadLightTheme("lightmode", out dark) &&
                  !dark,
            "ui1237dec25: theme word separators parse");

        // 3. C# version compare >4 parts / huge / case.
        check(KnowledgePack.CompareVersions("1.2.3.4.5", "1.2.3.4") > 0 &&
              KnowledgePack.CompareVersions("1.2.3.4", "1.2.3.4.5") < 0 &&
              KnowledgePack.CompareVersions("1.10000.0", "1.9999.0") > 0 &&
              KnowledgePack.CompareVersions("1.2.0-BETA2", "1.2.0-beta10") < 0 &&
              KnowledgePack.CompareVersions("1.2.0-Beta", "1.2.0-beta") == 0,
            "ui1237dec25: knowledge version >4 parts/huge/case");
        check(SkillPack.CompareVersions("1.2.3.9", "1.2.3.4") > 0 &&
              SkillPack.CompareVersions("1.2.3.4.5", "1.2.3.4") > 0 &&
              SkillPack.CompareVersions("\u06F2.0", "3.0") < 0 &&
              SkillPack.CompareVersions("\u0662.0", "10.0") < 0 &&
              SkillPack.CompareVersions("9999999999.0", "1.0") > 0,
            "ui1237dec25: skill version >3 parts/localized digits");
        check(new SkillPack { Version = "" }.DisplayVersion == "0.0" &&
              new SkillPack { Version = null }.DisplayVersion == "0.0" &&
              new SkillPack { Version = "1" }.DisplayVersion == "1.0" &&
              new SkillPack { Version = "01.02.3" }.DisplayVersion == "1.2" &&
              new SkillPack { Version = "v1.2" }.DisplayVersion == "0.2" &&
              new SkillPack { Version = "1.2-beta" }.DisplayVersion == "1.2",
            "ui1237dec25: skill display version two numbers");

        // Installer version compare + {app} identity (Pascal).
        string iss = File.ReadAllText(Path.Combine(
            root, "installer", "installer.iss"));
        // Pin corrected ui0137d26: the loop is 1 to 64
        // since ui1807d25 (the 16-part pin matched 0).
        check(iss.Contains("VersionPartText") &&
              iss.Contains("for Part := 1 to 64 do"),
            "ui1237dec25: installer version >4 parts huge digits");
        check(iss.Contains("AppIdentityCaptured") &&
              iss.Contains("CaptureAppIdentity") &&
              iss.Contains("not AppIdentityCaptured"),
            "ui1237dec25: uninstall sweep gated on app identity");

        // 4. URL document identity normalization.
        Func<string, string> key = u =>
            DocKeySanitizer.StableKey("excel", u, "Book.xlsx");
        string plain = key(
            "https://contoso.sharepoint.com/sites/x/Book.xlsx");
        check(key("https://contoso.sharepoint.com:443/sites/x/Book.xlsx") == plain &&
              key("https://contoso.sharepoint.com./sites/x/Book.xlsx") == plain &&
              key("http://contoso.sharepoint.com:80/sites/x/Book.xlsx") ==
                  key("http://contoso.sharepoint.com/sites/x/Book.xlsx") &&
              key("https://contoso.sharepoint.com:8443/sites/x/Book.xlsx") != plain,
            "ui1237dec25: url default port/trailing dot shares key");
        check(key("https://contoso.sharepoint.com/sites/%7Ex/Book.xlsx") ==
                  key("https://contoso.sharepoint.com/sites/~x/Book.xlsx") &&
              key("https://contoso.sharepoint.com/sites/x/%42ook.xlsx") == plain &&
              key("https://contoso.sharepoint.com/sites/y/../x/Book.xlsx") == plain &&
              key("https://contoso.sharepoint.com/sites/./x/Book.xlsx") == plain &&
              key("https://contoso.sharepoint.com/sites/x%2fBook.xlsx") != plain,
            "ui1237dec25: url percent/dot-segment shares key");

        // 5. Chat session/title robustness. ChatStorage is
        // DPAPI-bound and not compiled into this suite, so
        // source-assert the guards (same pattern as Pascal).
        string chat = File.ReadAllText(Path.Combine(
            root, "src", "OMNIX.Core", "Storage", "ChatStorage.cs"));
        check(chat.Contains("SessionTimestampRange") &&
              chat.Contains("id.Trim()") &&
              chat.Contains("StripTitleInvisibles"),
            "ui1237dec25: make session null turn/dates/id/title");

        // 7. NaiveBayes golden (captured pre-fix) + cache.
        string modes = File.ReadAllText(Path.Combine(
            root, "src", "OMNIX.Core", "Agent", "TrainingModes.cs"));
        check(modes.Contains("_logTerms") &&
              modes.Contains("_complementLogTerms"),
            "ui1237dec25: naive bayes log-term cache");
        var synth = new List<TrainingModes.Example>
        {
            new TrainingModes.Example { Id = "s1", Text = "alpha beta beta", Skill = "skill-b", Weight = 1.5 },
            new TrainingModes.Example { Id = "s2", Text = "alpha gamma", Skill = "skill-a", Weight = 1.0 },
            new TrainingModes.Example { Id = "s3", Text = "beta delta", Skill = "skill-c", Weight = 2.0 },
            new TrainingModes.Example { Id = "s4", Text = "", Skill = "skill-a", Weight = 1.0 },
            new TrainingModes.Example { Id = "s5", Text = "alpha beta gamma delta", Skill = "skill-b", Weight = 0.5 },
            new TrainingModes.Example { Id = "s6", Text = "delta delta delta", Skill = "skill-c", Weight = 1.0 },
        };
        var nb = new TrainingModes.NaiveBayes();
        nb.Train(synth);
        var scores = nb.Scores("alpha beta");
        var comp = nb.ComplementScores("alpha beta");
        Console.WriteLine("ui1237dec25: nb golden scores=" +
            string.Join(",", scores.OrderBy(kv => kv.Key,
                StringComparer.Ordinal)
                .Select(kv => kv.Key + "=" +
                    kv.Value.ToString("R",
                        System.Globalization.CultureInfo.InvariantCulture))) +
            " comp=" +
            string.Join(",", comp.OrderBy(kv => kv.Key,
                StringComparer.Ordinal)
                .Select(kv => kv.Key + "=" +
                    kv.Value.ToString("R",
                        System.Globalization.CultureInfo.InvariantCulture))));
        check(scores.Count == 3 && comp.Count == 3 &&
              scores["skill-a"] == -9.069046237416897 &&
              scores["skill-b"] == -6.181324135912975 &&
              scores["skill-c"] == -11.37038602209136 &&
              comp["skill-a"] == 6.6442890936281565 &&
              comp["skill-b"] == 8.752592735456243 &&
              comp["skill-c"] == 5.360852331876163 &&
              nb.Predict("alpha beta") == "skill-b",
            "ui1237dec25: naive bayes golden unchanged");

        // Corpus-scale identical output + bounded timing.
        var all = TrainingModes.FromCorpus();
        var train = all.Where(
            e => !TrainingModes.IsHeldOutText(e.Text)).ToList();
        var test = all.Where(
            e => TrainingModes.IsHeldOutText(e.Text)).ToList();
        var corpusNb = new TrainingModes.NaiveBayes();
        corpusNb.Train(train);
        var sw = Stopwatch.StartNew();
        int correct = test.Count(e => corpusNb.Predict(e.Text) == e.Skill);
        int compCorrect = test.Take(200).Count(e =>
            corpusNb.ComplementScores(e.Text)
                .OrderByDescending(kv => kv.Value).First().Key == e.Skill);
        sw.Stop();
        var first = corpusNb.Scores(test[0].Text);
        double sortedSum = first
            .OrderBy(kv => kv.Key, StringComparer.Ordinal)
            .Sum(kv => kv.Value);
        Console.WriteLine("ui1237dec25: nb predict ms=" +
            sw.ElapsedMilliseconds + " correct=" + correct + "/" +
            test.Count + " comp200=" + compCorrect +
            " firstSum=" + sortedSum.ToString("R",
                System.Globalization.CultureInfo.InvariantCulture) +
            " firstTop=" + corpusNb.Predict(test[0].Text));
        // Re-baselined 2026-12-27 final integration: corpus
        // 7,263 -> 21,021, split 5770/1493 -> 16760/4261.
        // Re-baselined 2026-12-31: page.setup record makes
        // 21,022, held-out stays 4261, correct unchanged
        // (3621/4261 = 85.0%), IDF golden follows.
        check(test.Count == 4261 && correct == 3621 &&
              compCorrect == 189 &&
              corpusNb.Predict(test[0].Text) == "excel-formulas" &&
              Math.Abs(sortedSum - -60693.963746402565) < 1e-6,
            "ui1237dec25: naive bayes corpus results unchanged");
    }
}
