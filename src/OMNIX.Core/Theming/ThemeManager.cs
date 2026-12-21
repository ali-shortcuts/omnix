using System;
using System.Windows;
using System.Windows.Media;
using Microsoft.Win32;
using OMNIX.Core.Logging;
using OMNIX.Core.Settings;

namespace OMNIX.Core.Theming
{
    /// <summary>
    /// Light / Dark / System theme manager. System follows the Windows "Apps use light/dark"
    /// personalization setting (polled with a lightweight timer — no extra framework dependency).
    /// Windows High Contrast overrides all three: the user's forced palette
    /// (SystemColors) wins over OMNIX colours in every pane and dialog.
    /// Theme dictionaries are attached per view (never to Application.Current) so OMNIX cannot
    /// clash with other WPF-based add-ins inside the same Office process.
    /// </summary>
    public sealed class ThemeManager
    {
        private static readonly ThemeManager _instance = new ThemeManager();
        public static ThemeManager Instance { get { return _instance; } }

        private System.Windows.Threading.DispatcherTimer _pollTimer;
        private string _lastEffectiveTheme;

        public event Action ThemeChanged;

        public bool IsDarkEffective
        {
            get
            {
                var mode = SettingsManager.Instance.Settings.Theme;
                if (mode == ThemeMode.Dark) return true;
                if (mode == ThemeMode.Light) return false;
                return WindowsPrefersDark();
            }
        }

        /// <summary>True while Windows High Contrast is on; the forced
        /// system palette then replaces Light/Dark everywhere.</summary>
        public bool IsHighContrastEffective
        {
            get
            {
                try { return SystemParameters.HighContrast; }
                catch { return false; }
            }
        }

        /// <summary>Pack URI of the theme dictionary that should be
        /// merged right now (High Contrast &gt; Dark/Light).</summary>
        public string EffectiveThemeUri
        {
            get
            {
                if (IsHighContrastEffective)
                    return "pack://application:,,,/OMNIX.Core;component/Theming/Themes/HighContrast.xaml";
                return IsDarkEffective
                    ? "pack://application:,,,/OMNIX.Core;component/Theming/Themes/Dark.xaml"
                    : "pack://application:,,,/OMNIX.Core;component/Theming/Themes/Light.xaml";
            }
        }

        public static bool WindowsPrefersDark()
        {
            try
            {
                using (var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize"))
                {
                    if (key != null)
                    {
                        object v = key.GetValue("AppsUseLightTheme");
                        if (v is int) return ((int)v) == 0;
                    }
                }
            }
            catch { }
            return false;
        }

        /// <summary>Loads the correct theme dictionary into the given view (per-view merged dictionaries).</summary>
        public void ApplyTo(FrameworkElement view)
        {
            if (view == null) return;
            EnsurePolling();

            string uri = EffectiveThemeUri;
            try
            {
                var dict = new ResourceDictionary { Source = new Uri(uri) };
                // Replace existing OMNIX theme dictionaries but keep user content (Strings merged separately).
                for (int i = view.Resources.MergedDictionaries.Count - 1; i >= 0; i--)
                {
                    var md = view.Resources.MergedDictionaries[i];
                    if (md.Source != null && (md.Source.OriginalString.Contains("/Theming/Themes/")))
                        view.Resources.MergedDictionaries.RemoveAt(i);
                }
                view.Resources.MergedDictionaries.Add(dict);
            }
            catch (Exception ex)
            {
                Logger.Error("ui", "Failed to apply theme " + uri, ex);
            }
        }

        public void NotifySettingsChanged()
        {
            // Fire only on an actual effective change: subscribers reload
            // theme dictionaries and re-render every bubble, so notifying
            // for a no-op switch (System-light -> Light) flickered panes.
            string effective = EffectiveThemeUri;
            if (effective == _lastEffectiveTheme) return;
            _lastEffectiveTheme = effective;
            RaiseThemeChanged();
        }

        private void RaiseThemeChanged()
        {
            Action handlers = ThemeChanged;
            if (handlers == null) return;
            // Isolated per subscriber (like Strings.LanguageChanged): one
            // faulty pane must not block the theme flip for the others.
            foreach (Action handler in handlers.GetInvocationList())
            {
                try { handler(); }
                catch (Exception ex) { Logger.Error("ui", "ThemeChanged handler failed", ex); }
            }
        }

        private void EnsurePolling()
        {
            // The timer lives on the dispatcher that first applied a
            // theme; if that pane's dispatcher shut down, the timer is
            // dead and must be recreated on the next pane instead of
            // silently never following Windows again.
            if (_pollTimer != null &&
                (_pollTimer.Dispatcher.HasShutdownStarted ||
                 _pollTimer.Dispatcher.HasShutdownFinished))
            {
                try { _pollTimer.Stop(); } catch { }
                _pollTimer = null;
            }
            if (_pollTimer != null) return;
            _pollTimer = new System.Windows.Threading.DispatcherTimer();
            _pollTimer.Interval = TimeSpan.FromSeconds(5);
            _lastEffectiveTheme = EffectiveThemeUri;
            _pollTimer.Tick += delegate
            {
                // High Contrast can flip in any theme mode; the Windows
                // light/dark preference only matters in System mode, but
                // EffectiveThemeUri already encodes both, and the event
                // fires only on an actual flip (no 5s flicker/churn).
                string effective = EffectiveThemeUri;
                if (effective == _lastEffectiveTheme) return;
                _lastEffectiveTheme = effective;
                RaiseThemeChanged();
            };
            _pollTimer.Start();
        }
    }
}
