// Lane UI/installer/trainer/collector bug hunt
// 2026-12-27 07:37 Kabul (base 81ca702 ui0707d27):
//  1. Collector/trainer fold parity: trainer
//     folds U+1D7B small-cap I-stroke to i and
//     U+1D85 l-palatal-hook to l (like their
//     modifier twins U+1DA7/U+1DAA), collector
//     fold table missed both, so collector
//     keyed them apart. Corpus 0x each.
//  2. Installer exact code-name precision:
//     any OMNIX.<anything>.dll/.vsto/
//     .manifest/.dll.config in root/fa-IR/
//     native swept (OMNIX.notes.dll user
//     file); only the 13 shipped root code
//     names + fa-IR OMNIX.Core.resources.dll
//     sweep now, native OMNIX.* refused.
//     Package guard mirrors it.
//  3. Captcha token shapes (backlog):
//     reCAPTCHA 6L..40 and Turnstile
//     0x4AAAAAAA.. site/secret share one
//     shape, so exact-shape conservative
//     gate both sides (public key redacted
//     is harmless, short slugs pass);
//     hCaptcha secret 0x+40hex gated, its
//     UUID sitekey stays public/pass.
//     Collector stored all verbatim before;
//     SettingsInput separator forms too.
//     Corpus 0 false positives.
//  4. UI exact-rule pins (Ali): top row Chat|
//     Templates|Settings|menu only, no OMNIX
//     label, black chat background (dark)
//     with day/night theme key parity,
//     Waiting for model only, Ctrl+C stop
//     present and no Stop button, no
//     switch-provider dialog text, masked
//     API key with eye toggle, fa/en 412
//     keys, placeholder parity.
using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using OMNIX.Core.Agent;
using OMNIX.Core.Ui;

