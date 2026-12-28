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
    /// personalization setting (SystemEvents.UserPreferenceChanged, no polling).
    /// Windows High Contrast overrides all three: the user's forced palette
    /// (SystemColors) wins over OMNIX colours in every pane and dialog.
    /// Theme dictionaries are attached per view (never to Application.Current) so OMNIX cannot
    /// clash with other WPF-based add-ins inside the same Office process.
    /// </summary>
    public sealed class ThemeManager
    {
        private static readonly ThemeManager _instance = new ThemeManager();
        public static ThemeManager Instance { get { return _instance; } }

        private bool _systemEventsWired;
        private string _lastEffectiveTheme;
        // Bounded self-heal: a failed dictionary load used to wedge
        // the pane in the old theme forever (applied state was
        // recorded before success, so the poll never retried).
        // Clearing the marker lets the 5s poll retry, capped so a
        // permanently broken dictionary cannot error-spam forever.
        private string _failedThemeUri;
        private int _themeApplyFailures;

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
                        // AppsUseLightTheme is primary; some
                        // Windows builds / policies carry only
                        // SystemUsesLightTheme, and the value is
                        // not always a DWORD (REG_QWORD / string
                        // from policy tooling). Reading only an
                        // int Apps value kept System mode light
                        // on a dark Windows. An unparsable primary
                        // value (garbage string from policy
                        // tooling) must fall through to the
                        // secondary too, not just a missing one.
                        bool dark;
                        if (ThemeRegistryValue.TryReadLightTheme(
                                key.GetValue("AppsUseLightTheme"),
                                out dark))
                            return dark;
                        if (ThemeRegistryValue.TryReadLightTheme(
                                key.GetValue("SystemUsesLightTheme"),
                                out dark))
                            return dark;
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
                _failedThemeUri = null;
                _themeApplyFailures = 0;
            }
            catch (Exception ex)
            {
                Logger.Error("ui", "Failed to apply theme " + uri, ex);
                if (_failedThemeUri != uri)
                {
                    _failedThemeUri = uri;
                    _themeApplyFailures = 0;
                }
                if (++_themeApplyFailures <= 3)
                    _lastEffectiveTheme = null; // poll retries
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
            // Event-driven, not a forever 5s registry poll: Windows
            // raises UserPreferenceChanged for light/dark (General)
            // and High Contrast (Accessibility) flips. The singleton
            // lives for the Office process, so one subscription is
            // the whole cost; the event fires only on a real flip.
            if (_systemEventsWired) return;
            _systemEventsWired = true;
            _lastEffectiveTheme = EffectiveThemeUri;
            try
            {
                SystemEvents.UserPreferenceChanged +=
                    OnUserPreferenceChanged;
            }
            catch (Exception ex)
            {
                Logger.Error("ui",
                    "Theme system-events subscription failed", ex);
            }
        }

        private void OnUserPreferenceChanged(object sender,
            UserPreferenceChangedEventArgs e)
        {
            if (e.Category != UserPreferenceCategory.General &&
                e.Category != UserPreferenceCategory.Accessibility &&
                e.Category != UserPreferenceCategory.Color)
                return;
            string effective = EffectiveThemeUri;
            if (effective == _lastEffectiveTheme) return;
            _lastEffectiveTheme = effective;
            RaiseThemeChanged();
        }
    }
}
