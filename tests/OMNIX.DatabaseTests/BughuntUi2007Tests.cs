using System;
using System.IO;
using OMNIX.Core.Tools;

// Bughunt ui2007 (2026-12-23 20:07 Kabul): backlog items 7-9 from the
// 19:37 report (ModeSegment focus, Tools keyboard/screen-reader,
// reduced motion, fa Tools search labels, Preview in transcript,
// Esc/focus return, rest of installer/About) + new finds (About
// hardcoded version, update-banner close name, Tools stale language,
// installer English-only uninstall message). Behavioural checks for
// the pure ToolCatalog search; source contracts for WPF/installer
// paths that cannot run on Linux.
public static class BughuntUi2007Tests
{
    private static string ReadSource(string relative)
    {
        var dir = new DirectoryInfo(Directory.GetCurrentDirectory());
        for (int i = 0; i < 8 && dir != null; i++, dir = dir.Parent)
        {
            string path = Path.Combine(dir.FullName, relative);
            if (File.Exists(path)) return File.ReadAllText(path);
        }
        return string.Empty;
    }

    public static void Run(Action<bool, string> check)
    {
        if (check == null) return;

        // fa Tools search: the visible fa host/category labels match.
        var sheet = new ToolCatalogEntry("Excel", "worksheet.add",
            "Worksheet", "Add a sheet", "افزودن برگه", "name");
        check(ToolCatalog.Matches(sheet, "اکسل"),
            "ui2007 tools-fa: host label اکسل matches");
        check(ToolCatalog.Matches(sheet, "شیت"),
            "ui2007 tools-fa: category label شیت matches");
        check(ToolCatalog.Matches(sheet, "اکسل شیت"),
            "ui2007 tools-fa: host+category tokens both match");
        check(ToolCatalog.Matches(sheet, "worksheet"),
            "ui2007 tools-fa: English category still matches in fa");
        check(!ToolCatalog.Matches(sheet, "پاورپوینت"),
            "ui2007 tools-fa: other host label does not match");
        var chart = new ToolCatalogEntry("Excel", "chart.add", "Chart",
            "Add a chart", null, "type");
        check(ToolCatalog.Matches(chart, "چارت"),
            "ui2007 tools-fa: چارت matches Chart category");
        // Normalization: alef forms, digits, tatweel, vowel marks.
        check(ToolCatalog.NormalizeSearch("آمار") ==
              ToolCatalog.NormalizeSearch("امار"),
            "ui2007 search: آ folds to ا");
        check(ToolCatalog.NormalizeSearch("۱۲") == "12" &&
              ToolCatalog.NormalizeSearch("١٢") == "12",
            "ui2007 search: Persian/Arabic digits fold to Latin");
        check(ToolCatalog.NormalizeSearch("شــیت") ==
              ToolCatalog.NormalizeSearch("شیت"),
            "ui2007 search: tatweel ignored");
        check(ToolCatalog.NormalizeSearch("شِیت") ==
              ToolCatalog.NormalizeSearch("شیت"),
            "ui2007 search: vowel marks ignored");
        check(ToolCatalog.Matches(sheet, "شيت"),
            "ui2007 search: Arabic ي keyboard still matches شیت");

        string chatXaml = ReadSource(
            "src/OMNIX.Core/Ui/Views/ChatView.xaml");
        string chatCs = ReadSource(
            "src/OMNIX.Core/Ui/Views/ChatView.xaml.cs");
        string hero = ReadSource(
            "src/OMNIX.Core/Ui/Views/ChatView.HeroTools.cs");
        string workspaceXaml = ReadSource(
            "src/OMNIX.Core/Ui/Views/WorkspaceView.xaml");
        string aboutCs = ReadSource(
            "src/OMNIX.Core/Ui/Views/AboutView.xaml.cs");
        string aboutXaml = ReadSource(
            "src/OMNIX.Core/Ui/Views/AboutView.xaml");
        string iss = ReadSource("installer/installer.iss");
        string en = ReadSource(
            "src/OMNIX.Core/Localization/Strings-en.xml");
        string fa = ReadSource(
            "src/OMNIX.Core/Localization/Strings-fa.xml");

        // ModeSegment dual-ring focus + mode menu ids/focus return.
        check(chatXaml.Contains("ModeSegmentStyle") &&
              chatXaml.Contains(
                  "Setter TargetName=\"bd\" Property=\"BorderBrush\" " +
                  "Value=\"{DynamicResource B.Foreground}\""),
            "ui2007 mode: segment focus has outer Foreground ring");
        check(chatCs.Contains("\"OMNIX.Mode.\" + captured") &&
              chatCs.Contains("keyboardClose") &&
              chatCs.Contains("if (keyboardClose) button.Focus();"),
            "ui2007 mode: menu items named, keyboard focus returns");

        // Tools cards keyboard/SR + close name + live count.
        // ui2207: real Button (Invoke pattern + native Space/Enter)
        // superseded the focusable-Border emulation this pinned.
        check(hero.Contains("var card = new Button") &&
              hero.Contains("card.Click +=") &&
              hero.Contains("\"OMNIX.ToolCard.\" + entry.Id") &&
              hero.Contains("AutomationProperties.SetName(card"),
            "ui2007 tools: cards tabbable, Enter/Space, UIA named");
        check(chatXaml.Contains("S.A11y.CloseTools") &&
              chatXaml.Contains("LiveSetting=\"Polite\"") &&
              en.Contains("S.A11y.CloseTools") &&
              fa.Contains("S.A11y.CloseTools"),
            "ui2007 tools: close named Close tools, count live fa/en");

        // Reduced motion: kernel + jump glide honour the OS setting.
        check(hero.Contains("SystemParameters.ClientAreaAnimation") &&
              hero.Contains("if (!MotionAllowed())") &&
              chatCs.Contains("if (!MotionAllowed())"),
            "ui2007 motion: neon hero and jump respect reduced motion");
        check(chatXaml.Contains("NeonOrbitNode\" Canvas.Left=\"246\""),
            "ui2007 motion: still orbit node has a real position");

        // Preview badge on empty transcript chat too.
        check(hero.Contains(
                  "bool empty = _allTurns.Count == 0 && IsVisible;") &&
              !hero.Contains("!TranscriptVisible &&"),
            "ui2007 preview: badge shows in transcript view too");

        // Esc/focus return for Tools and Review overlays.
        check(chatCs.Contains("on_tools_escape") &&
              chatCs.Contains("CloseTools(true)") &&
              chatCs.Contains("on_review_escape"),
            "ui2007 esc: Tools/Review close on Esc, focus returns");
        check(hero.Contains("else if (returnFocus)"),
            "ui2007 esc: closing Tools lands focus in composer");

        // New: Tools panel follows fa/en switch while open.
        check(chatCs.Contains(
                  "ToolsBorder.Visibility == Visibility.Visible)\n" +
                  "            {\n                // Cards/count"),
            "ui2007 tools: open panel re-renders on language switch");

        // New: About never shows a hardcoded stale version.
        check(!aboutCs.Contains("_versionDisplay = \"v0.2\"") &&
              !aboutXaml.Contains("Text=\"v0.2\"") &&
              aboutCs.Contains("if (v != null)"),
            "ui2007 about: no hardcoded v0.2 fallback");

        // New: update banner close is not announced as check-updates.
        check(workspaceXaml.Contains("S.A11y.CloseUpdate") &&
              en.Contains("S.A11y.CloseUpdate") &&
              fa.Contains("S.A11y.CloseUpdate"),
            "ui2007 update: banner close named as close fa/en");

        // New: installer uninstall-close message is en+fa.
        check(iss.Contains("english.CloseOfficeBeforeUninstall=") &&
              iss.Contains("CustomMessage('CloseOfficeBeforeUninstall')") &&
              !iss.Contains(
                  "SuppressibleMsgBox('Close Excel, Word and " +
                  "PowerPoint before uninstalling"),
            "ui2007 installer: uninstall close-Office message en+fa");
        check(workspaceXaml.Contains("OMNIX.ChatTab") &&
              workspaceXaml.Contains("OMNIX.SettingsTab") &&
              aboutXaml.Contains("IsEnabled") &&
              iss.Contains("maintenance task remains") &&
              iss.Contains("CustomMessage('UninstallResidueSaved')"),
            "ui2007 backlog: tab AutomationIds, LinkCard disabled, uninstall verify+residue fa/en");
    }
}
