using System;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Text;
using Newtonsoft.Json.Linq;

namespace OMNIX.Core.Settings
{
    /// <summary>Riskiest features, each behind a kill switch (pro-quality lane C).</summary>
    public enum FeatureFlag
    {
        DeterministicBuild = 0,
        DualMonitorExport = 1,
        AutoUpdateInstall = 2
    }

    public enum UpdateChannel { Stable = 0, Canary = 1 }

    /// <summary>
    /// Remote manifest piggybacked on the update check, e.g.
    /// {"channel":"canary","rolloutPercent":10,"disabled":["auto-update-install"]}
    /// Parsing NEVER throws: null/garbage/offline => null => fail-open (defaults).
    /// </summary>
    public sealed class RemoteFlagManifest
    {
        public UpdateChannel Channel { get; private set; }
        public int RolloutPercent { get; private set; }
        private readonly HashSet<string> _disabled = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        public bool IsDisabled(string key) { return key != null && _disabled.Contains(key); }

        public static RemoteFlagManifest Parse(string json)
        {
            if (string.IsNullOrWhiteSpace(json)) return null;
            try
            {
                var root = JObject.Parse(json);
                var m = new RemoteFlagManifest { RolloutPercent = 100 };
                var ch = (string)root["channel"];
                m.Channel = string.Equals(ch, "canary", StringComparison.OrdinalIgnoreCase)
                    ? UpdateChannel.Canary : UpdateChannel.Stable;
                var pct = root["rolloutPercent"];
                if (pct != null && pct.Type == JTokenType.Integer)
                    m.RolloutPercent = Math.Max(0, Math.Min(100, (int)pct));
                var dis = root["disabled"] as JArray;
                if (dis != null)
                    foreach (var t in dis)
                        if (t.Type == JTokenType.String) m._disabled.Add((string)t);
                return m;
            }
            catch { return null; } // fail-open: a bad manifest must never brick features
        }
    }

    /// <summary>
    /// Local feature-flag registry. Defaults ON. Precedence:
    /// local kill switch (settings) &gt; remote disabled list &gt; canary rollout &gt; default.
    /// Offline / no manifest = fail-open with local overrides still honoured.
    /// </summary>
    public sealed class FeatureFlagRegistry
    {
        private readonly IDictionary<string, bool> _localOverrides;
        private readonly RemoteFlagManifest _remote;
        private readonly string _installId;

        public FeatureFlagRegistry(IDictionary<string, bool> localOverrides,
            RemoteFlagManifest remote, string installId)
        {
            _localOverrides = localOverrides;
            _remote = remote;
            _installId = installId ?? string.Empty;
        }

        public static string Key(FeatureFlag flag)
        {
            switch (flag)
            {
                case FeatureFlag.DeterministicBuild: return "deterministic-build";
                case FeatureFlag.DualMonitorExport: return "dual-monitor-export";
                case FeatureFlag.AutoUpdateInstall: return "auto-update-install";
                default: return flag.ToString();
            }
        }

        public bool IsEnabled(FeatureFlag flag)
        {
            string key = Key(flag);
            bool local;
            if (_localOverrides != null && _localOverrides.TryGetValue(key, out local))
                return local; // explicit user kill switch wins over everything
            if (_remote == null) return true; // offline: fail-open
            if (_remote.IsDisabled(key)) return false; // remote kill switch
            if (_remote.Channel == UpdateChannel.Canary)
                return Bucket(_installId, key) < _remote.RolloutPercent;
            return true;
        }

        /// <summary>All gated flags, for settings UI / sanitizing.</summary>
        public static readonly FeatureFlag[] All =
        {
            FeatureFlag.DeterministicBuild,
            FeatureFlag.DualMonitorExport,
            FeatureFlag.AutoUpdateInstall
        };

        /// <summary>Stable 0..99 bucket per install+flag: same machine, same answer.</summary>
        internal static int Bucket(string installId, string key)
        {
            using (var sha = SHA256.Create())
            {
                var hash = sha.ComputeHash(Encoding.UTF8.GetBytes((installId ?? "") + "|" + key));
                return ((hash[0] << 8) | hash[1]) % 100;
            }
        }
    }

    /// <summary>
    /// Process-wide gate consulted at the three wired entry points
    /// (deterministic database build, dual-monitor export, update
    /// install). Default ON and fail-open: no settings provider, no
    /// remote manifest, or any error means enabled, so behaviour is
    /// unchanged until a local kill switch is explicitly turned off
    /// in Settings or a remote manifest disables the flag. The
    /// settings provider is registered by SettingsManager (avoids a
    /// Logging -> SettingsManager singleton cycle in the monitor);
    /// the remote manifest is set by the update check when the
    /// release payload carries a "featureFlags" object.
    /// </summary>
    public static class FeatureFlagGate
    {
        private static volatile Func<OmnixSettings> _settingsProvider;
        private static volatile RemoteFlagManifest _remote;

        public static void RegisterSettingsProvider(
            Func<OmnixSettings> provider)
        {
            _settingsProvider = provider;
        }

        /// <summary>Null/garbage clears to fail-open; never throws.</summary>
        public static void SetRemoteManifest(string json)
        {
            _remote = RemoteFlagManifest.Parse(json);
        }

        public static bool IsRemotelyDisabled(FeatureFlag flag)
        {
            try
            {
                var remote = _remote;
                return remote != null &&
                    remote.IsDisabled(FeatureFlagRegistry.Key(flag));
            }
            catch { return false; }
        }

        public static bool IsEnabled(FeatureFlag flag)
        {
            OmnixSettings settings = null;
            try
            {
                var provider = _settingsProvider;
                if (provider != null) settings = provider();
            }
            catch { settings = null; }
            return IsEnabled(settings, flag);
        }

        public static bool IsEnabled(OmnixSettings settings,
            FeatureFlag flag)
        {
            try
            {
                return new FeatureFlagRegistry(
                    settings != null
                        ? settings.FeatureFlagOverrides : null,
                    _remote, InstallBucketId()).IsEnabled(flag);
            }
            catch { return true; } // fail-open: never brick a feature
        }

        // Stable per machine+user bucket input for canary rollout.
        // Hashed inside Bucket(); never stored, logged or sent.
        private static string InstallBucketId()
        {
            try
            {
                return Environment.MachineName + "|" +
                    Environment.UserName;
            }
            catch { return string.Empty; }
        }
    }
}
