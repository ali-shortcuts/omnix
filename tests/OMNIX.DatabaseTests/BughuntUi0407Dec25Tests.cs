using System;
using System.IO;

// Lane UI/installer bug hunt 2026-12-25 04:07 Kabul (base 1683e32).
// Settings preservation holes found after ui0307/ui0337:
//  1. remote API-key rotation resurrected (dirty check compared
//     against the already-reloaded stored key, no loaded baseline)
//  2. provider/model/language immediate-apply actions left the
//     text/choice baseline stale, so stored values looked dirty
//     and overwrote newer remote values on refresh
//  3. typed manual (custom) model wiped by restore-then-refresh
//  4. rejected API key (oversized/control chars) reported as a
//     successful Save and navigated away
//  5. remote refresh destroyed caret/selection/focus/scroll
//  6. test summary count cleared while result rows were kept
// Source-contract checks for the WPF surface the Linux harness
// cannot compile or run.
internal static class BughuntUi0407Dec25Tests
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
        check(root != null, "ui0407: repo root found");
        if (root == null) return;
        string s = Read(root,
            "src/OMNIX.Core/Ui/Views/SettingsView.xaml.cs");

        // 1. Loaded-key baseline: dirty means typed != loaded,
        // never typed != post-reload stored (remote rotation).
        check(Has(s, "_loadedApiKeyBaseline") &&
              Has(s, "_loadedApiKeyProviderId = providerId;") &&
              Has(s, "_loadedApiKeyBaseline = storedKey;"),
            "ui0407: loaded api-key baseline captured on load");
        check(Has(s, "string.Equals(_loadedApiKeyProviderId,\n" +
                     "                    providerBefore,") &&
              !Has(s, "SettingsManager.Instance.GetApiKey(providerBefore)"),
            "ui0407: key dirty check uses baseline, not reloaded store");

        // 2. Scoped baseline recapture on immediate-apply actions;
        // general fields are not recaptured there.
        check(Has(s, "private void CaptureProviderBaseline()") &&
              Has(s, "\"customApiType\"") &&
              Has(s, "CaptureProviderBaseline();"),
            "ui0407: provider-scoped baseline capture exists");
        int providerChanged = s.IndexOf("private void OnProviderChanged",
            StringComparison.Ordinal);
        int preset = s.IndexOf("public void ApplyProviderPreset",
            StringComparison.Ordinal);
        check(providerChanged >= 0 &&
              s.IndexOf("CaptureProviderBaseline();", providerChanged,
                  StringComparison.Ordinal) > providerChanged &&
              preset >= 0 &&
              s.IndexOf("CaptureProviderBaseline();", preset,
                  StringComparison.Ordinal) > preset,
            "ui0407: provider switch and preset recapture baseline");
        check(Has(s, "if (select || clearedStoredSelection)\n" +
                     "                CaptureModelBaseline();"),
            "ui0407: model select/unkeep-clear recaptures model baseline");
        check(Has(s, "_loadedTextBaseline[\"model\"] = CustomModelLabel;"),
            "ui0407: language switch relabels model baseline");

        // 3. Manual model restored after RefreshModelOptions,
        // which unconditionally clears the manual box.
        int restore = s.IndexOf("private void RestoreDirtyText",
            StringComparison.Ordinal);
        int refreshOpts = restore < 0 ? -1 : s.IndexOf(
            "RefreshModelOptions(ModelCombo.Text);", restore,
            StringComparison.Ordinal);
        int manualAfter = refreshOpts < 0 ? -1 : s.IndexOf(
            "ManualModelBox.Text = manualValue;", refreshOpts,
            StringComparison.Ordinal);
        check(manualAfter > refreshOpts && refreshOpts > restore,
            "ui0407: manual model re-applied after options refresh");

        // 4. Rejected key is a failed save, never journaled changed.
        check(Has(s, "private bool PersistApiKey()") &&
              Has(s, "\"settings_api_key_rejected\"") &&
              Has(s, "private bool SaveDisplayedProviderFields()") &&
              Has(s, "bool keySaved = SaveProviderFields(false, cancelPending: true);"),
            "ui0407: persist outcome propagates to save paths");
        check(Has(s, "if (!keySaved ||\n" +
                     "                !SettingsManager.Instance.LastSaveSucceeded)"),
            "ui0407: rejected key fails explicit Save in place");

        // 5. Focus/caret/scroll snapshot around the reload.
        check(Has(s, "SnapshotSettingsFocus()") &&
              Has(s, "RestoreSettingsFocus(focusSnapshot);") &&
              Has(s, "SelectionStart") &&
              Has(s, "ScrollToVerticalOffset"),
            "ui0407: refresh preserves focus caret and scroll");

        // 6. Kept catalog keeps its summary count too.
        check(Has(s, "if (!keepCatalog)\n                    {\n" +
                     "                        _lastTestWorking = null;") &&
              Has(s, "if (keepCatalog && _lastTestWorking.HasValue)\n" +
                     "                    RenderTestSummary();"),
            "ui0407: kept results keep x/y working summary");

        string chat = Read(root,
            "src/OMNIX.Core/Ui/Views/ChatView.xaml.cs");
        string dialogs = Read(root,
            "src/OMNIX.Core/Ui/Dialogs/OmnixDialogs.cs");
        string bubble = Read(root, "src/OMNIX.Core/Ui/ChatBubble.cs");
        string iss = Read(root, "installer/installer.iss");
        string cert = Read(root, "build/remove-dev-cert.ps1");

        // 7. Dialog Ctrl+C: exactly Ctrl, and a selection in any
        // dialog text box (focused or not) wins over cancel.
        check(Has(dialogs, "System.Windows.Input.Keyboard.Modifiers !=\n" +
                     "                    System.Windows.Input.ModifierKeys.Control") &&
              Has(dialogs, "FindSelectedTextBox(w)") &&
              !Has(dialogs, "(System.Windows.Input.Keyboard.Modifiers &"),
            "ui0407: dialog ctrl+c exact-modifier, selection wins");

        // 8. Busy Ctrl+C in the masked API-key PasswordBox must
        // neither stop the request nor copy the secret.
        int busy = chat.IndexOf("private void OnCtrlCStop",
            StringComparison.Ordinal);
        int passwordGuard = busy < 0 ? -1 : chat.IndexOf(
            "FindAncestor<PasswordBox>", busy,
            StringComparison.Ordinal);
        int selectedText = busy < 0 ? -1 : chat.IndexOf(
            "string selected = SelectedCopyText();", busy,
            StringComparison.Ordinal);
        check(passwordGuard > busy && passwordGuard < selectedText,
            "ui0407: busy ctrl+c in password box never stops");

        // 9. Day/night flip defers re-render while text is
        // selected, in bubbles and in the transcript.
        check(Has(bubble, "_body.SelectionChanged +=") &&
              Has(bubble, "if (_body != null &&\n" +
                     "                    !_body.Selection.IsEmpty)"),
            "ui0407: bubble theme re-render defers over selection");
        check(Has(chat, "_transcriptThemeRenderDeferred") &&
              Has(chat, "ConversationBox.SelectionChanged +="),
            "ui0407: transcript theme re-render defers over selection");

        // 10. Activity trim keeps the surviving selection instead
        // of dropping it (Ctrl+C then stopped the request).
        check(Has(chat, "RestoreActivitySelection(activityText,") &&
              !Has(chat, "if (!activityTrimmed && activitySelectionLength > 0"),
            "ui0407: activity trim shifts selection, never drops it");

        // 11. Inline-confirm title/summary/undo exact text is
        // reachable even when ellipsized at narrow width.
        check(Has(chat, "InlineConfirmTitle.ToolTip =") &&
              Has(chat, "InlineConfirmSummary.ToolTip =") &&
              Has(chat, "InlineConfirmUndo.ToolTip ="),
            "ui0407: inline confirm exact text in tooltips");

        // 12. Templates Monitor/Learning items rebuilt while busy
        // stay disabled like template actions.
        check(Has(chat, "IsEnabled = !_busy\n                };") ||
              Has(chat, "\"OMNIX.Template.\" + section") &&
              Has(chat, "item.IsEnabled = !_busy;"),
            "ui0407: template section items respect busy state");

        // 13. installer.iss compiles: no undeclared Name in
        // IsProtectedInstallFile (LowerName was declared).
        check(Has(iss, "LowerName := Lowercase(Rel);") &&
              !Has(iss, "  Name := Lowercase(Rel);"),
            "ui0407: installer protected-file name declared");

        // 14. Marker-only dev-cert removal (OMNIX.cer missing)
        // proves store-copy identity like the pending path.
        check(Has(cert, "identity-mismatch-marker-cer-missing") &&
              !Has(cert,
                  "removing by exact staged marker thumbprint only"),
            "ui0407: marker-only cert removal identity-checked");
    }
}
