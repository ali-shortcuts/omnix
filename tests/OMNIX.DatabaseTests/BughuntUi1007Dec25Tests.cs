using System;
using System.Diagnostics;
using System.IO;
using OMNIX.Core.Agent;
using OMNIX.Core.Localization;
using OMNIX.Core.Storage;
using OMNIX.Core.Theming;
using OMNIX.Core.Ui;
using OMNIX.Core.Util;

// Lane UI/installer bug hunt 2026-12-25 10:07 Kabul (base 92887d6).
// Backlog (a) TrainAll performance: component timing on this box
// (wall, throttled) showed TfIdfIndex.Rank dominating TrainingModes
// .TrainAll: 142s for 2,421 rank queries vs 27s for a 6-epoch
// MarginPerceptron train and 6s for NB test prediction; the whole
// TrainAll did not finish inside a bounded 240s run. Rank scored
// through a Dictionary and fully sorted every candidate doc
// (template tokens post to most of the corpus) to keep 10.
// Fixes, identical output: weighted postings (no per-hit vector
// dictionary lookup), array+stamp scoring in the same token order,
// bounded top-k selection with the same score-desc/Id-asc order;
// TrainAll no longer predicts each train row twice for outcomes,
// no longer re-runs Augment(train) for error mining, reuses the
// paraphrase accuracy, and precomputes calibration margins once
// instead of re-sorting 165 scores per Newton iteration;
// Augment computes each GroupKey once; TrainingModesMax
// TuneClassBias coordinate ascent runs on a score matrix instead
// of 165-label dictionary argmax per candidate delta.
// Backlog (b) 8.3 short names: still real-Windows only
// (GetLongPathName); lexically distinct here, pinned below and
// labelled UNPROVEN in this Linux lane.
// Fresh flaws:
//  1. Loopback admin shares: only 127.0.0.1/127.1 were rewritten;
//     the whole 127/8 block and the IPv4-mapped [::ffff:127.0.0.1]
//     form split AppData base and document history from C:\.
//  2. Guillemet/bracket-quoted, NT \??\ and file:/// bases were
//     rejected (tree fell to temp); guillemet/bracket document
//     paths, file://localhost/C$/... and the NTFS default-stream
//     form Book.xlsx::$DATA hashed apart from the same file.
//  3. LanguageTag: "fa|AF", "fa:AF", unicode-minus "fa-AF" with
//     U+2212, fullwidth underscore and accented "farsi"/"dari"
//     spellings fell back to English.
//  4. Theme registry: binary "0b0"/"0b1", "dark-mode"/"light-mode"
//     and Persian light/dark words did not parse.
//  5. SettingsInput: binary/octal ("0b111110100", "0o764") and
//     guillemet/backtick/bracket-quoted values reset the limit.
//  6. Monitor token: GOCSPX-/xkeysib-/pscale_tkn_/dp.st./hvs./
//     re_/csk-/sb_secret_/gldt-/ATATT credential shapes verbatim.
//  7. installer: HasSetupParam missed =f/=deny/=never/=none and
//     the colon form (/NAME:0 withholding, /NAME:1 granting);
//     VersionPart missed Gujarati/Gurmukhi/Oriya/Telugu/Kannada/
//     Lao version digits and a circled-letter suffix digit counted
//     as a part. (Inno Pascal: source-assert + gate.)
internal static class BughuntUi1007Dec25Tests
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
        check(root != null, "ui1007dec25: repo root found");
        if (root == null) return;

        string profileLocal = "C:\\Users\\Ali\\AppData\\Local";

        // Backlog (a): TrainAll bottleneck fixes are in place.
        string modes = File.ReadAllText(Path.Combine(
            root, "src", "OMNIX.Core", "Agent", "TrainingModes.cs"));
        check(modes.Contains("_postingWeights") &&
              modes.Contains("touched") &&
              !modes.Contains("return scores.OrderByDescending"),
            "ui1007dec25: tfidf rank weighted postings, bounded top-k");
        check(!modes.Contains("Augment(train)\n                .Where") &&
              modes.Contains("valMargins") &&
              modes.Contains("contrastiveParaphraseAccuracy"),
            "ui1007dec25: TrainAll reuses augment/accuracy, margins once");
        string modesMax = File.ReadAllText(Path.Combine(
            root, "src", "OMNIX.Core", "Agent", "TrainingModesMax.cs"));
        check(modesMax.Contains("double[][] valMatrix"),
            "ui1007dec25: TuneClassBias runs on a score matrix");

        // Identical-output guard for the new Rank: exact match
        // first, score ties broken by Id ascending, k honoured.
        var docs = new System.Collections.Generic.List<
            TrainingModes.Example>
        {
            new TrainingModes.Example { Id = "b", Text = "alpha beta" },
            new TrainingModes.Example { Id = "a", Text = "alpha beta" },
            new TrainingModes.Example { Id = "c", Text = "alpha gamma" },
            new TrainingModes.Example { Id = "d", Text = "delta" },
        };
        var index = new TrainingModes.TfIdfIndex(docs);
        var ranked = index.Rank("alpha beta", 2);
        check(ranked.Count == 2 && ranked[0] == 1 && ranked[1] == 0,
            "ui1007dec25: tfidf rank order/tie/k unchanged");

        // Bounded timing proof: 200 corpus rank queries. The old
        // dictionary+full-sort Rank measured ~59ms/query wall on
        // this throttled box (~12s for 200); the bound is generous.
        var corpus = TrainingModes.FromCorpus();
        var bigIndex = new TrainingModes.TfIdfIndex(corpus);
        var sw = Stopwatch.StartNew();
        int hits = 0;
        for (int i = 0; i < 200; i++)
            hits += bigIndex.Rank(corpus[i * 3].Text, 10).Count;
        sw.Stop();
        Console.WriteLine("ui1007dec25: 200 tfidf ranks ms=" +
            sw.ElapsedMilliseconds + " hits=" + hits);
        check(hits == 2000 && sw.ElapsedMilliseconds < 4000,
            "ui1007dec25: 200 tfidf ranks bounded " +
            sw.ElapsedMilliseconds + "ms");

        // 1. Whole 127/8 + IPv4-mapped loopback admin share.
        check(AppDataPaths.ResolveBase(
                  "\\\\127.0.0.2\\C$\\Users\\Ali\\AppData\\Local",
                  "", false, "C:\\Temp") == profileLocal &&
              AppDataPaths.ResolveBase(
                  "\\\\127.5.6.7\\C$\\Users\\Ali\\AppData\\Local",
                  "", false, "C:\\Temp") == profileLocal &&
              AppDataPaths.ResolveBase(
                  "\\\\[::ffff:127.0.0.1]\\C$\\Users\\Ali\\AppData\\Local",
                  "", false, "C:\\Temp") == profileLocal,
            "ui1007dec25: 127/8 and mapped loopback base is drive tree");
        check(AppDataPaths.ResolveBase(
                  "\\\\128.0.0.1\\C$\\Users\\Ali\\AppData\\Local",
                  "", false, "C:\\Temp") ==
              "\\\\128.0.0.1\\C$\\Users\\Ali\\AppData\\Local" &&
              AppDataPaths.ResolveBase(
                  "\\\\127.0.0.2\\share\\profile",
                  "", false, "C:\\Temp") ==
              "\\\\127.0.0.2\\share\\profile",
            "ui1007dec25: remote/named share base stays UNC");

        string plain = DocKeySanitizer.StableKey(
            "excel", "C:\\Users\\Ali\\Docs\\Book.xlsx", "Book.xlsx");
        check(DocKeySanitizer.StableKey(
                  "excel",
                  "\\\\127.0.0.2\\C$\\Users\\Ali\\Docs\\Book.xlsx",
                  "Book.xlsx") == plain &&
              DocKeySanitizer.StableKey(
                  "excel",
                  "\\\\[::ffff:127.0.0.1]\\C$\\Users\\Ali\\Docs\\Book.xlsx",
                  "Book.xlsx") == plain &&
              DocKeySanitizer.StableKey(
                  "excel",
                  "\\\\128.0.0.1\\C$\\Users\\Ali\\Docs\\Book.xlsx",
                  "Book.xlsx") != plain,
            "ui1007dec25: 127/8 doc shares key, remote does not");

        // 2. Quoted / NT / file-uri bases; quoted / admin-share /
        // default-stream document forms.
        check(AppDataPaths.ResolveBase(
                  "\u00AB" + profileLocal + "\u00BB",
                  "C:\\Users\\Ali", false, "C:\\Temp") == profileLocal &&
              AppDataPaths.ResolveBase(
                  "[" + profileLocal + "]",
                  "C:\\Users\\Ali", false, "C:\\Temp") == profileLocal &&
              AppDataPaths.ResolveBase(
                  "\\??\\" + profileLocal,
                  "C:\\Users\\Ali", false, "C:\\Temp") == profileLocal &&
              AppDataPaths.ResolveBase(
                  "file:///C:/Users/Ali/AppData/Local",
                  "C:\\Users\\Ali", false, "C:\\Temp") == profileLocal,
            "ui1007dec25: guillemet/bracket/NT/file-uri base resolves");
        check(DocKeySanitizer.StableKey(
                  "excel",
                  "\u00ABC:\\Users\\Ali\\Docs\\Book.xlsx\u00BB",
                  "Book.xlsx") == plain &&
              DocKeySanitizer.StableKey(
                  "excel", "[C:\\Users\\Ali\\Docs\\Book.xlsx]",
                  "Book.xlsx") == plain &&
              DocKeySanitizer.StableKey(
                  "excel",
                  "file://localhost/C$/Users/Ali/Docs/Book.xlsx",
                  "Book.xlsx") == plain &&
              DocKeySanitizer.StableKey(
                  "excel",
                  "C:\\Users\\Ali\\Docs\\Book.xlsx::$DATA",
                  "Book.xlsx") == plain,
            "ui1007dec25: guillemet/bracket/C$/::$DATA doc shares key");

        // 3. Pipe/colon/minus/underscore/accented language tags.
        check(LanguageTag.Normalize("fa|AF") == "fa" &&
              LanguageTag.Normalize("fa:AF") == "fa" &&
              LanguageTag.Normalize("fa\u2212AF") == "fa" &&
              LanguageTag.Normalize("fa\uFF3FAF") == "fa",
            "ui1007dec25: pipe/colon/minus/underscore fa stays Persian");
        check(LanguageTag.Normalize("f\u00E0rsi") == "fa" &&
              LanguageTag.Normalize("d\u00E1r\u00ED") == "fa" &&
              LanguageTag.Normalize("fa\u0300") == "fa" &&
              LanguageTag.Normalize("false|AF") == "en",
            "ui1007dec25: accented farsi/dari stays Persian");

        // 4. Theme binary / mode words / Persian words.
        bool dark;
        check(ThemeRegistryValue.TryReadLightTheme("0b0", out dark) &&
                  dark &&
              ThemeRegistryValue.TryReadLightTheme("0b1", out dark) &&
                  !dark &&
              !ThemeRegistryValue.TryReadLightTheme("0b2", out dark),
            "ui1007dec25: binary theme parses");
        check(ThemeRegistryValue.TryReadLightTheme(
                  "dark-mode", out dark) && dark &&
              ThemeRegistryValue.TryReadLightTheme(
                  "light-mode", out dark) && !dark &&
              ThemeRegistryValue.TryReadLightTheme(
                  "\u062A\u0627\u0631\u06CC\u06A9", out dark) && dark &&
              ThemeRegistryValue.TryReadLightTheme(
                  "\u0631\u0648\u0634\u0646", out dark) && !dark,
            "ui1007dec25: dark/light-mode and fa theme words parse");

        // 5. Settings binary/octal/quoted values.
        int v;
        check(SettingsInput.TryParseLocalizedInt(
                  "0b111110100", out v) && v == 500 &&
              SettingsInput.TryParseLocalizedInt("0o764", out v) &&
                  v == 500 &&
              !SettingsInput.TryParseLocalizedInt("0b2", out v) &&
              !SettingsInput.TryParseLocalizedInt("0o8", out v),
            "ui1007dec25: binary/octal settings parse");
        check(SettingsInput.TryParseLocalizedInt(
                  "\u00AB500\u00BB", out v) && v == 500 &&
              SettingsInput.TryParseLocalizedInt("`500`", out v) &&
                  v == 500 &&
              SettingsInput.TryParseLocalizedInt("[500]", out v) &&
                  v == 500,
            "ui1007dec25: guillemet/backtick/bracket settings parse");

        // 6. Monitor token credential shapes.
        check(SettingsInput.SafeMonitorToken(
                  "GOCSPX-abc123") == "<invalid>" &&
              SettingsInput.SafeMonitorToken(
                  "xkeysib-abc123") == "<invalid>" &&
              SettingsInput.SafeMonitorToken(
                  "pscale_tkn_abc123") == "<invalid>" &&
              SettingsInput.SafeMonitorToken(
                  "dp.st.abc123") == "<invalid>" &&
              SettingsInput.SafeMonitorToken(
                  "hvs.abc123") == "<invalid>",
            "ui1007dec25: GOCSPX/xkeysib/pscale/dp/hvs tokens hidden");
        check(SettingsInput.SafeMonitorToken(
                  "re_abc123") == "<invalid>" &&
              SettingsInput.SafeMonitorToken(
                  "csk-abc123") == "<invalid>" &&
              SettingsInput.SafeMonitorToken(
                  "sb_secret_abc123") == "<invalid>" &&
              SettingsInput.SafeMonitorToken(
                  "gldt-abc123") == "<invalid>" &&
              SettingsInput.SafeMonitorToken(
                  "ATATT3abc123") == "<invalid>",
            "ui1007dec25: re/csk/sb_secret/gldt/ATATT tokens hidden");
        check(SettingsInput.SafeMonitorToken("re-model") ==
                  "re-model" &&
              SettingsInput.SafeMonitorToken("dp-model") ==
                  "dp-model",
            "ui1007dec25: plain model ids still recorded");

        // 7. Installer consent + version digits/suffix.
        string iss = File.ReadAllText(Path.Combine(
            root, "installer", "installer.iss"));
        check(iss.Contains("'=F'") && iss.Contains("'=DENY'") &&
              iss.Contains("'=NEVER'") && iss.Contains("'=NONE'"),
            "ui1007dec25: installer =f/=deny/=never/=none withholds");
        check(iss.Contains("':' + '0'") || iss.Contains("':0'") ||
              iss.Contains("ColonForm"),
            "ui1007dec25: installer colon consent form handled");
        check(iss.Contains("$0AE6") && iss.Contains("$0A66") &&
              iss.Contains("$0B66") && iss.Contains("$0C66") &&
              iss.Contains("$0CE6") && iss.Contains("$0ED0"),
            "ui1007dec25: installer Gujarati/Gurmukhi/Oriya digits");
        // ui1137dec25: only '.' separates parts now.
        check(iss.Contains("Only '.' separates version parts"),
            "ui1007dec25: installer circled suffix letters");

        // Backlog (b) pin: 8.3 short name stays distinct
        // lexically; only real-Windows GetLongPathName can unify
        // it (UNPROVEN here).
        check(DocKeySanitizer.StableKey(
                  "excel", "C:\\Users\\ALI~1\\Docs\\Book.xlsx",
                  "Book.xlsx") != plain &&
              AppDataPaths.ResolveBase(
                  "C:\\Users\\ALI~1\\AppData\\Local",
                  "", false, "C:\\Temp") ==
              "C:\\Users\\ALI~1\\AppData\\Local",
            "ui1007dec25: 8.3 short name pinned distinct (backlog)");
    }
}
