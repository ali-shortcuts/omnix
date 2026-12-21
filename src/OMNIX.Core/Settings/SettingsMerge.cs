using System;
using System.Collections.Generic;
using Newtonsoft.Json.Linq;

namespace OMNIX.Core.Settings
{
    /// <summary>
    /// Pure three-way merge for cross-process settings sync. Excel, Word and
    /// PowerPoint are separate processes sharing one settings.dat; each holds
    /// its own in-memory copy. Without a merge, any save from a stale process
    /// (mode toggle, language switch, failover) silently reverted every
    /// change made in the other hosts — including resurrecting deleted API
    /// keys and deleting newly added ones.
    ///
    /// Inputs: baseState = state this process last loaded from / wrote to
    /// disk, current = in-memory state (may carry unsaved local edits),
    /// remote = state now on disk (another host's save). Rules per field:
    /// unchanged locally -> take remote; unchanged remotely -> keep local;
    /// changed both to the same value -> that value; changed both
    /// differently -> local wins, except the safety fields Privacy and
    /// AgentMode, where the MORE RESTRICTIVE value wins (a stale process
    /// must never loosen LocalOnly/Ask chosen in another host).
    /// Nested objects (Models, SavedModels, endpoint configs) merge per key.
    /// No DPAPI/WPF/Office dependency: unit-tested on any OS.
    /// </summary>
    public static class SettingsMerge
    {
        public static JObject MergeSettings(JObject baseState, JObject current, JObject remote)
        {
            var merged = MergeToken(baseState, current, remote, null) as JObject;
            return merged ?? new JObject();
        }

        private static JToken MergeToken(JToken baseState, JToken current, JToken remote, string fieldName)
        {
            if (DeepEqual(current, baseState)) return Clone(remote);
            if (DeepEqual(remote, baseState)) return Clone(current);
            if (DeepEqual(current, remote)) return Clone(current);

            var baseObj = baseState as JObject;
            var currentObj = current as JObject;
            var remoteObj = remote as JObject;
            if (currentObj != null && remoteObj != null && (baseObj != null || baseState == null))
            {
                var result = new JObject();
                var names = new List<string>();
                var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                CollectNames(baseObj, names, seen);
                CollectNames(currentObj, names, seen);
                CollectNames(remoteObj, names, seen);
                foreach (string name in names)
                {
                    JToken b = Get(baseObj, name);
                    JToken c = Get(currentObj, name);
                    JToken r = Get(remoteObj, name);
                    if (c == null && b != null)
                    {
                        // Local deletion: honoured unless the other host
                        // changed the entry meanwhile (then keep theirs
                        // rather than silently dropping their edit).
                        if (r != null && !DeepEqual(r, b)) result[name] = Clone(r);
                        continue;
                    }
                    if (r == null && b != null && DeepEqual(c, b))
                        continue; // remote deletion, locally untouched
                    JToken value = MergeToken(b, c, r, name);
                    if (value != null) result[name] = value;
                }
                return result;
            }

            // Both sides changed the same scalar differently.
            if (fieldName != null)
            {
                int restrictive;
                if (TryMostRestrictive(fieldName, current, remote, out restrictive))
                    return new JValue(restrictive);
            }
            return Clone(current);
        }

        /// <summary>
        /// API-key merge (plaintext dictionaries; ciphertext is never merged
        /// because DPAPI re-protection changes the blob every save). A local
        /// deletion always wins — a revoked key must not be resurrected by a
        /// stale host. A remote deletion wins over a locally untouched key.
        /// </summary>
        public static Dictionary<string, string> MergeKeys(
            IDictionary<string, string> baseState,
            IDictionary<string, string> current,
            IDictionary<string, string> remote)
        {
            var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (baseState != null) foreach (string k in baseState.Keys) names.Add(k);
            if (current != null) foreach (string k in current.Keys) names.Add(k);
            if (remote != null) foreach (string k in remote.Keys) names.Add(k);

            foreach (string name in names)
            {
                string b = Get(baseState, name);
                string c = Get(current, name);
                string r = Get(remote, name);
                string winner;
                if (c == b) winner = r;              // untouched locally (incl. both absent)
                else if (r == b) winner = c;         // untouched remotely
                else if (c == null) winner = null;   // local delete beats remote change
                else winner = c;                     // both changed: local explicit value
                if (winner != null) result[name] = winner;
            }
            return result;
        }

        /// <summary>Top-level field names whose values differ (for change
        /// notification; values themselves — which may be sensitive — are
        /// never reported).</summary>
        public static List<string> DiffFields(JObject before, JObject after)
        {
            var fields = new List<string>();
            var names = new List<string>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            CollectNames(before, names, seen);
            CollectNames(after, names, seen);
            foreach (string name in names)
                if (!DeepEqual(Get(before, name), Get(after, name))) fields.Add(name);
            return fields;
        }

        public static bool KeysEqual(IDictionary<string, string> a, IDictionary<string, string> b)
        {
            int countA = a == null ? 0 : a.Count;
            int countB = b == null ? 0 : b.Count;
            if (countA != countB) return false;
            if (a == null) return true;
            foreach (var kv in a)
                if (Get(b, kv.Key) != kv.Value) return false;
            return true;
        }

        private static bool TryMostRestrictive(string fieldName, JToken current, JToken remote, out int winner)
        {
            winner = 0;
            int c, r;
            if (!TryInt(current, out c) || !TryInt(remote, out r)) return false;
            if (string.Equals(fieldName, "Privacy", StringComparison.OrdinalIgnoreCase))
            {
                // PrivacyMode: LocalOnly=0, CloudAllowed=1, AskBeforeSending=2.
                // Restrictiveness: LocalOnly > AskBeforeSending > CloudAllowed.
                winner = PrivacyRank(c) >= PrivacyRank(r) ? c : r;
                return true;
            }
            if (string.Equals(fieldName, "AgentMode", StringComparison.OrdinalIgnoreCase))
            {
                // AgentMode: Plan=0, Ask=1, Edit=2.
                // Restrictiveness: Ask > Plan > Edit.
                winner = AgentModeRank(c) >= AgentModeRank(r) ? c : r;
                return true;
            }
            return false;
        }

        private static int PrivacyRank(int value)
        {
            return value == 0 ? 2 : value == 2 ? 1 : 0;
        }

        private static int AgentModeRank(int value)
        {
            return value == 1 ? 2 : value == 0 ? 1 : 0;
        }

        private static bool TryInt(JToken token, out int value)
        {
            value = 0;
            if (token == null || token.Type != JTokenType.Integer) return false;
            value = token.Value<int>();
            return true;
        }

        private static void CollectNames(JObject obj, List<string> names, HashSet<string> seen)
        {
            if (obj == null) return;
            foreach (JProperty prop in obj.Properties())
                if (seen.Add(prop.Name)) names.Add(prop.Name);
        }

        private static JToken Get(JObject obj, string name)
        {
            if (obj == null) return null;
            JProperty prop = obj.Property(name, StringComparison.OrdinalIgnoreCase);
            return prop == null ? null : prop.Value;
        }

        private static string Get(IDictionary<string, string> dict, string name)
        {
            if (dict == null) return null;
            string value;
            return dict.TryGetValue(name, out value) ? value : null;
        }

        private static bool DeepEqual(JToken a, JToken b)
        {
            if (a == null || b == null) return a == b;
            return JToken.DeepEquals(a, b);
        }

        private static JToken Clone(JToken token)
        {
            return token == null ? null : token.DeepClone();
        }
    }
}
