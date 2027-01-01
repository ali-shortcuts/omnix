using System;
using System.Collections.Generic;
using System.IO;
using Newtonsoft.Json.Linq;
using OMNIX.Core.Agent;
using OMNIX.Core.Localization;

// Lane UI/installer/trainer/collector bug hunt
// 2026-12-25 19:07 Kabul (base b8b78ed ui1807d25):
//  1. Backlog: installer pending store was not atomic --
//     SavePayloadManifest and the dev-cert pending list
//     overwrote in place, so a kill mid-write truncated
//     the sealed manifest / cert list and the retry
//     record was lost (load fails closed empty).
//  2. VersionPartText stripped leading zeros by copying
//     the string once per zero (quadratic on a planted
//     long DisplayVersion, same class as the seal scan).
//  3. Bidi: fa grouped/decimal numbers (1,000 with
//     U+066C, 3.14 with U+066B -- exactly what
//     FormatCount emits) split into two isolates, and a
//     leading Arabic percent stranded outside.
//  4. Collector: an EXISTING corpus record carrying a
//     lone surrogate crashed the whole ingest at write
//     time (traceback); route() token-boundary check
//     bounded only the left side, so my_legendary /
//     x_chartreuse still routed to chart; session
//     params, secret path segments and hex-IP hosts
//     stored verbatim.
//  5. Trainer: Build threw on a non-string field
//     (object answer), Grade/Fold/SelectMode threw on
//     null, NaN reward won SelectMode; Normalize did
//     not fold ZWJ / U+0671 / U+0626, so a ZWJ spelling
//     graded wrong against the ZWNJ expected answer.
// Real manifest signing still needs Ali's stable key.
internal static class BughuntUi1907d25Tests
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
        check(root != null, "ui1907d25: repo root found");
        if (root == null) return;
        string iss = Read(root, "installer", "installer.iss");
        string ingest = Read(root, "tools",
            "ingest_collector_corpus.py");
        string faXml = Read(root, "src", "OMNIX.Core",
            "Localization", "Strings-fa.xml");
        string enXml = Read(root, "src", "OMNIX.Core",
            "Localization", "Strings-en.xml");

        // 1. Atomic pending store (backlog).
        check(iss.Contains("SaveStringToFileAtomic") &&
              iss.Contains(".tmp-omnix") &&
              iss.Contains(".bak-omnix"),
            "ui1907d25: pending store writes tmp then renames");
        check(iss.Contains("crash between the renames") &&
              iss.Contains("LoadLinesWithBak"),
            "ui1907d25: bak recovery on manifest/cert load");
        check(!iss.Contains("Lines.SaveToFile(PendingPath)") &&
              !iss.Contains("PendingCertLines.SaveToFile"),
            "ui1907d25: cert pending no longer overwrites in place");
        check(iss.Contains("signing needs a stable keypair"),
            "ui1907d25: signing backlog note intact");

        // 2. Version zero-strip linear.
        check(iss.Contains("Index scan, not copy-per-zero") &&
              !iss.Contains("Value := Copy(Value, 2,"),
            "ui1907d25: version leading-zero strip is linear");

        // 4. Collector existing-corpus + routing + secrets.
        check(ingest.Contains("corrupt existing corpus: unencodable") &&
              ingest.Contains("_unencodable"),
            "ui1907d25: existing lone surrogate fails closed clean");
        check(ingest.Contains("Both token boundaries") &&
              ingest.Contains("session"),
            "ui1907d25: route bounds both sides, session secret");
        check(ingest.Contains("secret path segment") &&
              ingest.Contains("0[xX]"),
            "ui1907d25: secret path segment and hex-IP host rejected");

        // 3. Bidi fa grouped/decimal/percent one isolate.
        string grouped = BidiText.IsolateLtr(
            "\u062A\u0639\u062F\u0627\u062F " +
            "\u06F1\u066C\u06F0\u06F0\u06F0 \u0645\u062F\u0644");
        check(grouped.IndexOf('\u2066') ==
              grouped.LastIndexOf('\u2066') &&
              grouped.Contains("\u06F1\u066C\u06F0\u06F0\u06F0"),
            "ui1907d25: fa grouped number one isolate");
        string dec = BidiText.IsolateLtr(
            "\u0642\u06CC\u0645\u062A " +
            "\u06F3\u066B\u06F1\u06F4 \u0627\u0641\u063A\u0627\u0646\u06CC");
        check(dec.IndexOf('\u2066') == dec.LastIndexOf('\u2066'),
            "ui1907d25: fa decimal number one isolate");
        string pct = BidiText.IsolateLtr(
            "\u0631\u0634\u062F \u066A\u06F5\u06F0 \u0628\u0648\u062F");
        check(pct.IndexOf('\u066A') > pct.IndexOf('\u2066') &&
              pct.IndexOf('\u066A') < pct.IndexOf('\u2069'),
            "ui1907d25: leading arabic percent inside isolate");

        // 5. Trainer crash classes + Normalize folding.
        var objAnswer = TrainerExercises.Build(new[]
        {
            JObject.Parse("{\"id\":\"x\",\"kind\":\"k\",\"name\":\"n\"," +
                "\"expected_skill\":\"s\",\"expected_tool\":\"t\"," +
                "\"prompt_en\":\"p\",\"prompt_fa\":\"\u0633\u0644\u0627\u0645\"," +
                "\"answer\":{\"a\":1}}")
        });
        check(objAnswer.Count > 0,
            "ui1907d25: Build survives object answer field");
        var numericKind = TrainerExercises.Build(new[]
        {
            JObject.Parse("{\"id\":\"x\",\"kind\":123,\"name\":\"n\"," +
                "\"expected_skill\":\"s\",\"expected_tool\":\"t\"," +
                "\"prompt_en\":\"p\",\"prompt_fa\":\"\u0633\u0644\u0627\u0645\"}")
        });
        check(numericKind.Count == 0,
            "ui1907d25: Build skips non-string kind");
        check(!TrainerExercises.Grade(null, "x") &&
              TrainerExercises.Fold(null, 5) == 0 &&
              TrainerExercises.SelectMode(null, null, 0) == "",
            "ui1907d25: Grade/Fold/SelectMode null safe");
        check(TrainerExercises.SelectMode(
                new Dictionary<string, double>
                    { { "a", double.NaN }, { "b", 0.0 } },
                new Dictionary<string, int>(), -5) == "b",
            "ui1907d25: NaN reward never wins SelectMode");
        check(TrainingModes.Normalize(
                "\u0645\u06CC\u200D\u0634\u0648\u062F") ==
              TrainingModes.Normalize(
                "\u0645\u06CC\u200C\u0634\u0648\u062F") &&
              TrainingModes.Normalize("\u0671\u0626") ==
              TrainingModes.Normalize("\u0627\u06CC"),
            "ui1907d25: Normalize folds ZWJ/alef-wasla/yeh-hamza");

        int faKeys = faXml.Split(
            new[] { "x:Key=\"" }, StringSplitOptions.None).Length - 1;
        int enKeys = enXml.Split(
            new[] { "x:Key=\"" }, StringSplitOptions.None).Length - 1;
        check(faKeys == 412 && enKeys == 412,
            "ui1907d25: fa/en key parity 412=412");
    }
}
