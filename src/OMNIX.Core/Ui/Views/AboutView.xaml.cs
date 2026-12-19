using System;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Reflection;
using System.IO;
using System.Threading.Tasks;
using OMNIX.Core.Logging;
using OMNIX.Core.Settings;
using Newtonsoft.Json;

namespace OMNIX.Core.Ui
{
    /// <summary>
    /// About page — fixed content mandated by spec Section 8. Exact links, exact text.
    /// Every row is one clickable element: Process.Start with UseShellExecute=true.
    /// Icons are official brand vectors (Simple Icons, CC0) embedded in the assembly —
    /// no internet needed to display them.
    /// </summary>
    public partial class AboutView : UserControl
    {
        public AboutView()
        {
            InitializeComponent();
            try
            {
                Version v = Assembly.GetExecutingAssembly().GetName().Version;
                VersionText.Text = "v" + v.ToString(3);
            }
            catch { }
            LoadSystemCard();
            LoadLearningStatus();
        }

        // System card + last errors: detected off the UI thread, short fa/en text.
        private async void LoadSystemCard()
        {
            bool fa = SettingsManager.Instance.Settings.UiLanguage == "fa";
            try
            {
                var result = await Task.Run(() =>
                {
                    var env = OMNIX.Core.Diagnostics.EnvironmentDetector.Detect(Logger.HostName);
                    string hints = string.Join("\n", env.SelfCheckHints(fa));
                    var errors = Logger.RecentErrors(3);
                    string errorText = errors.Count == 0
                        ? (fa ? "خطای تازه‌ای نیست ✅" : "No recent errors ✅")
                        : (fa ? "آخرین خطاها: " : "Recent errors: ") + errors.Count;
                    return new[] { env.SystemCard(fa), hints, errorText };
                });
                SystemCardText.Text = result[0];
                SystemHintsText.Text = result[1];
                SystemHintsText.Visibility = result[1].Length == 0 ? Visibility.Collapsed : Visibility.Visible;
                RecentErrorsText.Text = result[2];
            }
            catch
            {
                SystemCardText.Text = fa ? "شناسایی سیستم ناموفق بود" : "System detection failed";
            }
        }

        private async void ExportDiagnostics(object sender, RoutedEventArgs e)
        {
            try { await OfficeUi.RunAsync(Dispatcher, ExportDiagnosticsCore); }
            catch { DiagnosticsStatus.Text = Localization.Strings.T("S.DiagnosticsFailed"); DiagnosticsButton.IsEnabled = true; }
        }

        private async Task ExportDiagnosticsCore()
        {
            bool fa = SettingsManager.Instance.Settings.UiLanguage == "fa";
            var dialog = new Microsoft.Win32.SaveFileDialog {
                Filter = "Diagnostic report (*.json)|*.json", DefaultExt = ".json", AddExtension = true,
                FileName = "OMNIX-diagnostics-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".json"
            };
            if (dialog.ShowDialog() != true) return;
            DiagnosticsButton.IsEnabled = false;
            DiagnosticsStatus.Text = fa ? "در حال ساخت گزارش…" : "Preparing report…";
            try
            {
                string destination = dialog.FileName;
                int requests = await Task.Run(() => {
                    var report = DiagnosticReport.Collect();
                    try
                    {
                        var env = OMNIX.Core.Diagnostics.EnvironmentDetector.Detect(Logger.HostName);
                        report["environment"] = new Newtonsoft.Json.Linq.JObject
                        {
                            ["host"] = env.CurrentHost, ["office"] = env.OfficeName,
                            ["officeVersion"] = env.OfficeVersionRaw, ["bitness"] = env.Bitness,
                            ["windows"] = env.WindowsName, ["windowsBuild"] = env.WindowsBuild,
                            ["word"] = env.WordInstalled, ["excel"] = env.ExcelInstalled,
                            ["powerPoint"] = env.PowerPointInstalled,
                            ["dotNet48"] = env.DotNet48OrLater, ["vsto"] = env.VstoRuntimePresent,
                            ["ready"] = env.IsReady
                        };
                        var recent = new Newtonsoft.Json.Linq.JArray();
                        foreach (string line in Logger.RecentErrors(20))
                        {
                            try { recent.Add(Newtonsoft.Json.Linq.JObject.Parse(line)); } catch { }
                        }
                        report["recentErrors"] = recent;
                    }
                    catch { }
                    string temp = destination + "." + Guid.NewGuid().ToString("N") + ".tmp";
                    try {
                        File.WriteAllText(temp, report.ToString(Formatting.Indented), new System.Text.UTF8Encoding(false));
                        if (File.Exists(destination)) File.Replace(temp, destination, null);
                        else File.Move(temp, destination);
                    } finally { if (File.Exists(temp)) File.Delete(temp); }
                    return ((Newtonsoft.Json.Linq.JArray)report["requests"]).Count;
                });
                DiagnosticsStatus.Text = fa ? "گزارش ذخیره شد؛ " + requests + " مسیر اجرا." : "Report saved: " + requests + " traces.";
            }
            catch (Exception ex)
            {
                // Do not show or log exception messages containing personal destination paths.
                DiagnosticsStatus.Text = (fa ? "ذخیرهٔ گزارش ناموفق: " : "Report export failed: ") + ex.GetType().Name;
            }
            finally { DiagnosticsButton.IsEnabled = true; }
        }

