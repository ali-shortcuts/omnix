using System.IO;
using System.Security.Cryptography;
using System.Text;
using OMNIX.Core.Logging;

namespace OMNIX.Core.Settings
{
    /// <summary>
    /// Windows-only half of SettingsManager: the process-wide singleton and
    /// DPAPI (CurrentUser) key protection. Kept in its own file so the
    /// cross-process merge/watcher logic in SettingsManager.cs compiles and
    /// is unit-tested on any OS with a fake protector; this file ships only
    /// in OMNIX.Core (net48/Windows). Entropy and scope are unchanged from
    /// earlier builds, so existing settings.dat files keep decrypting.
    /// </summary>
    public sealed partial class SettingsManager
    {
        private static readonly object InstanceGate = new object();
        private static SettingsManager _instance;

        public static SettingsManager Instance
        {
            get
            {
                if (_instance == null)
                {
                    lock (InstanceGate)
                    {
                        if (_instance == null) _instance = new SettingsManager();
                    }
                }
                return _instance;
            }
        }

        public SettingsManager()
            : this(Path.Combine(Logger.BaseDir, "settings.dat"), true,
                  new DpapiSettingsProtector())
        {
        }

        private sealed class DpapiSettingsProtector : ISettingsProtector
        {
            private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("OMNIX::v1::DPAPI");

            public byte[] Protect(byte[] plain)
            {
#if OMNIX_PURE_TEST
                return plain;
#else
                return ProtectedData.Protect(plain, Entropy, DataProtectionScope.CurrentUser);
#endif
            }

            public byte[] Unprotect(byte[] protectedBytes)
            {
#if OMNIX_PURE_TEST
                return protectedBytes;
#else
                return ProtectedData.Unprotect(protectedBytes, Entropy,
                    DataProtectionScope.CurrentUser);
#endif
            }
        }
    }
}
