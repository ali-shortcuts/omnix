using System;
using System.IO;
using OMNIX.Core.Settings;
using OMNIX.Core.Tools;

// Ask/Plan/Edit selector lane (Ali, real Excel): the mode dropdown
// stayed locked on Plan — clicking Ask/Edit did nothing. The
// persistence path (settings.AgentMode + QueueSave + three-way merge)
// was sound; the failure class was the ComboBox popup/selection
// interaction inside the Office task pane. The selector is now three
// segmented radio buttons inside the composer frame (no popup, no
// SelectedIndex loop, no item rebuild on language switch), and the
// Excel context strip is one compact lower status line under the
// composer. Behaviour tests run the exact production SettingsManager
// + AgentModePolicy; source contracts pin the WPF wiring that cannot
// run without Windows + Office.
internal static class ModeSelectorTests
{
    private sealed class FakeProtector : ISettingsProtector
    {
        public byte[] Protect(byte[] plain)
        {
            var result = new byte[plain.Length + 1];
            result[0] = 0xA5;
            for (int i = 0; i < plain.Length; i++) result[i + 1] = (byte)(plain[i] ^ 0x5A);
            return result;
        }
        public byte[] Unprotect(byte[] protectedBytes)
        {
            if (protectedBytes.Length == 0 || protectedBytes[0] != 0xA5)
                throw new InvalidOperationException("fake DPAPI failure");
            var result = new byte[protectedBytes.Length - 1];
            for (int i = 0; i < result.Length; i++) result[i] = (byte)(protectedBytes[i + 1] ^ 0x5A);
            return result;
        }
    }