        // --- Learning & memory (docs/LEARNING.md): explicit clicks only.
        // Fetch is read-only HTTPS; share/export are user-reviewed. Nothing
        // is ever uploaded silently.
        private string Lang { get { return SettingsManager.Instance.Settings.UiLanguage; } }

        private async void LoadLearningStatus()
        {
            try
            {
                string text = await Task.Run(() =>
                {
                    var service = OMNIX.Core.Agent.Database.LearningService.OpenDefault();
                    return string.Format(
                        OMNIX.Core.Localization.Strings.T("S.Learning.Status", Lang),
                        service.RecipeCount, service.LoadCurrentPack().Version);
                });
                LearningStatus.Text = text;
            }
            catch { LearningStatus.Text = OMNIX.Core.Localization.Strings.T("S.Learning.Failed", Lang); }
        }

        private async void UpdateKnowledge(object sender, RoutedEventArgs e)
        {
            LearningUpdateButton.IsEnabled = false;
            LearningStatus.Text = OMNIX.Core.Localization.Strings.T("S.Learning.Updating", Lang);
            try
            {
                var result = await Task.Run(() =>
                {
                    string version;
                    var status = OMNIX.Core.Agent.Database.LearningService.OpenDefault()
                        .UpdatePack(null, out version);
                    return new { Status = status, Version = version };
                });
                string key = result.Status == OMNIX.Core.Agent.Database.KnowledgeUpdateStatus.Updated
                        ? "S.Learning.Updated"
                    : result.Status == OMNIX.Core.Agent.Database.KnowledgeUpdateStatus.UpToDate
                        ? "S.Learning.UpToDate"
                    : result.Status == OMNIX.Core.Agent.Database.KnowledgeUpdateStatus.Offline
                        ? "S.Learning.Offline" : "S.Learning.Rejected";
                LearningStatus.Text = string.Format(
                    OMNIX.Core.Localization.Strings.T(key, Lang), result.Version);
            }
            catch { LearningStatus.Text = OMNIX.Core.Localization.Strings.T("S.Learning.Failed", Lang); }
            finally { LearningUpdateButton.IsEnabled = true; }
        }

        private async void ShareRecipe(object sender, RoutedEventArgs e)
        {
            try
            {
                string url = await Task.Run(() =>
                    OMNIX.Core.Agent.Database.LearningService.OpenDefault().ShareLatestRecipeUrl());
                if (url == null)
                {
                    LearningStatus.Text = OMNIX.Core.Localization.Strings.T("S.Learning.NoRecipe", Lang);
                    return;
                }
                // Opens a prefilled, editable GitHub issue; submitting is the user's click.
                Open(url);
                LearningStatus.Text = OMNIX.Core.Localization.Strings.T("S.Learning.ShareOpened", Lang);
            }
            catch { LearningStatus.Text = OMNIX.Core.Localization.Strings.T("S.Learning.Failed", Lang); }
        }

        private async void ExportRecipes(object sender, RoutedEventArgs e)
        {
            try
            {
                var dialog = new Microsoft.Win32.SaveFileDialog {
                    Filter = "OMNIX recipes (*.json)|*.json", DefaultExt = ".json", AddExtension = true,
                    FileName = "omnix-recipes-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".json"
                };
                if (dialog.ShowDialog() != true) return;
                string destination = dialog.FileName;
                int count = await Task.Run(() =>
                {
                    var service = OMNIX.Core.Agent.Database.LearningService.OpenDefault();
                    File.WriteAllText(destination, service.ExportRecipesJson(),
                        new System.Text.UTF8Encoding(false));
                    return service.RecipeCount;
                });
                LearningStatus.Text = count == 0
                    ? OMNIX.Core.Localization.Strings.T("S.Learning.NoRecipe", Lang)
                    : OMNIX.Core.Localization.Strings.T("S.Learning.Exported", Lang);
            }
            catch { LearningStatus.Text = OMNIX.Core.Localization.Strings.T("S.Learning.Failed", Lang); }
        }

        private static void Open(string url)
        {
            Util.ProcessLauncher.Open(url);
        }

        private void Open_Email(object sender, MouseButtonEventArgs e) { Open("mailto:Ali.hekmati2026@gmail.com"); }
        private void Open_Telegram(object sender, MouseButtonEventArgs e) { Open("https://t.me/Ali_silent0"); }
        private void Open_TelegramChannel(object sender, MouseButtonEventArgs e) { Open("https://t.me/Ali_shortcuts"); }
        private void Open_Facebook(object sender, MouseButtonEventArgs e) { Open("https://www.facebook.com/AliShortcuts"); }
        private void Open_TikTok(object sender, MouseButtonEventArgs e) { Open("https://www.tiktok.com/@ali_shortcuts"); }
        private void Open_Instagram(object sender, MouseButtonEventArgs e) { Open("https://www.instagram.com/ali_shortcuts"); }
        private void Open_YouTube(object sender, MouseButtonEventArgs e) { Open("https://www.youtube.com/@Ali_Shortcuts"); }
    }
}
