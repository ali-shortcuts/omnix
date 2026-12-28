using System;
using System.Collections.Generic;
using OMNIX.Core.Settings;

// Pro-quality lane C: feature flags / kill switch / canary channel.
internal static class FeatureFlagTests
{
    public static void Run(Action<bool, string, string> check)
    {
        var all = new[] { FeatureFlag.DeterministicBuild, FeatureFlag.DualMonitorExport, FeatureFlag.AutoUpdateInstall };

        // Default ON, offline fail-open.
        var offline = new FeatureFlagRegistry(null, null, "install-1");
        foreach (var f in all) check(offline.IsEnabled(f), "flags default on offline " + f, null);
        check(RemoteFlagManifest.Parse(null) == null, "flags manifest null", null);
        check(RemoteFlagManifest.Parse("not json {{{") == null, "flags manifest garbage fail-open", null);
        check(RemoteFlagManifest.Parse("") == null, "flags manifest empty", null);

        // Local kill switch wins over remote + default.
        var local = new Dictionary<string, bool> { { "deterministic-build", false } };
        var remoteOn = RemoteFlagManifest.Parse("{\"channel\":\"stable\",\"rolloutPercent\":100}");
        var r1 = new FeatureFlagRegistry(local, remoteOn, "install-1");
        check(!r1.IsEnabled(FeatureFlag.DeterministicBuild), "flags local kill wins", null);
        check(r1.IsEnabled(FeatureFlag.AutoUpdateInstall), "flags local kill scoped", null);

        // Remote kill switch.
        var remoteKill = RemoteFlagManifest.Parse("{\"disabled\":[\"auto-update-install\"]}");
        var r2 = new FeatureFlagRegistry(null, remoteKill, "install-1");
        check(!r2.IsEnabled(FeatureFlag.AutoUpdateInstall), "flags remote kill", null);
        check(r2.IsEnabled(FeatureFlag.DeterministicBuild), "flags remote kill scoped", null);

        // Local explicit ON overrides remote kill (user's own machine, user's choice).
        var localOn = new Dictionary<string, bool> { { "auto-update-install", true } };
        check(new FeatureFlagRegistry(localOn, remoteKill, "i").IsEnabled(FeatureFlag.AutoUpdateInstall),
            "flags local on overrides remote", null);

        // Canary rollout: 0% nobody, 100% everybody, stable ignores percent.
        var canary0 = RemoteFlagManifest.Parse("{\"channel\":\"canary\",\"rolloutPercent\":0}");
        var canary100 = RemoteFlagManifest.Parse("{\"channel\":\"canary\",\"rolloutPercent\":100}");
        foreach (var f in all)
        {
            check(!new FeatureFlagRegistry(null, canary0, "install-1").IsEnabled(f), "flags canary 0% " + f, null);
            check(new FeatureFlagRegistry(null, canary100, "install-1").IsEnabled(f), "flags canary 100% " + f, null);
        }
        var stable0 = RemoteFlagManifest.Parse("{\"channel\":\"stable\",\"rolloutPercent\":0}");
        check(new FeatureFlagRegistry(null, stable0, "install-1").IsEnabled(FeatureFlag.DeterministicBuild),
            "flags stable ignores rollout", null);

        // Rollout clamped + bucket deterministic + roughly uniform.
        var clamp = RemoteFlagManifest.Parse("{\"channel\":\"canary\",\"rolloutPercent\":999}");
        check(clamp.RolloutPercent == 100, "flags rollout clamped", clamp.RolloutPercent.ToString());
        var canary10 = RemoteFlagManifest.Parse("{\"channel\":\"canary\",\"rolloutPercent\":10}");
        int enabled = 0;
        for (int i = 0; i < 1000; i++)
            if (new FeatureFlagRegistry(null, canary10, "install-" + i).IsEnabled(FeatureFlag.AutoUpdateInstall)) enabled++;
        check(enabled > 50 && enabled < 160, "flags canary 10% approx", enabled.ToString());
        bool same = new FeatureFlagRegistry(null, canary10, "install-7").IsEnabled(FeatureFlag.AutoUpdateInstall)
                 == new FeatureFlagRegistry(null, canary10, "install-7").IsEnabled(FeatureFlag.AutoUpdateInstall);
        check(same, "flags bucket deterministic", null);

        // Settings round-trip shape: overrides dictionary + channel name exist.
        var s = new OmnixSettings { FeatureFlagOverrides = local, UpdateChannelName = "canary" };
        check(s.FeatureFlagOverrides["deterministic-build"] == false && s.UpdateChannelName == "canary",
            "flags settings fields", null);

        // Wired gate: default ON, local kill switch, remote manifest,
        // fail-open reset, and settings sanitizing (v0.2 integration).
        FeatureFlagGate.SetRemoteManifest(null);
        check(FeatureFlagGate.IsEnabled(null, FeatureFlag.DeterministicBuild),
            "flags gate default on", null);
        check(!FeatureFlagGate.IsEnabled(s, FeatureFlag.DeterministicBuild),
            "flags gate local kill", null);
        check(FeatureFlagGate.IsEnabled(s, FeatureFlag.AutoUpdateInstall),
            "flags gate local kill scoped", null);
        FeatureFlagGate.SetRemoteManifest(
            "{\"disabled\":[\"auto-update-install\"]}");
        check(!FeatureFlagGate.IsEnabled(null, FeatureFlag.AutoUpdateInstall),
            "flags gate remote kill", null);
        check(FeatureFlagGate.IsRemotelyDisabled(FeatureFlag.AutoUpdateInstall),
            "flags gate remote kill reported", null);
        FeatureFlagGate.SetRemoteManifest("garbage {{{");
        check(FeatureFlagGate.IsEnabled(null, FeatureFlag.AutoUpdateInstall),
            "flags gate garbage manifest fail-open", null);
        FeatureFlagGate.SetRemoteManifest(null);
        var dirty = new OmnixSettings
        {
            FeatureFlagOverrides = new Dictionary<string, bool>
            {
                { "Deterministic-Build", false },
                { "unknown-flag", false }
            },
            UpdateChannelName = "BETA"
        };
        dirty.ClampLimits();
        check(dirty.FeatureFlagOverrides.Count == 1 &&
              dirty.FeatureFlagOverrides["deterministic-build"] == false,
            "flags clamp keeps known keys only", null);
        check(dirty.UpdateChannelName == "stable",
            "flags clamp channel normalized", dirty.UpdateChannelName);
    }
}
