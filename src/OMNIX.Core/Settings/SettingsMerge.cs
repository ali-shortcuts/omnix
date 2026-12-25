using System;
using System.Collections.Generic;
using Newtonsoft.Json.Linq;

namespace OMNIX.Core.Settings
{
    /// <summary>
    /// Pure three-way merge for cross-process settings sync. Excel, Word and
    /// PowerPoint are separate processes sharing one settings.dat; each holds
    /// its own in-memory copy. Without a merge, any save from a stale process
    /// (mode toggle, language switch, model click) silently reverted every
    /// change made in the other hosts — including resurrecting deleted API
    /// keys and deleting newly added ones.
    ///
    /// Inputs: baseState = state this process last loaded from / wrote to
    /// disk, current = in-memory state (may carry unsaved local edits),
    /// remote = state now on disk (another host's save). Rules per field:
    /// unchanged locally -> take remote; unchanged remotely -> keep local;
    /// changed both to the same value -> that value; changed both
    /// differently -> local wins, except the safety fields Privacy,
    /// AgentMode and VisionOverride, where the MORE RESTRICTIVE wins (a stale process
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

        private static JToken MergeToken(JToken baseState, JToken current, JToken remote, string fieldName,
            string parentField = null)
        {
            if (DeepEqual(current, baseState)) return Clone(remote);
            if (DeepEqual(remote, baseState)) return Clone(current);
            if (DeepEqual(current, remote)) return Clone(current);

            // SavedModels lists are multi-select sets: both hosts
            // keeping different models must union, not local-wins
            // (the other host's kept models silently vanished).
            // An unkeep on either side still wins for base items.
            if (string.Equals(parentField, "SavedModels",
                    StringComparison.OrdinalIgnoreCase) &&
                current is JArray && remote is JArray)
            {
                JArray setMerged = MergeStringSet(
                    baseState as JArray, (JArray)current, (JArray)remote);
                if (setMerged != null) return setMerged;
            }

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
                    JToken value = MergeToken(b, c, r, name, fieldName);
                    if (value != null) result[name] = value;
                }
                return result;
            }

            // String arrays (SavedModels per provider) merge as a
            // three-way set: additions from either host survive and a
            // deletion on either side is honoured. Local-wins here
            // silently dropped models the other host had just saved
            // whenever both hosts touched the same provider's list.
            var mergedArray = MergeStringArray(baseState, current, remote);
            if (mergedArray != null) return mergedArray;

            // Both sides changed the same scalar differently.
            if (fieldName != null)
            {
                int restrictive;
                if (TryMostRestrictive(fieldName, current, remote, out restrictive))
                {
                    // Boolean safety fields stay boolean in the merged
                    // JSON (1/0 would deserialize as a corrupt bool).
                    if ((current != null && current.Type == JTokenType.Boolean &&
                         remote != null && remote.Type == JTokenType.Boolean) ||
                        string.Equals(fieldName, "MonitorFullChatText",
                            StringComparison.OrdinalIgnoreCase))
                        return new JValue(restrictive != 0);
                    return new JValue(restrictive);
                }
            }
            return Clone(current);
        }

        /// <summary>Three-way set merge for SavedModels string lists:
        /// additions from both sides union (current order first, then
        /// remote additions); a base item removed by either side stays
        /// removed. Returns null for non-string arrays (caller falls
        /// back to local-wins).</summary>
        private static JArray MergeStringSet(JArray baseState,
            JArray current, JArray remote)
        {
            // Ordinal: model ids are case-sensitive on several
            // providers ("Qwen/..." vs "qwen/..." are different
            // models); case-folding collapsed both kept models into
            // one and let a removal of one delete the other.
            var baseSet = new HashSet<string>(StringComparer.Ordinal);
            var currentSet = new HashSet<string>(StringComparer.Ordinal);
            var remoteSet = new HashSet<string>(StringComparer.Ordinal);
            foreach (var pair in new[]
            {
                new KeyValuePair<JArray, HashSet<string>>(baseState, baseSet),
                new KeyValuePair<JArray, HashSet<string>>(current, currentSet),
                new KeyValuePair<JArray, HashSet<string>>(remote, remoteSet)
            })
            {
                if (pair.Key == null) continue;
                foreach (JToken item in pair.Key)
                {
                    if (item.Type != JTokenType.String) return null;
                    pair.Value.Add((string)item);
                }
            }
            var result = new JArray();
            var added = new HashSet<string>(StringComparer.Ordinal);
            foreach (JToken item in current)
            {
                string value = (string)item;
                // Base item the other host unkept: honour the unkeep.
                if (baseSet.Contains(value) && !remoteSet.Contains(value))
                    continue;
                if (added.Add(value)) result.Add(value);
            }
            foreach (JToken item in remote)
            {
                string value = (string)item;
                // Only remote additions join; base items absent from
                // current were unkept locally.
                if (baseSet.Contains(value)) continue;
                if (added.Add(value)) result.Add(value);
            }
            return result;
        }

        // Three-way set merge for arrays whose every entry is a string.
        // Returns null when any side is not such an array (caller falls
        // back to scalar rules). Order: current order first, then remote
        // additions in remote order. A base entry missing from either
        // side was deleted there and stays deleted.
        private static JToken MergeStringArray(JToken baseState, JToken current, JToken remote)
        {
            var currentArray = current as JArray;
            var remoteArray = remote as JArray;
            if (currentArray == null || remoteArray == null) return null;
            var baseArray = baseState as JArray;
            if (baseState != null && baseArray == null) return null;

            List<string> baseList, currentList, remoteList;
            if (!TryStringList(baseArray, out baseList) ||
                !TryStringList(currentArray, out currentList) ||
                !TryStringList(remoteArray, out remoteList))
                return null;

            var baseSet = new HashSet<string>(baseList, StringComparer.Ordinal);
            var currentSet = new HashSet<string>(currentList, StringComparer.Ordinal);
            var remoteSet = new HashSet<string>(remoteList, StringComparer.Ordinal);
            var result = new JArray();
            var emitted = new HashSet<string>(StringComparer.Ordinal);
            foreach (string value in currentList)
            {
                // Kept locally: survives unless it is a base entry the
                // remote host deleted.
                if (baseSet.Contains(value) && !remoteSet.Contains(value)) continue;
                if (emitted.Add(value)) result.Add(value);
            }
            foreach (string value in remoteList)
            {
                // Remote additions only; base entries missing locally
                // were deleted locally and must not resurrect.
                if (baseSet.Contains(value)) continue;
                if (emitted.Add(value)) result.Add(value);
            }
            return result;
        }


        private static bool TryStringList(JArray array, out List<string> values)
        {
            values = new List<string>();
            if (array == null) return true;
            foreach (JToken entry in array)
            {
                if (entry == null || entry.Type != JTokenType.String) return false;
                values.Add((string)entry);
            }
            return true;
        }
        /// <summary>
        /// API-key merge (plaintext dictionaries; ciphertext is never merged
        /// because DPAPI re-protection changes the blob every save). A
        /// deletion on EITHER side wins over a change on the other — a
        /// revoked key must not be resurrected by a stale host, and a
        /// queued snapshot captured before another host cleared the key
        /// must not resurrect it by flushing its older rotation after
        /// the clear. (Addition where base had no key is not a deletion
        /// race and is kept.)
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
                else if (c == null || r == null) winner = null; // delete beats change, either side
                else winner = c;                     // both rotated: local explicit value
                if (winner != null) result[name] = winner;
            }
            return result;
        }

        /// <summary>Queued-save safety overlay. A queued snapshot is
        /// captured up to ~400ms before it flushes; a safety tightening
        /// made live AFTER the snapshot (privacy to LocalOnly, mode to
        /// Ask, vision to No, monitor opt-out) was kept in memory by
        /// the effective-state merge but the older loosened snapshot
        /// still landed on disk, where another host (or a crash +
        /// restart) resurrected it. Overlay: when live differs from
        /// the snapshot on a safety field, the disk result takes the
        /// MORE RESTRICTIVE of live vs merged. Loosenings made after
        /// the snapshot are NOT written early. Returns field names
        /// overlaid (values never reported).</summary>
        public static List<string> ApplyLiveSafetyOverlay(
            JObject snapshot, JObject live, JObject merged)
        {
            var overlaid = new List<string>();
            if (snapshot == null || live == null || merged == null)
                return overlaid;
            string[] fields =
            {
                "Privacy", "AgentMode", "VisionOverride",
                "MonitorFullChatText", "PreferLocalWhenAvailable",
                "ConfirmEveryWrite",
                // Exposure caps: a just-lowered cap must reach disk
                // with the queued flush, not resurrect on restart.
                "ContextMaxChars", "ContextMaxTokens",
                "ContextMaxCells", "HistoryMaxMessages",
                "HistoryMaxAgeDays"
            };
            foreach (string field in fields)
            {
                JToken snap = Get(snapshot, field);
                JToken liveValue = Get(live, field);
                if (DeepEqual(snap, liveValue)) continue;
                JToken mergedValue = Get(merged, field);
                JToken winner;
                if (field == "AgentMode")
                {
                    // Mode merge is explicit-choice, not restrictive:
                    // only a live TIGHTENING vs the snapshot overlays.
                    int liveRank = AgentModeWriteRank(liveValue);
                    int snapRank = AgentModeWriteRank(snap);
                    if (liveRank >= snapRank) continue;
                    // ...and only when live is also tighter than
                    // what the merge already produced: another host
                    // may have tightened further (Ask) than this
                    // host's post-snapshot Plan, and overlaying Plan
                    // silently loosened that Ask on disk.
                    if (liveRank >= AgentModeWriteRank(mergedValue))
                        continue;
                    winner = Clone(liveValue);
                }
                else
                {
                    int restrictive;
                    if (!TryMostRestrictive(field, liveValue, mergedValue,
                            out restrictive))
                        continue;
                    bool booleanField = field == "MonitorFullChatText" ||
                        field == "PreferLocalWhenAvailable" ||
                        field == "ConfirmEveryWrite";
                    winner = booleanField
                        ? (JToken)new JValue(restrictive != 0)
                        : new JValue(restrictive);
                }
                if (!DeepEqual(winner, mergedValue))
                {
                    merged[field] = winner;
                    overlaid.Add(field);
                }
            }
            // Pending loosenings: cancelling a pending Plan->Full /
            // privacy loosening after the snapshot (live cleared it)
            // must win over the queued snapshot on disk, or a crash
            // resurrects a loosening the user just revoked.
            foreach (string field in new[]
                     {
                         "PendingAgentMode", "PendingAgentModeFrom",
                         "PendingPrivacy", "PendingPrivacyFrom"
                     })
            {
                JToken snap = Get(snapshot, field);
                JToken liveValue = Get(live, field);
                if (DeepEqual(snap, liveValue)) continue;
                bool liveCleared = liveValue == null ||
                    liveValue.Type == JTokenType.Null ||
                    (liveValue.Type == JTokenType.String &&
                        string.IsNullOrWhiteSpace((string)liveValue));
                bool snapSet = snap != null &&
                    snap.Type != JTokenType.Null &&
                    !(snap.Type == JTokenType.String &&
                        string.IsNullOrWhiteSpace((string)snap));
                if (!liveCleared || !snapSet) continue;
                JToken winner = liveValue == null
                    ? (JToken)new JValue((string)null)
                    : Clone(liveValue);
                if (!DeepEqual(winner, Get(merged, field)))
                {
                    merged[field] = winner;
                    overlaid.Add(field);
                }
            }
            return overlaid;
        }

        private static int AgentModeWriteRank(JToken token)
        {
            int value;
            if (!TryInt(token, out value) &&
                !TryEnumName("AgentMode", token, out value))
                return 1; // unknown reads as Plan, never Full
            return value == 1 ? 0 : value == 2 ? 2 : 1; // Ask<Plan<Edit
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
            // Full-chat monitor recording: false (opt-out) is the
            // restrictive value; null means default-on. A stale host
            // that kept recording on must not loosen another host's
            // opt-out in a both-changed merge.
            if (string.Equals(fieldName, "MonitorFullChatText",
                    StringComparison.OrdinalIgnoreCase))
            {
                bool cOn = current == null ||
                    current.Type == JTokenType.Null ||
                    (current.Type == JTokenType.Boolean && (bool)current);
                bool rOn = remote == null ||
                    remote.Type == JTokenType.Null ||
                    (remote.Type == JTokenType.Boolean && (bool)remote);
                bool cValid = current == null ||
                    current.Type == JTokenType.Null ||
                    current.Type == JTokenType.Boolean;
                bool rValid = remote == null ||
                    remote.Type == JTokenType.Null ||
                    remote.Type == JTokenType.Boolean;
                if (!cValid || !rValid) return false;
                winner = (cOn && rOn) ? 1 : 0;
                return true;
            }
            // Boolean safety fields: true is the restrictive value
            // (prefer local providers / confirm every write). A stale
            // host must not loosen either by winning a both-changed race.
            if (string.Equals(fieldName, "PreferLocalWhenAvailable", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(fieldName, "ConfirmEveryWrite", StringComparison.OrdinalIgnoreCase))
            {
                bool cBool, rBool;
                if (!TryBool(current, out cBool) || !TryBool(remote, out rBool)) return false;
                winner = (cBool || rBool) ? 1 : 0;
                return true;
            }
            int c, r;
            if (!TryInt(current, out c) || !TryInt(remote, out r))
            {
                // Hand-edited/legacy files can carry enum names; parse
                // them too, or the merge falls back to local-wins and a
                // stale "CloudAllowed"/"Edit" loosens the other host.
                if (!TryEnumName(fieldName, current, out c) ||
                    !TryEnumName(fieldName, remote, out r))
                    return false;
            }
            if (string.Equals(fieldName, "Privacy", StringComparison.OrdinalIgnoreCase))
            {
                // PrivacyMode: LocalOnly=0, CloudAllowed=1, AskBeforeSending=2.
                // Restrictiveness: LocalOnly > AskBeforeSending > CloudAllowed.
                winner = PrivacyRank(c) >= PrivacyRank(r) ? c : r;
                return true;
            }
            if (string.Equals(fieldName, "AgentMode", StringComparison.OrdinalIgnoreCase))
            {
                // AgentMode is an explicit user choice, not a safety
                // cap: the newest local selection must win. Treating
                // Ask as "most restrictive" locked Ali in Ask after he
                // selected Plan/Full access (stale remote Ask won).
                winner = c;
                return true;
            }
            if (string.Equals(fieldName, "VisionOverride", StringComparison.OrdinalIgnoreCase))
            {
                // VisionOverride: Auto=0, Yes=1, No=2. "No" means never
                // send a screenshot image to a provider; a stale host must
                // not loosen it back to Yes/Auto.
                // Restrictiveness: No > Auto > Yes.
                winner = VisionRank(c) >= VisionRank(r) ? c : r;
                return true;
            }
            // Exposure/retention caps: the smaller value sends/keeps
            // less, so it wins a both-changed race.
            if (string.Equals(fieldName, "ContextMaxChars", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(fieldName, "ContextMaxTokens", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(fieldName, "ContextMaxCells", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(fieldName, "HistoryMaxMessages", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(fieldName, "HistoryMaxAgeDays", StringComparison.OrdinalIgnoreCase))
            {
                winner = Math.Min(c, r);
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

        private static int VisionRank(int value)
        {
            return value == 2 ? 2 : value == 0 ? 1 : 0;
        }

        private static bool TryBool(JToken token, out bool value)
        {
            value = false;
            if (token == null || token.Type != JTokenType.Boolean) return false;
            value = token.Value<bool>();
            return true;
        }

        private static bool TryEnumName(string fieldName, JToken token, out int value)
        {
            value = 0;
            if (token == null) return false;
            if (token.Type == JTokenType.Integer) return TryInt(token, out value);
            if (token.Type != JTokenType.String) return false;
            string name = ((string)token ?? "").Trim();
            if (string.Equals(fieldName, "Privacy", StringComparison.OrdinalIgnoreCase))
            {
                if (Eq(name, "LocalOnly")) { value = 0; return true; }
                if (Eq(name, "CloudAllowed")) { value = 1; return true; }
                if (Eq(name, "AskBeforeSending")) { value = 2; return true; }
                return false;
            }
            if (string.Equals(fieldName, "AgentMode", StringComparison.OrdinalIgnoreCase))
            {
                if (Eq(name, "Plan")) { value = 0; return true; }
                if (Eq(name, "Ask")) { value = 1; return true; }
                if (Eq(name, "Edit")) { value = 2; return true; }
                return false;
            }
            if (string.Equals(fieldName, "VisionOverride", StringComparison.OrdinalIgnoreCase))
            {
                if (Eq(name, "Auto")) { value = 0; return true; }
                if (Eq(name, "Yes")) { value = 1; return true; }
                if (Eq(name, "No")) { value = 2; return true; }
                return false;
            }
            return false;
        }

        private static bool Eq(string a, string b)
        {
            return string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
        }

        private static bool TryInt(JToken token, out int value)
        {
            value = 0;
            if (token == null || token.Type != JTokenType.Integer) return false;
            // A hand-edited/corrupt huge integer (beyond Int32/Int64)
            // made Value<int>() throw OverflowException out of the
            // merge, crashing the save instead of falling back.
            try
            {
                long raw = token.Value<long>();
                if (raw < int.MinValue || raw > int.MaxValue) return false;
                value = (int)raw;
                return true;
            }
            catch { return false; }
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
