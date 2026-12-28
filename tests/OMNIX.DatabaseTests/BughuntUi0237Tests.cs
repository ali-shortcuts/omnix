using System;
using System.IO;

// Lane UI/installer/localization bug hunt 2026-12-24 02:37 Kabul
// (base 86b3663): pure-logic checks plus source-contract checks for
// the WPF/installer surfaces the Linux harness cannot compile or run.
internal static class BughuntUi0237Tests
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
        check(root != null, "ui0237: repo root found");
        if (root == null) return;
        string iss = Read(root, "installer/installer.iss");
        string chatCs = Read(root, "src/OMNIX.Core/Ui/Views/ChatView.xaml.cs");
        string settingsCs = Read(root,
            "src/OMNIX.Core/Ui/Views/SettingsView.xaml.cs");
        string workspaceCs = Read(root,
            "src/OMNIX.Core/Ui/Views/WorkspaceView.xaml.cs");
        string controller = Read(root,
            "src/OMNIX.Core/Ui/WorkspaceController.cs");
        string utils = Read(root, "src/OMNIX.Core/Util/Utils.cs");
        string markdown = Read(root,
            "src/OMNIX.Core/Ui/Markdown/MarkdownRenderer.cs");
        string en = Read(root, "src/OMNIX.Core/Localization/Strings-en.xml");
        string fa = Read(root, "src/OMNIX.Core/Localization/Strings-fa.xml");

        // --- Image rejection: machine code, localized UI reason ---
        // (Utils.cs is WPF-bound and not linked into this harness,
        // so these are source contracts, like the other lanes.)
        check(Has(utils, "Coded(CodeMissing") &&
              Has(utils, "Coded(CodeTooLarge") &&
              Has(utils, "Coded(CodeInvalid") &&
              Has(utils, "ex.Data[\"OmnixCode\"] = code"),
            "ui0237: image rejections carry machine codes");
        check(Has(utils, "ms.Length + read > MaxInputBytes"),
            "ui0237: image read is byte-bounded (grow-race safe)");
        check(!Has(controller, "ForUi(ex.Message") &&
              Has(controller, "S.Chat.ImageTooLarge") &&
              Has(controller, "attach_image_outcome"),
            "ui0237: image rejection localized + journalled, no raw English");

        // --- All-chats load failure is not an empty history ---
        check(Has(controller, "all_chats_load_outcome") &&
              Has(controller, "return null;") &&
              Has(chatCs, "S.Chat.LoadFailed") &&
              Has(controller, "on_open_chat_outcome"),
            "ui0237: history load failure distinct + recorded");

        // --- Link opening: truthful outcome, redacted log ---
        check(Has(utils, "public static bool Open(string url)") &&
              Has(utils, "open_link_outcome") &&
              !Has(utils, "\"Could not open link: \" + trimmed") &&
              Has(markdown,
                  "opened = Util.ProcessLauncher.Open(e.Uri.AbsoluteUri)"),
            "ui0237: link outcome truthful, full URL never logged");

        // --- Settings: no raw OS English, outcomes, list cap ---
        check(!Has(settingsCs, "ForUi(ex.Message") &&
              Has(settingsCs, "open_official_page_outcome") &&
              Has(settingsCs, "S.Settings.MoreModelsNotShown") &&
              Has(settingsCs, "hiddenCount > 0") &&
              Has(settingsCs, "_modelRenderCap") &&
              Has(settingsCs, "S.Settings.ModelsShowMore"),
            "ui0237: settings errors type-only, model cap announced");

        // --- Revealed API key re-masked on leave/close ---
        check(Has(settingsCs, "public void MaskApiKey()") &&
              Has(workspaceCs, "_settings.MaskApiKey()"),
            "ui0237: revealed API key re-masked leaving Settings");

        // --- Installer: absent maintenance task is clean ---
        // ui0507dec25: schtasks /Query replaced by the ownership
        // probe (exit 4 = absent); absent still clean, and a
        // present task is deleted only when owned by this install.
        check(Has(iss, "MaintenanceTaskOwnership()") &&
              Has(iss, "if ResultCode = 4 then") &&
              Has(iss, "Maintenance task absent; nothing to remove."),
            "ui0237: absent maintenance task is not false residue");

        // --- New strings exist in both languages ---
        foreach (string key in new[]
        {
            "S.Chat.LoadFailed", "S.Chat.ImageTooLarge",
            "S.Chat.ImageInvalid", "S.Chat.ImageMissing",
            "S.Settings.ModelsShowMore"
        })
            check(Has(en, key) && Has(fa, key),
                "ui0237: string in fa+en: " + key);
    }
}