internal static class BughuntUi0737d27Tests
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

    private static string Toks(string text)
    {
        return string.Join("|", TrainingModes.Tokenize(text));
    }

    private static Dictionary<string, string> Strings(string xml)
    {
        var map = new Dictionary<string, string>();
        foreach (Match m in Regex.Matches(xml,
            "x:Key=\"([^\"]+)\"[^>]*>([^<]*)<"))
            map[m.Groups[1].Value] = m.Groups[2].Value;
        return map;
    }

    private static string Placeholders(string value)
    {
        var seen = new List<string>();
        foreach (Match m in Regex.Matches(value, "\\{(\\d+)"))
            if (!seen.Contains(m.Groups[1].Value))
                seen.Add(m.Groups[1].Value);
        seen.Sort();
        return string.Join(",", seen.ToArray());
    }

    private static HashSet<string> Keys(string xaml)
    {
        var set = new HashSet<string>();
        foreach (Match m in Regex.Matches(xaml,
            "x:Key=\"([^\"]+)\""))
            set.Add(m.Groups[1].Value);
        return set;
    }

    public static void Run(Action<bool, string> check)
    {
        string root = RepoRoot();
        check(root != null, "ui0737d27: repo root found");
        if (root == null) return;
        string iss = Read(root, "installer", "installer.iss");
        string ingest = Read(root, "tools",
            "ingest_collector_corpus.py");
        string settingsInput = Read(root, "src",
            "OMNIX.Core", "Ui", "SettingsInput.cs");
        string enXml = Read(root, "src", "OMNIX.Core",
            "Localization", "Strings-en.xml");
        string faXml = Read(root, "src", "OMNIX.Core",
            "Localization", "Strings-fa.xml");
        string workspace = Read(root, "src", "OMNIX.Core",
            "Ui", "Views", "WorkspaceView.xaml");
        string dark = Read(root, "src", "OMNIX.Core",
            "Theming", "Themes", "Dark.xaml");
        string light = Read(root, "src", "OMNIX.Core",
            "Theming", "Themes", "Light.xaml");
        string chatView = Read(root, "src", "OMNIX.Core",
            "Ui", "Views", "ChatView.xaml.cs");
        string chatXaml = Read(root, "src", "OMNIX.Core",
            "Ui", "Views", "ChatView.xaml");
        string settings = Read(root, "src", "OMNIX.Core",
            "Ui", "Views", "SettingsView.xaml");

        // 1. Collector parity for U+1D7B/U+1D85
        // (trainer folds both; corpus 0x each).
        check(TrainingModes.Normalize(
                  "a\u1D7Bb") == "aib" &&
              Toks("a \u1D7B b") == "a|i|b" &&
              TrainingModes.Normalize(
                  "a\u1D85b") == "alb" &&
              Toks("a \u1D85 b") == "a|l|b" &&
              ingest.Contains("(0x1d7b, 'i')") &&
              ingest.Contains("(0x1d85, 'l')"),
            "ui0737d27: collector 1D7B/1D85 fold parity");
        var examples = TrainingModes.FromCorpus();
        int heldOut = 0;
        foreach (var e in examples)
            if (TrainingModes.IsHeldOutText(e.Text)) heldOut++;
        check(examples.Count == 21022 && heldOut == 4261,
            "ui0737d27: corpus/split unchanged (got " +
            examples.Count + "/" + heldOut + ")");

        // 2. Installer exact code-name
        // precision: 13 shipped root names +
        // fa-IR satellite only; package guard
        // mirrors; earlier guards kept.
        string pkg = Read(root, "build", "package.ps1");
        check(iss.Contains(
                  "Exact code-name segment") &&
              iss.Contains("(ui0737d27)") &&
              iss.Contains("'omnix.core.dll'") &&
              iss.Contains("'omnix.excel.dll'") &&
              iss.Contains("'omnix.word.vsto'") &&
              iss.Contains(
                  "'omnix.powerpoint.dll.config'") &&
              iss.Contains(
                  "'omnix.core.resources.dll'") &&
              !iss.Contains("Extensions[3]") &&
              pkg.Contains("ui0737d27") &&
              pkg.Contains("sweepExactCodeNames") &&
              pkg.Contains("OMNIX.Core.resources.dll") &&
              iss.Contains(
                  "Extension precision segment") &&
              iss.Contains(
                  "OMNIX subfolder shape segment") &&
              iss.Contains(
                  "Known payload name root segment") &&
              iss.Contains(
                  "Final-file OMNIX stem segment") &&
              iss.Contains("Seg <> 'fa-IR'") &&
              iss.Contains("SegCount > 4") &&
              iss.Contains(
                  "SegmentIsReservedDevice(Seg)"),
            "ui0737d27: installer exact code names, guards kept");
        // 3. Captcha shapes: collector exact
        // shapes + SettingsInput length-gated
        // parity; UUID sitekey and short slugs
        // pass, corpus 0 FP.
        check(ingest.Contains(
                  "6L[0-9A-Za-z_-]{38}") &&
              ingest.Contains(
                  "0x4AAAAAAA[0-9A-Za-z_-]{16,}") &&
              ingest.Contains(
                  "0x[0-9a-fA-F]{40}") &&
              settingsInput.Contains("\"6l\"") &&
              settingsInput.Contains(
                  "\"0x4aaaaaaa\"") &&
              SettingsInput.SafeMonitorToken(
                  "6Le-aB3dE6gH9jK2mN5pQ8sT1vW4yZ7cF0hJ3lM6") ==
                  "<invalid>" &&
              SettingsInput.SafeMonitorToken(
                  "0x4AAAAAAA-aB3dE6gH9jK2mN5pQ") ==
                  "<invalid>" &&
              SettingsInput.SafeMonitorToken(
                  "0x0123456789abcdef0123456789abcdef01234567") ==
                  "<invalid>" &&
              // UUID sitekey passes the
              // collector; as a monitor token a
              // bare UUID was already invalid.
              SettingsInput.SafeMonitorToken(
                  "123e4567-e89b-12d3-a456-426614174000") ==
                  "<invalid>" &&
              SettingsInput.SafeMonitorToken(
                  "gpt-4o-mini") == "gpt-4o-mini" &&
              SettingsInput.SafeMonitorToken(
                  "6l-model") == "6l-model" &&
              SettingsInput.SafeMonitorToken(
                  "0x4aaaaaaa-model") ==
                  "0x4aaaaaaa-model",
            "ui0737d27: captcha shape parity, UUID collector-pass");
        // 8. UI exact-rule pins + fa/en parity.
        int iChat = workspace.IndexOf("x:Name=\"TabChat\"",
            StringComparison.Ordinal);
        int iTemplates = workspace.IndexOf(
            "x:Name=\"TemplatesButton\"", StringComparison.Ordinal);
        int iSettings = workspace.IndexOf(
            "x:Name=\"TabSettings\"", StringComparison.Ordinal);
        int iMenu = workspace.IndexOf(
            "x:Name=\"WorkspaceMenuButton\"",
            StringComparison.Ordinal);
        check(iChat >= 0 && iChat < iTemplates &&
              iTemplates < iSettings && iSettings < iMenu &&
              workspace.Contains("Content=\"\u2630\"") &&
              !workspace.Contains("Content=\"OMNIX\"") &&
              !workspace.Contains("Text=\"OMNIX\"") &&
              dark.Contains(
                  "x:Key=\"C.Background\">#000000<"),
            "ui0737d27 pin: top row, no OMNIX label, black bg");
        var darkKeys = Keys(dark);
        var lightKeys = Keys(light);
        check(darkKeys.Count == 42 &&
              darkKeys.SetEquals(lightKeys) &&
              light.Contains(
                  "x:Key=\"C.Background\">#FFFFFF<"),
            "ui0737d27 pin: day/night theme key parity");
        check(enXml.Contains(
                "x:Key=\"S.Execution.Phase.Waiting\">" +
                "Waiting for model<") &&
              faXml.Contains("x:Key=\"S.Execution.Phase.Waiting\">") &&
              !enXml.Contains("Still waiting") &&
              !faXml.Contains("Still waiting") &&
              chatView.Contains("Key.C") &&
              !chatXaml.Contains("StopButton") &&
              !workspace.Contains("Switch provider"),
            "ui0737d27 pin: Waiting for model, Ctrl+C, no Stop/switch");
        check(settings.Contains(
                  "x:Name=\"ApiKeyBox\"") &&
              settings.Contains("PasswordChar=\"*\"") &&
              settings.Contains(
                  "x:Name=\"ApiKeyEyeButton\"") &&
              settings.Contains(
                  "x:Name=\"ApiKeyPlainBox\"") &&
              settings.Contains("Visibility=\"Collapsed\""),
            "ui0737d27 pin: masked API key with eye toggle");
        var en = Strings(enXml);
        var fa = Strings(faXml);
        bool parity = en.Count == 412 && fa.Count == 412;
        foreach (var kv in en)
        {
            string faValue;
            if (!fa.TryGetValue(kv.Key, out faValue) ||
                Placeholders(kv.Value) !=
                Placeholders(faValue))
                parity = false;
        }
        check(parity,
            "ui0737d27 pin: fa/en 412 keys, placeholder parity");
    }
}
