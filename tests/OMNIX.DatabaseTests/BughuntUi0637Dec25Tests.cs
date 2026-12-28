using System;
using System.IO;
using OMNIX.Core.Ui;
using OMNIX.Core.Util;

// Lane UI/installer bug hunt 2026-12-25 06:37 Kabul (base d3338b8).
// Backlog re-verified: check-for-updates UI still absent in this
// lane tree (integration divergence, guard below, not rebuilt);
// ClickOnce relative form + maintenance retry still need real
// Windows confirmation (nothing testable changed there).
// Fresh particle hunt:
//  1. SafeMonitorToken recorded more credential shapes verbatim
//     in the bug file: Google OAuth ya29.*, Groq gsk_, Perplexity
//     pplx-, npm_, DigitalOcean dop_v1_, Shopify shpat_, and
//     short sk-ant-/hf_/xai- values under the >=32 length gate.
//  2. NormalizeBusinessLocale kept invisible format characters
//     (Unicode tag chars U+E0000-E007F, ZWSP, word joiner, soft
//     hyphen, variation selectors, CGJ): persisted and injected
//     into prompts, they are the classic invisible-instruction /
//     display-spoofing surface. ZWNJ stays (Persian orthography).
//  3. TryParseLocalizedInt rejected pasted forms: Unicode minus
//     U+2212 / fullwidth sign, a trailing ".0"/fa decimal-zero
//     fraction, and underscore grouping -- each silently reset
//     the history limit to the fallback.
//  4. AppDataPaths.IsRooted rejected forward-slash and mixed-
//     separator UNC bases ("//server/share/profile",
//     "\\server/share/profile") that Windows accepts: a redirected
//     profile in that form fell through to the temp tree, so
//     settings/DPAPI keys landed where the profile sweep and
//     persistence expectations do not match.
internal static class BughuntUi0637Dec25Tests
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

    private static string Read(string root, string relative)
    {
        string path = Path.Combine(root,
            relative.Replace('/', Path.DirectorySeparatorChar));
        return File.Exists(path) ? File.ReadAllText(path) : string.Empty;
    }

    private static bool Has(string text, string needle)
    {
        return text.IndexOf(needle, StringComparison.Ordinal) >= 0;
    }

    public static void Run(Action<bool, string> check)
    {
        string root = RepoRoot();
        check(root != null, "ui0637dec25: repo root found");
        if (root == null) return;

        // 1. Credential shapes never recorded as monitor token.
        check(SettingsInput.SafeMonitorToken(
                  "ya29" + ".a0AfH6SMBxampletokenvalue123456")
              == "<invalid>",
            "ui0637dec25: google oauth token not recorded");
        check(SettingsInput.SafeMonitorToken(
                  "gsk" + "_abcdefghijklmnopqrstuvwx") == "<invalid>",
            "ui0637dec25: groq key not recorded");
        check(SettingsInput.SafeMonitorToken(
                  "pplx" + "-abcdefghijklmnopqrst") == "<invalid>",
            "ui0637dec25: perplexity key not recorded");
        check(SettingsInput.SafeMonitorToken(
                  "npm" + "_abcdefghijklmnopqrstuvwx") == "<invalid>",
            "ui0637dec25: npm token not recorded");
        check(SettingsInput.SafeMonitorToken(
                  "dop_v1_abcdefghijklmnopqrst") == "<invalid>",
            "ui0637dec25: digitalocean token not recorded");
        check(SettingsInput.SafeMonitorToken(
                  "shpat_abcdefghijklmnopqrst") == "<invalid>",
            "ui0637dec25: shopify token not recorded");
        check(SettingsInput.SafeMonitorToken(
                  "sk-" + "ant-abcdefghij") == "<invalid>",
            "ui0637dec25: short anthropic key not recorded");
        check(SettingsInput.SafeMonitorToken(
                  "hf" + "_abcdefghijklmnopqrst") == "<invalid>",
            "ui0637dec25: short hf token not recorded");
        check(SettingsInput.SafeMonitorToken(
                  "xai" + "-abcdefghijklmnopqrst") == "<invalid>",
            "ui0637dec25: short xai key not recorded");
        check(SettingsInput.SafeMonitorToken(
                  "meta-llama/llama-3.3-70b-instruct:free")
              == "meta-llama/llama-3.3-70b-instruct:free",
            "ui0637dec25 guard: long model id still recorded");
        check(SettingsInput.SafeMonitorToken("gpt-4o-mini")
              == "gpt-4o-mini",
            "ui0637dec25 guard: plain model id still recorded");

        // 2. Invisible format chars stripped from business locale.
        string locale = SettingsInput.NormalizeBusinessLocale(
            "Afghanistan\U000E0041\U000E0042; Dari\u200B; " +
            "AFN\u2060\u00AD\uFE0F\u034F");
        check(locale.IndexOf('\uDB40') < 0 &&
              locale.IndexOf('\u200B') < 0 &&
              locale.IndexOf('\u2060') < 0 &&
              locale.IndexOf('\u00AD') < 0 &&
              locale.IndexOf('\uFE0F') < 0 &&
              locale.IndexOf('\u034F') < 0 &&
              locale.IndexOf("Dari") >= 0,
            "ui0637dec25: locale invisible format chars stripped");
        string faLocale = SettingsInput.NormalizeBusinessLocale(
            "افغانستان؛ دری\u200Cزبان؛ افغانی");
        check(faLocale.IndexOf('\u200C') >= 0,
            "ui0637dec25 guard: locale zwnj kept");

        // 3. Pasted numeric forms parse instead of fallback reset.
        int parsed;
        check(SettingsInput.TryParseLocalizedInt("\u2212500", out parsed)
              && parsed == -500,
            "ui0637dec25: unicode minus parses");
        check(SettingsInput.TryParseLocalizedInt("\uFF0B500", out parsed)
              && parsed == 500,
            "ui0637dec25: fullwidth plus parses");
        check(SettingsInput.ParseHistoryLimit("500.0", 100,
                  SettingsInput.MinHistoryMessages,
                  SettingsInput.MaxHistoryMessages) == 500,
            "ui0637dec25: trailing decimal zero parses");
        check(SettingsInput.ParseHistoryLimit("۵۰۰٫۰", 100,
                  SettingsInput.MinHistoryMessages,
                  SettingsInput.MaxHistoryMessages) == 500,
            "ui0637dec25: fa decimal zero parses");
        check(SettingsInput.TryParseLocalizedInt("1_000", out parsed)
              && parsed == 1000,
            "ui0637dec25: underscore grouping parses");
        check(!SettingsInput.TryParseLocalizedInt("500.5", out parsed),
            "ui0637dec25 guard: real fraction still rejected");
        check(!SettingsInput.TryParseLocalizedInt("500.0.0", out parsed),
            "ui0637dec25 guard: double decimal still rejected");

        // 4. Forward-slash / mixed UNC bases are rooted on Windows.
        // (ui0807dec25: returned in canonical backslash form, the
        // one form the uninstall sweep matches.)
        check(AppDataPaths.ResolveBase("//server/share/profile",
                  "", true, "C:\\Temp") ==
              "\\\\server\\share\\profile",
            "ui0637dec25: forward-slash unc base kept");
        check(AppDataPaths.ResolveBase("\\\\server/share/profile",
                  "", true, "C:\\Temp") ==
              "\\\\server\\share\\profile",
            "ui0637dec25: mixed-separator unc base kept");
        string viaProfile = AppDataPaths.ResolveBase("",
            "//server/share/profile", false, "C:\\Temp");
        check(viaProfile.IndexOf("server", StringComparison.Ordinal) >= 0 &&
              viaProfile.IndexOf("AppData", StringComparison.Ordinal) >= 0,
            "ui0637dec25: forward-slash unc userprofile used");
        check(AppDataPaths.ResolveBase("//server", "", false,
                  "C:\\Temp") == "C:\\Temp",
            "ui0637dec25 guard: share-less forward unc rejected");
        check(AppDataPaths.ResolveBase("//server/", "", false,
                  "C:\\Temp") == "C:\\Temp",
            "ui0637dec25 guard: empty-share forward unc rejected");

        // Guards: Ali pane rules + backlog state in this tree.
        string en = Read(root,
            "src/OMNIX.Core/Localization/Strings-en.xml");
        string fa = Read(root,
            "src/OMNIX.Core/Localization/Strings-fa.xml");
        check(!Has(en, "Still waiting") && !Has(fa, "Still waiting"),
            "ui0637dec25 guard: no still-waiting text");
        string ws = Read(root,
            "src/OMNIX.Core/Ui/Views/WorkspaceView.xaml");
        int chat = ws.IndexOf("TabChat", StringComparison.Ordinal);
        int templates = ws.IndexOf("TemplatesButton",
            StringComparison.Ordinal);
        int settings = ws.IndexOf("TabSettings",
            StringComparison.Ordinal);
        int menu = ws.IndexOf("WorkspaceMenuButton",
            StringComparison.Ordinal);
        check(chat >= 0 && chat < templates && templates < settings &&
              settings < menu,
            "ui0637dec25 guard: top row chat templates settings menu");
        check(!Has(ws, "CheckForUpdates") &&
              !Has(ws, "check-for-updates"),
            "ui0637dec25 backlog: check-for-updates absent in lane");
    }
}