    private static string TempPath()
    {
        string dir = Path.Combine(Path.GetTempPath(),
            "omnix-mode-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return Path.Combine(dir, "settings.dat");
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

    private static string Between(string text, string start, string end)
    {
        int from = text.IndexOf(start, StringComparison.Ordinal);
        if (from < 0) return string.Empty;
        int to = text.IndexOf(end, from, StringComparison.Ordinal);
        return to < 0 ? text.Substring(from) : text.Substring(from, to - from);
    }

    public static void Run(Action<bool, string> check,
        Action<object, object, string> eq)
    {
        // --- all three modes persist through the real save path ---
        // (the exact calls OnModeSelected makes: set + QueueSave,
        // flushed here instead of waiting out the debounce)
        foreach (AgentMode mode in new[]
                 { AgentMode.Ask, AgentMode.Plan, AgentMode.Edit })
        {
            string path = TempPath();
            using (var host = new SettingsManager(path, false, new FakeProtector()))
            {
                host.Settings.AgentMode = mode;
                host.QueueSave();
                host.FlushPendingSave();
                eq(mode, host.Settings.AgentMode,
                    "mode: " + mode + " applies immediately in memory");
            }
            using (var reopened = new SettingsManager(path, false, new FakeProtector()))
                eq(mode, reopened.Settings.AgentMode,
                    "mode: " + mode + " persists across restart");
        }

        // --- switching sequence Ask -> Edit -> Plan -> Ask, one file ---
        string seqPath = TempPath();
        using (var host = new SettingsManager(seqPath, false, new FakeProtector()))
        {
            foreach (AgentMode mode in new[]
                     { AgentMode.Ask, AgentMode.Edit, AgentMode.Plan, AgentMode.Ask })
            {
                host.Settings.AgentMode = mode;
                host.QueueSave();
                host.FlushPendingSave();
                eq(mode, host.Settings.AgentMode,
                    "mode: switch to " + mode + " sticks (not locked on Plan)");
            }
        }
        using (var reopened = new SettingsManager(seqPath, false, new FakeProtector()))
            eq(AgentMode.Ask, reopened.Settings.AgentMode,
                "mode: final Ask in switch sequence persists");

        // --- each mode applies its policy to a routine write ---
        check(AgentModePolicy.IsWriteBlocked(AgentMode.Ask, ToolNames.WriteToCell),
            "mode: Ask blocks writes");
        check(!AgentModePolicy.IsWriteBlocked(AgentMode.Plan, ToolNames.WriteToCell) &&
              AgentModePolicy.RequiresConfirmation(AgentMode.Plan, ToolNames.WriteToCell),
            "mode: Plan previews and confirms writes");
        check(!AgentModePolicy.IsWriteBlocked(AgentMode.Edit, ToolNames.WriteToCell) &&
              !AgentModePolicy.RequiresConfirmation(AgentMode.Edit, ToolNames.WriteToCell),
            "mode: Edit applies routine writes directly");
        check(AgentModePolicy.Parse("Ask") == AgentMode.Ask &&
              AgentModePolicy.Parse("Plan") == AgentMode.Plan &&
              AgentModePolicy.Parse("Edit") == AgentMode.Edit &&
              AgentModePolicy.Parse("bogus") == AgentMode.Plan,
            "mode: segment tags parse, unknown tag fails safe to Plan");

        // --- language switch never resets the mode ---
        string langPath = TempPath();
        using (var host = new SettingsManager(langPath, false, new FakeProtector()))
        {
            host.Settings.AgentMode = AgentMode.Edit;
            host.Settings.UiLanguage = "fa";
            host.QueueSave();
            host.FlushPendingSave();
        }
        using (var host = new SettingsManager(langPath, false, new FakeProtector()))
        {
            eq(AgentMode.Edit, host.Settings.AgentMode,
                "mode: Edit survives fa language save");
            eq("fa", host.Settings.UiLanguage, "mode: fa language persisted");
            host.Settings.UiLanguage = "en";
            host.QueueSave();
            host.FlushPendingSave();
        }
        using (var host = new SettingsManager(langPath, false, new FakeProtector()))
            eq(AgentMode.Edit, host.Settings.AgentMode,
                "mode: Edit survives switch back to en");

        // --- stale other host cannot clobber the mode on its save ---
        string xPath = TempPath();
        using (var excel = new SettingsManager(xPath, false, new FakeProtector()))
        using (var word = new SettingsManager(xPath, false, new FakeProtector()))
        {
            excel.Settings.AgentMode = AgentMode.Ask;
            excel.QueueSave();
            excel.FlushPendingSave();
            // Word still holds the pre-Ask state; its unrelated save
            // (language) must adopt Ask via merge, not revert to Plan.
            word.Settings.UiLanguage = "fa";
            word.QueueSave();
            word.FlushPendingSave();
            eq(AgentMode.Ask, word.Settings.AgentMode,
                "mode: stale host save adopts Ask (merge, no Plan revert)");
        }
        using (var reopened = new SettingsManager(xPath, false, new FakeProtector()))
            eq(AgentMode.Ask, reopened.Settings.AgentMode,
                "mode: Ask still on disk after stale host save");

        // --- source contracts: segmented selector, no popup combo ---
        string root = RepoRoot();
        check(root != null, "mode: repo root located");
        if (root == null) return;
        string chatXaml = Read(root, "src/OMNIX.Core/Ui/Views/ChatView.xaml");
        string chatCode = Read(root, "src/OMNIX.Core/Ui/Views/ChatView.xaml.cs");
        string en = Read(root, "src/OMNIX.Core/Localization/Strings-en.xml");
        string fa = Read(root, "src/OMNIX.Core/Localization/Strings-fa.xml");

        check(!chatXaml.Contains("ModeBox") && !chatCode.Contains("ModeBox") &&
              !chatCode.Contains("OnModeChanged"),
            "mode: locked ComboBox dropdown gone from XAML and code");
        string composer = Between(chatXaml, "x:Name=\"ComposerFrame\"",
            "<!-- Context strip:");
        check(composer.Contains("x:Name=\"ModeMenuButton\"") &&
              composer.Contains("OMNIX.AgentMode\"") &&
              composer.IndexOf("x:Name=\"ModeMenuButton\"", StringComparison.Ordinal) <
              composer.IndexOf("x:Name=\"SendButton\"", StringComparison.Ordinal),
            "mode: selector inside composer frame, before bottom-end Send");
        check(chatCode.Contains("OnModeMenu") && chatCode.Contains("AgentMode.Ask") &&
              chatCode.Contains("AgentMode.Plan") && chatCode.Contains("AgentMode.Edit") &&
              chatCode.Contains("IsCheckable = true"),
            "mode: Ask/Plan/Edit stacked checkable menu");
        check(composer.Contains("Click=\"OnModeMenu\"") &&
              composer.Contains("S.A11y.Mode") && composer.Contains("S.Mode.Tip"),
            "mode: one selector button, a11y name and help text");
        check(composer.Contains("x:Name=\"ModelMenuButton\"") &&
              composer.Contains("S.Settings.Models") &&
              chatCode.Contains("SavedModels") && chatCode.Contains("SelectSavedModel"),
            "composer: Models button lists saved models and selects active");
        string sync = Between(chatCode, "private void SyncModeSelector()",
            "private void SyncModelButton");
        check(sync.Contains("Settings.AgentMode") &&
              sync.Contains("ModeMenuButton.Content") &&
              !sync.Contains("QueueSave"),
            "mode: sync reads settings, checks one segment, never saves");
        string selected = Between(chatCode, "private void OnModeSelected",
            "private void OnModelMenu");
        // net2237: routine Save, not SaveExplicit (a mode click must
        // not overwrite a corrupt settings.dat); failed save reverts.
        check(selected.Contains("settings.AgentMode = mode") &&
              selected.Contains("Instance.Save()") &&
              !selected.Contains("SaveExplicit()") &&
              selected.Contains("LastSaveSucceeded") &&
              selected.Contains("SyncModeSelector()"),
            "mode: click parses tag, persists, busy-guarded, re-synced");
        check(chatCode.Contains("SyncModeSelector();\n            RefreshSkillPicker();") ||
              Between(chatCode, "public void RefreshLanguage()",
                      "private void ApplyA11yLabels").Contains("SyncModeSelector()"),
            "mode: language refresh re-syncs selector (no reset)");
        string setBusy = Between(chatCode, "public void SetBusy(bool busy)",
            "public void ShowOperation");
        check(setBusy.Contains("ModeMenuButton.IsEnabled = true"),
            "mode: selector never locked/disabled (Ali)");

        // --- context strip: compact lower status line only ---
        int composerRow = chatXaml.IndexOf("<Border Grid.Row=\"4\"", StringComparison.Ordinal);
        int contextRow = chatXaml.IndexOf("x:Name=\"ContextBar\" Grid.Row=\"5\"",
            StringComparison.Ordinal);
        check(composerRow >= 0 && contextRow > composerRow,
            "context: strip is the lower status line under the composer");
        string strip = Between(chatXaml, "x:Name=\"ContextBar\"", "</Grid>");
        check(strip.Contains("S.Chat.ContextSee") &&
              strip.Contains("x:Name=\"ContextText\"") &&
              strip.Contains("OMNIX.ContextText") &&
              strip.Contains("FontSize=\"12\"") &&
              strip.Contains("TextTrimming=\"CharacterEllipsis\""),
            "context: compact fa/en strip, ellipsized, automation id kept");
        check(!composer.Contains("ContextText") &&
              !Between(chatXaml, "Grid.Row=\"2\"", "Grid.Row=\"3\"")
                  .Contains("ContextText"),
            "context: strip absent from composer and message area");
        check(chatCode.Contains("ContextText.ToolTip = ContextText.Text"),
            "context: full value in tooltip when ellipsized");

        // --- localization: existing keys only, parity kept ---
        check(en.Contains("x:Key=\"S.Mode.Ask\">Ask<") &&
              fa.Contains("x:Key=\"S.Mode.Ask\">پرسش<") &&
              en.Contains("x:Key=\"S.Mode.Edit\">Full access<") &&
              fa.Contains("x:Key=\"S.Mode.Edit\">دسترسی کامل<") &&
              !en.Contains("x:Key=\"S.Mode.Edit\">Edit<") &&
              en.Contains("x:Key=\"S.Chat.ContextSee\">AI sees:<") &&
              fa.Contains("x:Key=\"S.Chat.ContextSee\">هوش مصنوعی می‌بیند:<"),
            "mode: Ask/Full access/context labels in English and Persian");
        // Selector smaller than composer peers, smooth normal-weight text.
        string modeButton = Between(composer, "x:Name=\"ModeMenuButton\"",
            "x:Name=\"ModelMenuButton\"");
        check(modeButton.Contains("FontSize=\"11\"") &&
              modeButton.Contains("MinHeight=\"18\"") &&
              modeButton.Contains("FontWeight=\"Normal\"") &&
              modeButton.Contains("TextFormattingMode=\"Ideal\"") &&
              modeButton.Contains("B.Foreground") &&
              !modeButton.Contains("Bold"),
            "mode: selector smaller, smooth text not dark/broken");
        int enKeys = en.Split(new[] { "x:Key=" }, StringSplitOptions.None).Length;
        int faKeys = fa.Split(new[] { "x:Key=" }, StringSplitOptions.None).Length;
        check(enKeys == faKeys, "mode: fa/en key parity kept (no new keys)");
        // Urgent real-Excel: stale remote Ask must not lock Plan/Full.
        var merged = SettingsMerge.MergeSettings(
            Newtonsoft.Json.Linq.JObject.Parse("{\"AgentMode\":1}"),
            Newtonsoft.Json.Linq.JObject.Parse("{\"AgentMode\":2}"),
            Newtonsoft.Json.Linq.JObject.Parse("{\"AgentMode\":1}"));
        check((int)merged["AgentMode"] == 2,
            "mode: explicit Full access wins over stale Ask");
        check(AgentModePolicy.PromptRule(AgentMode.Edit)
                .Contains("CURRENT MODE OVERRIDE") &&
              AgentModePolicy.PromptRule(AgentMode.Plan)
                .Contains("ignore any earlier Ask"),
            "mode: prompt overrides Ask history");
        var ctx = new OMNIX.Core.Context.OfficeContext {
            Host = OMNIX.Core.Context.HostType.Excel,
            DocumentName = "Book.xlsx", ContainerName = "Sales",
            SheetIndex = 2, SheetCount = 3, ActiveRow = 7,
            ActiveColumn = 3, ActiveCellAddress = "C7",
            SelectionAddress = "C7", ActiveCellValue = "123",
            ActiveCellFormula = "=A7+B7", ColumnHeader = "Total",
            RowLabel = "Ali" };
        string exact = ctx.ExactLocationText();
        check(exact.Contains("sheet=Sales (2/3)") &&
              exact.Contains("column=3; row=7") &&
              exact.Contains("value=123") &&
              exact.Contains("formula==A7+B7") &&
              exact.Contains("columnHeader=Total"),
            "context: exact sheet/column/row/cell/content");
        check(!chatXaml.Contains("StopButton") &&
              chatCode.Contains("OnCtrlCStop") &&
              en.Contains("Ctrl+C") && fa.Contains("Ctrl+C"),
            "chat: no Stop button, Ctrl+C guide");
    }
}
