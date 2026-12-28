using System;
using System.Collections.Generic;
using System.Linq;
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
            if (merged == null) return new JObject();
            // Explicit local selection supersedes an unseen remote
            // pending switch: host B saved Pending*=groq/model-x while
            // host A's base was still pre-pending; A's explicit pick
            // cancels pending to null, identical to base, so the plain
            // three-way merge resurrected B's pending switch over A's
            // latest pick and ApplyPending overrode it at next request.
            // Only when the local selection/model actually changed:
            // an unrelated local edit keeps the remote pending switch.
            // PendingProviderId/PendingModel are one atomic pair:
            // per-field merge could splice one host's provider with
            // the other host's model (a pair nobody chose, applied
            // at next request). A spliced result takes the whole
            // pair from the side that changed it vs base (local
            // first, matching local-wins).
            {
                string bP = PairPart(Get(baseState, "PendingProviderId"));
                string bM = PairPart(Get(baseState, "PendingModel"));
                string cP = PairPart(Get(current, "PendingProviderId"));
                string cM = PairPart(Get(current, "PendingModel"));
                string rP = PairPart(Get(remote, "PendingProviderId"));
                string rM = PairPart(Get(remote, "PendingModel"));
                string mP = PairPart(Get(merged, "PendingProviderId"));
                string mM = PairPart(Get(merged, "PendingModel"));
                bool spliced = !(mP == cP && mM == cM) &&
                               !(mP == rP && mM == rM);
                if (spliced)
                {
                    bool localChangedPair = cP != bP || cM != bM;
                    merged["PendingProviderId"] = localChangedPair
                        ? PairToken(cP) : PairToken(rP);
                    merged["PendingModel"] = localChangedPair
                        ? PairToken(cM) : PairToken(rM);
                }
            }
            // Endpoint configs are one identity (BaseUrl+Model+
            // ApiType): per-field merge could splice one host's
            // BaseUrl with the other host's Model/ApiType, sending
            // the key to an endpoint pairing nobody chose. A
            // spliced result takes the whole config from the side
            // that changed it vs base (local first, local-wins).
            foreach (string configName in new[]
                     { "CustomProvider", "AgentRouter" })
            {
                JToken bCfg = Get(baseState, configName);
                JToken cCfg = Get(current, configName);
                JToken rCfg = Get(remote, configName);
                JToken mCfg = Get(merged, configName);
                // Compare normalized shapes: a restrictive
                // SupportsVision merge ({value:true} vs
                // {value:false} -> false) equals the
                // normalized remote config, but raw-shape
                // comparison read it as a splice and the
                // whole-config winner resurrected true.
                JToken bNorm = NormalizeEndpointConfig(bCfg);
                JToken cNorm = NormalizeEndpointConfig(cCfg);
                JToken rNorm = NormalizeEndpointConfig(rCfg);
                JToken mNorm = NormalizeEndpointConfig(mCfg);
                bool cfgSpliced = !DeepEqual(mNorm, cNorm) &&
                                  !DeepEqual(mNorm, rNorm);
                if (cfgSpliced)
                {
                    JToken winner = !DeepEqual(cNorm, bNorm)
                        ? cCfg : rCfg;
                    if (winner == null) merged.Remove(configName);
                    else merged[configName] = Clone(winner);
                }
            }
            bool pendingUnseenLocally =
                IsNullOrAbsent(Get(baseState, "PendingProviderId")) &&
                IsNullOrAbsent(Get(current, "PendingProviderId")) &&
                !IsNullOrAbsent(Get(remote, "PendingProviderId"));
            bool selectionChangedLocally =
                !DeepEqual(Get(current, "SelectedProviderId"),
                           Get(baseState, "SelectedProviderId")) ||
                !DeepEqual(Get(current, "Models"), Get(baseState, "Models"));
            if (pendingUnseenLocally && selectionChangedLocally)
            {
                merged["PendingProviderId"] = JValue.CreateNull();
                merged["PendingModel"] = JValue.CreateNull();
            }
            NormalizeStructuralSafetyFields(merged);
            return merged;
        }

        // Structural wrapper forms ({value:x}, [x],
        // {name:x}/{mode:x}) are the same safety value:
        // unparsed they fell back to local-wins in a
        // race, and a verbatim wrapped clone crashed
        // ToObject<OmnixSettings>, loosening Ask to the
        // Plan corrupt-default. Bounded nesting.
        internal static JToken UnwrapStructural(JToken token)
        {
            for (int depth = 0; depth < 4; depth++)
            {
                var array = token as JArray;
                if (array != null && array.Count == 1)
                { token = array[0]; continue; }
                var obj = token as JObject;
                if (obj == null) break;
                if (obj["value"] != null)
                { token = obj["value"]; continue; }
                if (obj.Count == 1 &&
                    (obj["name"] != null || obj["mode"] != null))
                { token = obj["name"] ?? obj["mode"]; continue; }
                break;
            }
            return token;
        }

        // Settings/protectedKeys container in {value:{...}}
        // (sole or beside a marker), [{...}] or [[{...}]]
        // form is the same container; reading it only as a
        // bare JObject skipped Normalize and crashed
        // ToObject, reading the whole file corrupt and
        // loosening Ask/LocalOnly/No to defaults. Null
        // when the token is not a container shape at all.
        public static JObject NormalizeSettingsContainer(
            JToken token)
        {
            for (int depth = 0; depth < 4; depth++)
            {
                var array = token as JArray;
                if (array != null && array.Count == 1)
                { token = array[0]; continue; }
                var obj = token as JObject;
                if (obj == null) return null;
                if (obj["value"] is JObject)
                {
                    // Sole wrapper always unwraps; beside
                    // other keys only when they are markers
                    // (id/object/type), never real settings
                    // fields a genuine object carries.
                    bool markerOnly = true;
                    foreach (var prop in obj.Properties())
                        if (!Eq(prop.Name, "value") &&
                            !Eq(prop.Name, "id") &&
                            !Eq(prop.Name, "object") &&
                            !Eq(prop.Name, "type"))
                            markerOnly = false;
                    if (markerOnly)
                    { token = obj["value"]; continue; }
                }
                return obj;
            }
            return token as JObject;
        }

        // Rewrite wrapped safety fields to the plain
        // int/bool the settings DTO deserializes.
        public static void NormalizeStructuralSafetyFields(
            JObject settings)
        {
            if (settings == null) return;
            foreach (var property in
                     new List<JProperty>(settings.Properties()))
            {
                string field = property.Name;
                JToken token = property.Value;
                // Derived read-only DTO property: a
                // structural form ({value:false}) crashed
                // ToObject ("Error reading boolean") and
                // read the whole file corrupt, loosening
                // Ask/LocalOnly/No with everything else.
                // It is recomputed from MonitorFullChatText;
                // never carry it into deserialization.
                if (Eq(field, "MonitorFullChatTextEnabled"))
                { settings.Remove(field); continue; }
                if (token == null ||
                    token.Type == JTokenType.Null) continue;
                if (Eq(field, "AgentMode") ||
                    Eq(field, "Privacy") ||
                    Eq(field, "VisionOverride") ||
                    Eq(field, "Theme"))
                {
                    int value;
                    bool parsed = TryEnumName(field, token,
                        out value);
                    if (parsed && value >= 0 && value <= 2)
                        settings[field] = value;
                    else
                        // Unparseable structural/string enum
                        // left verbatim crashed ToObject and
                        // reset every guard to corrupt
                        // defaults; an out-of-range numeric
                        // enum (99/-1, bare or wrapped) passed
                        // through to ClampLimits' looser
                        // defaults (Plan/AskBeforeSending/
                        // Auto). Fail closed instead
                        // (Ask/LocalOnly/No; Theme Dark as
                        // ClampLimits reads unknown themes).
                        settings[field] =
                            Eq(field, "AgentMode") ? 1 :
                            Eq(field, "Privacy") ? 0 :
                            Eq(field, "VisionOverride") ? 2 : 2;
                }
                else if (Eq(field, "MonitorFullChatText") ||
                         Eq(field, "PreferLocalWhenAvailable") ||
                         Eq(field, "ConfirmEveryWrite") ||
                         Eq(field, "ExecutionTeachingMode"))
                {
                    bool value;
                    if (token.Type != JTokenType.Boolean &&
                        TryBool(token, out value))
                        settings[field] = value;
                    else if (token.Type != JTokenType.Boolean)
                        // Same crash class: restrictive side
                        // (full-text monitor off, confirm
                        // writes on, prefer local on).
                        settings[field] =
                            Eq(field, "ConfirmEveryWrite") ||
                            Eq(field, "PreferLocalWhenAvailable");
                }
                else if (Eq(field, "SchemaVersion") ||
                         Eq(field, "TaskPaneWidthDip") ||
                         Eq(field, "ExecutionStepDelayMs"))
                {
                    int value;
                    if (token.Type != JTokenType.Integer &&
                        TryInt(token, out value))
                        settings[field] = value;
                    else if (token is JObject || token is JArray)
                        settings.Remove(field);
                }
                else if (IsStringField(field))
                {
                    // Pane/language/provider string fields in
                    // {value}/[x]/{name} form crashed ToObject
                    // and read the whole file corrupt (Ask/
                    // privacy reset with everything else).
                    JToken unwrapped = UnwrapStructural(token);
                    if (unwrapped != null &&
                        unwrapped.Type == JTokenType.String)
                        settings[field] = (string)unwrapped;
                    else if (token is JObject || token is JArray)
                        settings.Remove(field);
                }
                else if (Eq(field, "Models") ||
                         Eq(field, "StandingInstructions"))
                {
                    var dict = NormalizeStringDict(token);
                    if (dict != null) settings[field] = dict;
                    else settings.Remove(field);
                }
                else if (Eq(field, "SavedModels"))
                {
                    var dict = NormalizeStringListDict(token);
                    if (dict != null) settings[field] = dict;
                    else settings.Remove(field);
                }
                else if (Eq(field, "CustomProvider") ||
                         Eq(field, "AgentRouter"))
                {
                    var config = NormalizeEndpointConfig(token);
                    if (config != null) settings[field] = config;
                    else settings.Remove(field);
                }
                else
                {
                    int fallback, min, max, value;
                    if (CapShape(field, out fallback,
                            out min, out max) &&
                        token.Type != JTokenType.Integer)
                    {
                        if (TryInt(token, out value))
                            settings[field] = value;
                        else settings.Remove(field);
                    }
                }
            }
        }

        private static bool IsStringField(string field)
        {
            return Eq(field, "UiLanguage") ||
                   Eq(field, "SelectedProviderId") ||
                   Eq(field, "PendingProviderId") ||
                   Eq(field, "PendingModel") ||
                   Eq(field, "PreferredLocalProviderId") ||
                   Eq(field, "BusinessLocale") ||
                   Eq(field, "CloudflareAccountId") ||
                   Eq(field, "TaskPaneDock");
        }

        // Dictionary in {value:{...}}/[ {...} ] form, values
        // in {value:"x"}/["x"] form: the same map. Values
        // still structural after unwrapping are dropped,
        // never left to crash the whole settings load.
        // Container unwrap only for a sole {value:{...}} /
        // [ {...} ] wrapper: a Models map may legitimately
        // carry a provider literally named "value".
        private static JObject UnwrapContainerObject(JToken token)
        {
            for (int depth = 0; depth < 4; depth++)
            {
                var array = token as JArray;
                if (array != null && array.Count == 1)
                { token = array[0]; continue; }
                var obj = token as JObject;
                if (obj != null && obj.Count == 1 &&
                    obj["value"] is JObject)
                { token = obj["value"]; continue; }
                return obj;
            }
            return token as JObject;
        }

        // Dictionary entries in every serialisation: the
        // map itself, {value:{...}}/[ {...} ] wrappers,
        // and array forms -- [{key,value}], entry objects
        // [{ollama:"x"}], pairs [["ollama","x"]] -- are
        // the same map. Array forms left verbatim crashed
        // ToObject<OmnixSettings> and reset Ask/LocalOnly
        // with the whole file. Null = not a dictionary
        // shape at all (caller drops the field).
        private static List<KeyValuePair<string, JToken>>
            DictEntries(JToken token)
        {
            var entries =
                new List<KeyValuePair<string, JToken>>();
            var array = token as JArray;
            if (array != null)
            {
                // A one-item array wrapping the map (or a
                // {value:{...}} map) is the wrapper form,
                // not a one-entry list -- unless the item
                // is itself a key/value entry or a pair.
                if (array.Count == 1 &&
                    UnwrapContainerObject(token) != null &&
                    !(array[0] is JArray) &&
                    !IsKeyValueEntry(array[0] as JObject))
                    return DictEntries(array[0]);
                foreach (JToken item in array)
                {
                    var pair = item as JArray;
                    if (pair != null && pair.Count == 2)
                    {
                        JToken key = UnwrapStructural(pair[0]);
                        if (key != null &&
                            key.Type == JTokenType.String)
                            entries.Add(
                                new KeyValuePair<string, JToken>(
                                    (string)key, pair[1]));
                        continue;
                    }
                    var entry = UnwrapContainerObject(item);
                    if (entry == null) continue;
                    if (IsKeyValueEntry(entry))
                    {
                        JToken key = UnwrapStructural(
                            entry["key"] ?? entry["name"]);
                        if (key != null &&
                            key.Type == JTokenType.String)
                            entries.Add(
                                new KeyValuePair<string, JToken>(
                                    (string)key, entry["value"]));
                        continue;
                    }
                    foreach (var property in entry.Properties())
                        entries.Add(
                            new KeyValuePair<string, JToken>(
                                property.Name, property.Value));
                }
                return entries;
            }
            var obj = UnwrapContainerObject(token);
            if (obj == null) return null;
            foreach (var property in obj.Properties())
                entries.Add(new KeyValuePair<string, JToken>(
                    property.Name, property.Value));
            return entries;
        }

        private static bool IsKeyValueEntry(JObject entry)
        {
            return entry != null && entry["value"] != null &&
                   (entry["key"] != null ||
                    entry["name"] != null) &&
                   entry.Count <= 3;
        }

        private static JObject NormalizeStringDict(JToken token)
        {
            var entries = DictEntries(token);
            if (entries == null) return null;
            var result = new JObject();
            foreach (var entry in entries)
            {
                JToken value = UnwrapStructural(entry.Value);
                if (value != null &&
                    value.Type == JTokenType.String)
                    result[entry.Key] = (string)value;
                else if (value != null &&
                         value.Type == JTokenType.Null)
                    result[entry.Key] = JValue.CreateNull();
            }
            return result;
        }

        private static JObject NormalizeStringListDict(JToken token)
        {
            // Legacy top-level bare string / array of
            // strings (no provider key): DictEntries read
            // it as zero dictionary entries and silently
            // emptied the merged keep-list. Preserve the
            // models under the empty key -- no provider
            // is invented, the DTO still deserializes,
            // and ClampLimits drops the unkeyed entry
            // only after the merge has kept both sides.
            // A dict-entry array ([{key,value}]) is not a
            // bare list: its items carry a key, a bare
            // item is a string or sole {value:string}.
            JToken bare = token;
            var bareObj = token as JObject;
            if (bareObj != null && bareObj.Count == 1 &&
                bareObj["value"] is JArray)
                bare = bareObj["value"];
            var bareArray = bare as JArray;
            Func<JToken, bool> isBareItem = item =>
            {
                var itemObj = item as JObject;
                if (itemObj != null &&
                    (itemObj["key"] != null ||
                     itemObj["name"] != null))
                    return false;
                JToken unwrapped = UnwrapStructural(item);
                return unwrapped != null &&
                    unwrapped.Type == JTokenType.String;
            };
            // Array form only: a bare string is the
            // unparseable shape Normalize drops (a merged
            // legacy list always arrives as an array).
            if (bareArray != null && bareArray.Count > 0 &&
                bareArray.All(isBareItem))
            {
                var kept = new JArray();
                foreach (JToken item in bareArray)
                    kept.Add((string)UnwrapStructural(item));
                return new JObject { { "", kept } };
            }
            var entries = DictEntries(token);
            if (entries == null) return null;
            var result = new JObject();
            foreach (var entry in entries)
            {
                JToken value = UnwrapStructural(entry.Value);
                var list = new JArray();
                var array = value as JArray;
                if (array != null)
                {
                    foreach (JToken itemToken in array)
                    {
                        JToken item = UnwrapStructural(itemToken);
                        if (item != null &&
                            item.Type == JTokenType.String)
                            list.Add((string)item);
                    }
                }
                else if (value != null &&
                         value.Type == JTokenType.String)
                    list.Add((string)value);
                result[entry.Key] = list;
            }
            return result;
        }

        // Endpoint config in {value:{...}} form with wrapped
        // string fields; SupportsVision {value:false} must
        // stay false (never send images), and an unparseable
        // structural SupportsVision fails closed to false
        // instead of crashing the load into defaults.
        private static JObject NormalizeEndpointConfig(JToken token)
        {
            // Single-entry array / {value:{...}} forms,
            // sole or beside an id marker
            // ([{value:{BaseUrl...},id:"x"}],
            // {value:[{BaseUrl...}],id:"y"}): sole-only
            // unwrapping dropped the whole endpoint (or
            // its SupportsVision=false guard) although
            // the config was right there. An object
            // carrying real endpoint fields beside a
            // value field is genuine and stays.
            for (int depth = 0; depth < 4; depth++)
            {
                var array = token as JArray;
                if (array != null && array.Count == 1)
                { token = array[0]; continue; }
                var wrapped = token as JObject;
                if (wrapped == null) break;
                bool hasEndpointField =
                    Get(wrapped, "BaseUrl") != null ||
                    Get(wrapped, "Model") != null ||
                    Get(wrapped, "ApiType") != null ||
                    Get(wrapped, "SupportsVision") != null;
                if (!hasEndpointField &&
                    (wrapped["value"] is JObject ||
                     wrapped["value"] is JArray))
                { token = wrapped["value"]; continue; }
                break;
            }
            var obj = UnwrapContainerObject(token);
            if (obj == null) return null;
            var result = new JObject();
            foreach (var property in obj.Properties())
            {
                string field = property.Name;
                JToken value = property.Value;
                if (value == null ||
                    value.Type == JTokenType.Null)
                { result[field] = JValue.CreateNull(); continue; }
                if (Eq(field, "SupportsVision"))
                {
                    bool flag;
                    if (TryBool(value, out flag))
                        result[field] = flag;
                    else if (value is JObject || value is JArray)
                        result[field] = false;
                    continue;
                }
                if (Eq(field, "ApiType") || Eq(field, "Name") ||
                    Eq(field, "BaseUrl") || Eq(field, "Model"))
                {
                    JToken unwrapped = UnwrapStructural(value);
                    if (unwrapped != null &&
                        unwrapped.Type == JTokenType.String)
                        result[field] = (string)unwrapped;
                    continue;
                }
                result[field] = value.DeepClone();
            }
            return result;
        }

        private static string PairPart(JToken token)
        {
            // Structural pending pair part ({value:"groq"})
            // is the same selection; reading it null made
            // the atomic-pair splice check misfire.
            token = UnwrapStructural(token);
            if (token == null || token.Type != JTokenType.String)
                return null;
            string value = (string)token;
            return string.IsNullOrEmpty(value) ? null : value;
        }

        private static JToken PairToken(string value)
        {
            return value == null ? (JToken)JValue.CreateNull()
                                 : new JValue(value);
        }

        private static bool IsNullOrAbsent(JToken token)
        {
            return token == null || token.Type == JTokenType.Null ||
                   (token.Type == JTokenType.String &&
                    string.IsNullOrEmpty((string)token));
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
            // Safety/cap fields are scalars: a structural
            // form on BOTH sides ({value:"CloudAllowed"}
            // vs {value:"LocalOnly"}) is one scalar race,
            // not two objects to merge per key -- per-key
            // merge read only the inner "value" key
            // local-wins and loosened LocalOnly/No/
            // confirm/monitor opt-out (mixed wrapper keys
            // spliced {value:...,name:...} the same way).
            if (fieldName != null &&
                IsRestrictiveField(fieldName))
            {
                int restrictive;
                if (TryMostRestrictive(fieldName, current,
                        remote, out restrictive))
                {
                    if (Eq(fieldName, "MonitorFullChatText") ||
                        Eq(fieldName, "PreferLocalWhenAvailable") ||
                        Eq(fieldName, "ConfirmEveryWrite") ||
                        Eq(fieldName, "SupportsVision"))
                        return new JValue(restrictive != 0);
                    return new JValue(restrictive);
                }
                // Unparseable both sides: fall through;
                // Normalize fails the merged field closed.
            }
            // Both sides objects merge per key even when base
            // was a scalar/array (legacy shape): whole-object
            // local-wins silently dropped the other host's keys.
            // A non-object base contributes no per-key base.
            if (currentObj != null && remoteObj != null)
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

            // Both sides changed a string array (SavedModels keep-list):
            // three-way set merge, ordinal (model ids are case-sensitive).
            // Whole-array local-wins silently dropped the other host's
            // kept models. Keep = both-present + either side's additions
            // relative to base; a removal relative to base is honoured.
            // A legacy bare string is the same one-item list
            // (SavedModels stored as "m1", or one host still on
            // the old shape): whole-array local-wins dropped
            // the other host's kept models. At least one side
            // must be a real array, so two changed scalar
            // strings still merge as scalars below.
            var baseList = StringListOrNull(baseState);
            var currentList = StringListOrNull(current);
            var remoteList = StringListOrNull(remote);
            if (currentList != null && remoteList != null &&
                (baseState == null || baseList != null) &&
                (current is JArray || remote is JArray))
            {
                var baseSet = baseList ?? new List<string>();
                var currentSet = currentList;
                var remoteSet = remoteList;
                var mergedArr = new JArray();
                var added = new HashSet<string>(StringComparer.Ordinal);
                foreach (string value in currentSet)
                    if ((remoteSet.Contains(value) ||
                         !baseSet.Contains(value)) && added.Add(value))
                        mergedArr.Add(value);
                foreach (string value in remoteSet)
                    if (!baseSet.Contains(value) && added.Add(value))
                        mergedArr.Add(value);
                return mergedArr;
            }

            // Both sides changed the same scalar differently.
            if (fieldName != null)
            {
                int restrictive;
                if (TryMostRestrictive(fieldName, current, remote, out restrictive))
                {
                    // Boolean safety fields stay boolean in the merged
                    // JSON (1/0 would deserialize as a corrupt bool),
                    // even when one side stored "true"/1.
                    if (Eq(fieldName, "MonitorFullChatText") ||
                        Eq(fieldName, "PreferLocalWhenAvailable") ||
                        Eq(fieldName, "ConfirmEveryWrite") ||
                        Eq(fieldName, "SupportsVision") ||
                        (current != null && current.Type == JTokenType.Boolean &&
                         remote != null && remote.Type == JTokenType.Boolean))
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
            // A provider name / key value pasted with surrounding
            // whitespace is the same entry: untrimmed, the spaced
            // name read as a different provider (stored key lost,
            // deletion of the real one missed) and a whitespace-
            // only value read as a present key, not a deletion.
            var baseNorm = NormalizeKeys(baseState);
            var currentNorm = NormalizeKeys(current);
            var remoteNorm = NormalizeKeys(remote);
            var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string k in baseNorm.Keys) names.Add(k);
            foreach (string k in currentNorm.Keys) names.Add(k);
            foreach (string k in remoteNorm.Keys) names.Add(k);

            foreach (string name in names)
            {
                // An emptied key is a deletion, not a present
                // value: "" winning resurrected a cleared key and
                // blocked the other host's replacement.
                string b = EmptyToNull(Get(baseNorm, name));
                string c = EmptyToNull(Get(currentNorm, name));
                string r = EmptyToNull(Get(remoteNorm, name));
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

        private static string EmptyToNull(string value)
        {
            return string.IsNullOrEmpty(value) ? null : value;
        }

        public static bool KeysEqual(IDictionary<string, string> a, IDictionary<string, string> b)
        {
            var normA = NormalizeKeys(a);
            var normB = NormalizeKeys(b);
            int countA = 0, countB = 0;
            foreach (var kv in normA) if (kv.Value != null) countA++;
            foreach (var kv in normB) if (kv.Value != null) countB++;
            if (countA != countB) return false;
            foreach (var kv in normA)
                if (kv.Value != null &&
                    Get(normB, kv.Key) != kv.Value) return false;
            return true;
        }

        // Trimmed provider names and key values; a whitespace-
        // only value normalizes to null (deletion). When two
        // spellings collapse to one name, a present value beats
        // an emptied duplicate.
        private static Dictionary<string, string> NormalizeKeys(
            IDictionary<string, string> dict)
        {
            var result = new Dictionary<string, string>(
                StringComparer.OrdinalIgnoreCase);
            if (dict == null) return result;
            foreach (var kv in dict)
            {
                string name = (kv.Key ?? "").Trim();
                if (name.Length == 0) continue;
                string value = string.IsNullOrWhiteSpace(kv.Value)
                    ? null : kv.Value.Trim();
                string existing;
                if (result.TryGetValue(name, out existing) &&
                    existing != null && value == null)
                    continue;
                result[name] = value;
            }
            return result;
        }

        private static bool IsRestrictiveField(string fieldName)
        {
            int fallback, min, max;
            return Eq(fieldName, "Privacy") ||
                   Eq(fieldName, "AgentMode") ||
                   Eq(fieldName, "VisionOverride") ||
                   Eq(fieldName, "MonitorFullChatText") ||
                   Eq(fieldName, "PreferLocalWhenAvailable") ||
                   Eq(fieldName, "ConfirmEveryWrite") ||
                   Eq(fieldName, "SupportsVision") ||
                   CapShape(fieldName, out fallback,
                       out min, out max);
        }

        private static bool TryMostRestrictive(string fieldName, JToken current, JToken remote, out int winner)
        {
            winner = 0;
            // Endpoint SupportsVision: FALSE is restrictive
            // (never send images to this endpoint); a stale
            // host must not loosen it back to true in a
            // both-changed race, structural forms included.
            // Null is unknown, not a vote for true.
            if (Eq(fieldName, "SupportsVision"))
            {
                bool cVision, rVision;
                if (!TryBoolOrDefault(current, true, out cVision) ||
                    !TryBoolOrDefault(remote, true, out rVision))
                    return false;
                winner = (cVision && rVision) ? 1 : 0;
                return true;
            }
            // MonitorFullChatText: FALSE is the restrictive value (the
            // user's opt-out of full-chat recording); null means the
            // default (on). A stale host must never resurrect recording
            // over the other host's opt-out in a both-changed race.
            if (string.Equals(fieldName, "MonitorFullChatText",
                    StringComparison.OrdinalIgnoreCase))
            {
                bool cOn, rOn;
                if (!TryBoolOrDefault(current, true, out cOn) ||
                    !TryBoolOrDefault(remote, true, out rOn)) return false;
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
                // Null is the field default (false), as
                // MonitorFullChatText already parses it; failing
                // to parse it fell back to local-wins and a local
                // null loosened the other host's restrictive true.
                if (!TryBoolOrDefault(current, false, out cBool) ||
                    !TryBoolOrDefault(remote, false, out rBool))
                    return false;
                winner = (cBool || rBool) ? 1 : 0;
                return true;
            }
            int c, r;
            if (!TryIntOrDefault(fieldName, current, out c) ||
                !TryIntOrDefault(fieldName, remote, out r))
            {
                // Hand-edited/legacy files can carry enum names; parse
                // them too, or the merge falls back to local-wins and a
                // stale "CloudAllowed"/"Edit" loosens the other host.
                if (!TryEnumNameOrDefault(fieldName, current, out c) ||
                    !TryEnumNameOrDefault(fieldName, remote, out r))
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
            // less, so it wins a both-changed race. But <=0 is the
            // unset sentinel: ClampLimits maps it to the field
            // DEFAULT, not the minimum, so a raw Math.Min let 0 win
            // and then loosen past both sides (0 vs tightened 500
            // became the 6000 default). Normalize to the effective
            // value (default/min/max as in ClampLimits) first.
            int capFallback, capMin, capMax;
            if (CapShape(fieldName, out capFallback, out capMin, out capMax))
            {
                winner = Math.Min(
                    EffectiveCap(c, capFallback, capMin, capMax),
                    EffectiveCap(r, capFallback, capMin, capMax));
                return true;
            }
            return false;
        }

        // Fallback/min/max mirror OmnixSettings.ClampLimits.
        private static bool CapShape(string fieldName,
            out int fallback, out int min, out int max)
        {
            fallback = 0; min = 0; max = 0;
            if (Eq(fieldName, "ContextMaxChars"))
            { fallback = 6000; min = 500; max = 128 * 1024; return true; }
            if (Eq(fieldName, "ContextMaxTokens"))
            { fallback = 3000; min = 100; max = 128 * 1024; return true; }
            if (Eq(fieldName, "ContextMaxCells"))
            { fallback = 2000; min = 10; max = 50000; return true; }
            if (Eq(fieldName, "HistoryMaxMessages"))
            { fallback = 500; min = 10; max = 10000; return true; }
            if (Eq(fieldName, "HistoryMaxAgeDays"))
            { fallback = 30; min = 1; max = 3650; return true; }
            return false;
        }

        private static int EffectiveCap(int value, int fallback,
            int min, int max)
        {
            if (value <= 0) return fallback;
            if (value < min) return min;
            if (value > max) return max;
            return value;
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

        private static bool TryBoolOrDefault(JToken token, bool fallback,
            out bool value)
        {
            value = fallback;
            token = UnwrapStructural(token);
            if (token == null || token.Type == JTokenType.Null) return true;
            return TryBool(token, out value);
        }

        private static bool TryBool(JToken token, out bool value)
        {
            value = false;
            token = UnwrapStructural(token);
            if (token == null) return false;
            if (token.Type == JTokenType.Boolean)
            {
                value = token.Value<bool>();
                return true;
            }
            // Hand-edited/synced "true"/"false"/1/0 is the same
            // boolean; failing to parse it fell back to
            // local-wins and loosened the restrictive side.
            if (token.Type == JTokenType.String)
            {
                string text = ((string)token ?? "").Trim();
                // yes/no/on/off are the same boolean in a
                // hand-edited/synced file; unparsed they fell
                // back to local-wins and loosened safety fields.
                if (Eq(text, "true") || text == "1" ||
                    Eq(text, "yes") || Eq(text, "on") ||
                    Eq(text, "enabled") ||
                    text == "بله" || text == "فعال" ||
                    text == "درست" ||
                    text == "آری")
                { value = true; return true; }
                if (Eq(text, "false") || text == "0" ||
                    Eq(text, "no") || Eq(text, "off") ||
                    Eq(text, "disabled") ||
                    text == "خیر" || text == "غیرفعال" ||
                    text == "نه")
                { value = false; return true; }
                return false;
            }
            int number;
            if (TryInt(token, out number) &&
                (number == 0 || number == 1))
            {
                value = number == 1;
                return true;
            }
            return false;
        }

        // Null/absent safety value means the field default
        // (Privacy CloudAllowed=1, VisionOverride Auto=0,
        // AgentMode Plan=0, caps the <=0 unset sentinel):
        // failing to parse it fell back to local-wins and a
        // local null loosened the other host's restrictive
        // LocalOnly / No-vision / tightened cap.
        private static bool SafetyDefault(string fieldName,
            out int value)
        {
            value = 0;
            if (Eq(fieldName, "Privacy")) { value = 1; return true; }
            if (Eq(fieldName, "VisionOverride")) { value = 0; return true; }
            // Plan is 0 (Ask is 1): a cleared/null mode is the
            // Plan default, never an Ask lock-in.
            if (Eq(fieldName, "AgentMode")) { value = 0; return true; }
            int fallback, min, max;
            if (CapShape(fieldName, out fallback, out min, out max))
            { value = 0; return true; }
            return false;
        }

        private static bool TryIntOrDefault(string fieldName,
            JToken token, out int value)
        {
            token = UnwrapStructural(token);
            if (token == null || token.Type == JTokenType.Null)
                return SafetyDefault(fieldName, out value);
            return TryInt(token, out value);
        }

        private static bool TryEnumNameOrDefault(string fieldName,
            JToken token, out int value)
        {
            token = UnwrapStructural(token);
            if (token == null || token.Type == JTokenType.Null)
                return SafetyDefault(fieldName, out value);
            return TryEnumName(fieldName, token, out value);
        }

        private static bool TryEnumName(string fieldName, JToken token, out int value)
        {
            value = 0;
            token = UnwrapStructural(token);
            if (token == null) return false;
            if (token.Type == JTokenType.Integer) return TryInt(token, out value);
            // Numeric-string ("2") and integral-float (2.0)
            // enum values are the same choice TryInt already
            // parses in merges; Normalize read them
            // unparseable and fail-closed OVER the user's
            // choice (AskBeforeSending->LocalOnly, Plan->Ask
            // lock-in, Edit->Ask, Vision Yes->No). Fractional
            // forms stay unparseable (fail closed); the
            // caller's 0..2 range check still applies.
            if (token.Type == JTokenType.Float)
                return TryInt(token, out value);
            if (token.Type != JTokenType.String) return false;
            {
                string numeric = ((string)token ?? "").Trim();
                int parsedInt;
                if (int.TryParse(numeric, out parsedInt))
                { value = parsedInt; return true; }
                double parsedDouble;
                if (double.TryParse(numeric,
                        System.Globalization.NumberStyles.Float,
                        System.Globalization.CultureInfo
                            .InvariantCulture,
                        out parsedDouble) &&
                    !double.IsNaN(parsedDouble) &&
                    !double.IsInfinity(parsedDouble) &&
                    parsedDouble == Math.Floor(parsedDouble) &&
                    parsedDouble >= int.MinValue &&
                    parsedDouble <= int.MaxValue &&
                    (numeric.IndexOf('.') >= 0 ||
                     numeric.IndexOf('e') >= 0 ||
                     numeric.IndexOf('E') >= 0))
                { value = (int)parsedDouble; return true; }
            }
            // Spaced/underscored spellings ("Local only",
            // "cloud_allowed") are the same enum name; failing to
            // parse them fell back to local-wins and loosened the
            // other host's restrictive choice.
            // Every whitespace flavour (NBSP/tab/ZWNJ from a
            // synced or hand-edited file) is the same spacing.
            var nameSb = new System.Text.StringBuilder();
            foreach (char ch in ((string)token ?? ""))
                if (!char.IsWhiteSpace(ch) && ch != '_' && ch != '-' &&
                    ch != '\u200C' && ch != '\u200D')
                    nameSb.Append(ch);
            string name = nameSb.ToString();
            if (string.Equals(fieldName, "Privacy", StringComparison.OrdinalIgnoreCase))
            {
                // Synonyms are the same choice: "local"/"offline"
                // unparsed fell back to local-wins and a stale
                // CloudAllowed loosened LocalOnly; "ask" likewise
                // lost AskBeforeSending.
                if (Eq(name, "LocalOnly") || Eq(name, "Local") ||
                    Eq(name, "Offline") || Eq(name, "NoCloud") ||
                    Eq(name, "Private") || Eq(name, "OnDevice") ||
                    Eq(name, "NoInternet") || Eq(name, "DeviceOnly") ||
                    Eq(name, "LocalMode") || Eq(name, "OfflineMode") ||
                    Eq(name, "AirGapped") || Eq(name, "AirGap") ||
                    Eq(name, "NeverSend") || Eq(name, "DoNotSend") ||
                    Eq(name, "NeverUpload") || Eq(name, "NoUpload") ||
                    Eq(name, "DoNotUpload") || Eq(name, "KeepLocal") ||
                    Eq(name, "StayLocal") || Eq(name, "OnDeviceOnly") ||
                    Eq(name, "LocalOnlyMode") ||
                    Eq(name, "LocalFirst") || Eq(name, "PrivacyFirst") ||
                    Eq(name, "NoEgress") || Eq(name, "OfflineOnly") ||
                    Eq(name, "NeverShare") || Eq(name, "DoNotShare") ||
                    Eq(name, "NoNetwork") ||
                    Eq(name, "NeverLeaveDevice") ||
                    Eq(name, "StayOnDevice") ||
                    Eq(name, "CloudDisabled") ||
                    Eq(name, "KeepOnDevice") ||
                    Eq(name, "DeviceLocal") || Eq(name, "NoSync") ||
                    Eq(name, "NeverSync") ||
                    Eq(name, "NoCloudSync") ||
                    Eq(name, "SyncDisabled") ||
                    Eq(name, "CloudOff") ||
                    Eq(name, "StayOffline") ||
                    Eq(name, "CloudSyncOff") ||
                    Eq(name, "SyncOff") ||
                    Eq(name, "InternetOff") ||
                    Eq(name, "NetworkOff") ||
                    Eq(name, "UploadOff") ||
                    Eq(name, "SharingOff") ||
                    Eq(name, "OfflineFirst") ||
                    Eq(name, "CloudBlocked") ||
                    name == "آپلودخاموش" ||
                    name == "بدونهمگامسازی" ||
                    name == "اینترنتخاموش" ||
                    name == "ابرخاموش" ||
                    name == "همگامسازیخاموش" ||
                    name == "همگامسازینکن" ||
                    name == "بدونابر" || name == "رویدستگاه" ||
                    name == "فقطمحلی" || name == "بدوناینترنت" ||
                    Eq(name, "NoTelemetry") ||
                    Eq(name, "TelemetryOff") ||
                    Eq(name, "NoTracking") ||
                    Eq(name, "TrackingOff") ||
                    Eq(name, "DoNotTrack") ||
                    Eq(name, "AnalyticsOff") ||
                    Eq(name, "NoAnalytics") ||
                    Eq(name, "TelemetryDisabled") ||
                    Eq(name, "TrackingDisabled") ||
                    Eq(name, "MetricsOff") ||
                    Eq(name, "NoMetrics") ||
                    Eq(name, "DiagnosticsOff") ||
                    Eq(name, "UsageDataOff") ||
                    Eq(name, "CrashReportsOff") ||
                    Eq(name, "NoCrashReports") ||
                    Eq(name, "UsageTrackingOff") ||
                    Eq(name, "ProductAnalyticsOff") ||
                    Eq(name, "ErrorReportsOff") ||
                    Eq(name, "NoErrorReports") ||
                    Eq(name, "BehaviorTrackingOff") ||
                    Eq(name, "SessionReplayOff") ||
                    Eq(name, "NoSessionReplay") ||
                    Eq(name, "HeatmapsOff") ||
                    Eq(name, "UsageMetricsOff") ||
                    Eq(name, "NoDiagnostics") ||
                    Eq(name, "ProductMetricsOff") ||
                    Eq(name, "FingerprintingOff") ||
                    Eq(name, "NoFingerprinting") ||
                    Eq(name, "AdTrackingOff") ||
                    Eq(name, "LocationTrackingOff") ||
                    Eq(name, "NoLocationTracking") ||
                    Eq(name, "BeaconTrackingOff") ||
                    Eq(name, "GpsTrackingOff") ||
                    Eq(name, "NoGpsTracking") ||
                    Eq(name, "WifiTrackingOff") ||
                    Eq(name, "BluetoothTrackingOff") ||
                    Eq(name, "NoBluetoothTracking") ||
                    Eq(name, "NfcTrackingOff") ||
                    Eq(name, "CellularTrackingOff") ||
                    Eq(name, "NoCellularTracking") ||
                    Eq(name, "MobileTrackingOff") ||
                    Eq(name, "SatelliteTrackingOff") ||
                    Eq(name, "NoSatelliteTracking") ||
                    Eq(name, "RadarTrackingOff") ||
                    Eq(name, "NoRadarTracking") ||
                    Eq(name, "SonarTrackingOff") ||
                    Eq(name, "NoSonarTracking") ||
                    Eq(name, "LidarTrackingOff") ||
                    Eq(name, "NoLidarTracking") ||
                    Eq(name, "InfraredTrackingOff") ||
                    Eq(name, "NoInfraredTracking") ||
                    Eq(name, "ThermalTrackingOff") ||
                    Eq(name, "NoThermalTracking") ||
                    name == "آفلاین")
                { value = 0; return true; }
                if (Eq(name, "CloudAllowed") || Eq(name, "Cloud") ||
                    Eq(name, "Online") || Eq(name, "AllowCloud"))
                { value = 1; return true; }
                if (Eq(name, "AskBeforeSending") || Eq(name, "Ask") ||
                    Eq(name, "AskFirst") || Eq(name, "AskEachTime") ||
                    Eq(name, "PromptBeforeSending") ||
                    Eq(name, "ConfirmFirst") ||
                    Eq(name, "PromptFirst") ||
                    Eq(name, "AskBeforeUpload") ||
                    Eq(name, "AskBeforeCloud") ||
                    Eq(name, "ConfirmBeforeCloud") ||
                    Eq(name, "PromptBeforeUpload") ||
                    Eq(name, "ConfirmBeforeUpload") ||
                    Eq(name, "ConfirmBeforeSending") ||
                    Eq(name, "ApproveBeforeSending") ||
                    Eq(name, "ApprovalRequired") ||
                    Eq(name, "AskMeFirst") ||
                    Eq(name, "ConfirmBeforeSharing") ||
                    Eq(name, "AskBeforeSharing") ||
                    Eq(name, "PromptBeforeSharing") ||
                    Eq(name, "ApproveBeforeSharing") ||
                    Eq(name, "AskBeforeSync") ||
                    Eq(name, "ConfirmBeforeSync") ||
                    Eq(name, "PromptBeforeSync") ||
                    Eq(name, "ApproveBeforeSync") ||
                    Eq(name, "ApproveBeforeUpload") ||
                    Eq(name, "ApproveBeforeCloud") ||
                    Eq(name, "PromptBeforeCloud") ||
                    Eq(name, "ConsentBeforeCloud") ||
                    Eq(name, "PermissionBeforeCloud") ||
                    Eq(name, "ConsentBeforeSync") ||
                    Eq(name, "PermissionBeforeSync") ||
                    Eq(name, "ConsentBeforeUpload") ||
                    Eq(name, "ConsentBeforeSharing") ||
                    Eq(name, "PermissionBeforeSharing") ||
                    Eq(name, "ConsentBeforeSending") ||
                    Eq(name, "PermissionBeforeSending") ||
                    Eq(name, "ConsentBeforeExport") ||
                    Eq(name, "PermissionBeforeExport") ||
                    Eq(name, "ConsentBeforeDownload") ||
                    Eq(name, "PermissionBeforeDownload") ||
                    Eq(name, "ConsentBeforeShare") ||
                    Eq(name, "PermissionBeforeShare") ||
                    Eq(name, "ConsentBeforePublish") ||
                    Eq(name, "PermissionBeforePublish") ||
                    Eq(name, "ConsentBeforeSend") ||
                    Eq(name, "PermissionBeforeSend") ||
                    Eq(name, "ConsentBeforeForward") ||
                    Eq(name, "PermissionBeforeForward") ||
                    Eq(name, "ConsentBeforeRepost") ||
                    Eq(name, "PermissionBeforeRepost") ||
                    Eq(name, "ConsentBeforeQuote") ||
                    Eq(name, "PermissionBeforeQuote") ||
                    Eq(name, "ConsentBeforeShare") ||
                    Eq(name, "PermissionBeforeShare") ||
                    Eq(name, "ConsentBeforePost") ||
                    Eq(name, "PermissionBeforePost") ||
                    Eq(name, "ConsentBeforeBroadcast") ||
                    Eq(name, "PermissionBeforeBroadcast") ||
                    Eq(name, "ConsentBeforeStream") ||
                    Eq(name, "PermissionBeforeStream"))
                { value = 2; return true; }
                return false;
            }
            if (string.Equals(fieldName, "AgentMode", StringComparison.OrdinalIgnoreCase))
            {
                if (Eq(name, "Plan") || Eq(name, "Planning") ||
                    name == "برنامه")
                { value = 0; return true; }
                if (Eq(name, "Ask") || Eq(name, "ReadOnly") ||
                    Eq(name, "ChatOnly") || Eq(name, "Question") ||
                    Eq(name, "ViewOnly") || Eq(name, "NoEdits") ||
                    Eq(name, "ExplainOnly") || Eq(name, "Chat") ||
                    Eq(name, "NoEditing") || Eq(name, "DiscussOnly") ||
                    Eq(name, "AnswerOnly") ||
                    Eq(name, "NeverEdit") || Eq(name, "NoWriting") ||
                    Eq(name, "ReadOnlyMode") ||
                    Eq(name, "NoWrite") || Eq(name, "DoNotWrite") ||
                    Eq(name, "NeverWrite") ||
                    Eq(name, "NoModifications") ||
                    Eq(name, "DoNotEdit") || Eq(name, "NeverModify") ||
                    Eq(name, "NoExecution") ||
                    Eq(name, "ObserveOnly") || Eq(name, "InspectOnly") ||
                    Eq(name, "NeverAlter") || Eq(name, "DoNotRun") ||
                    Eq(name, "HandsOff") || Eq(name, "NoAction") ||
                    Eq(name, "JustLook") || Eq(name, "NoTools") ||
                    Eq(name, "JustChat") ||
                    Eq(name, "QuestionsOnly") ||
                    Eq(name, "DoNothing") ||
                    Eq(name, "TalkOnly") ||
                    Eq(name, "NoOperations") ||
                    Eq(name, "OnlyAnswer") ||
                    Eq(name, "JustRespond") ||
                    Eq(name, "RespondOnly") ||
                    Eq(name, "NoInterference") ||
                    Eq(name, "JustTalk") ||
                    Eq(name, "OnlyTalk") ||
                    Eq(name, "AdviseOnly") ||
                    Eq(name, "GuidanceOnly") ||
                    Eq(name, "OnlyReply") ||
                    name == "فقطصحبتکن" ||
                    name == "دستنزن" || name == "اجرانکن" ||
                    name == "دستنزنید" ||
                    name == "پرسش" ||
                    Eq(name, "ReplyOnly") ||
                    Eq(name, "NoMeddling") ||
                    Eq(name, "NoIntervention") ||
                    Eq(name, "ConsultOnly") ||
                    Eq(name, "SuggestOnly") ||
                    Eq(name, "RecommendOnly") ||
                    Eq(name, "DescribeOnly") ||
                    Eq(name, "SummarizeOnly") ||
                    Eq(name, "TranslateOnly") ||
                    Eq(name, "ClarifyOnly") ||
                    Eq(name, "DefineOnly") ||
                    Eq(name, "TeachOnly") ||
                    Eq(name, "InterpretOnly") ||
                    Eq(name, "ParaphraseOnly") ||
                    Eq(name, "MentorOnly") ||
                    Eq(name, "IllustrateOnly") ||
                    Eq(name, "DemonstrateOnly") ||
                    Eq(name, "CoachOnly") ||
                    Eq(name, "GuideOnly") ||
                    Eq(name, "CounselOnly") ||
                    Eq(name, "InstructOnly") ||
                    Eq(name, "LectureOnly") ||
                    Eq(name, "BriefOnly") ||
                    Eq(name, "RecapOnly") ||
                    Eq(name, "OutlineOnly") ||
                    Eq(name, "PitchOnly") ||
                    Eq(name, "ReportOnly") ||
                    Eq(name, "AnnounceOnly") ||
                    Eq(name, "ForecastOnly") ||
                    Eq(name, "CritiqueOnly") ||
                    Eq(name, "AssessOnly") ||
                    Eq(name, "EvaluateOnly") ||
                    Eq(name, "AppraiseOnly") ||
                    Eq(name, "AuditOnly") ||
                    Eq(name, "ReviewOnly") ||
                    Eq(name, "VerifyOnly") ||
                    Eq(name, "InspectOnly") ||
                    Eq(name, "ValidateOnly") ||
                    Eq(name, "ConfirmOnly") ||
                    Eq(name, "AttestOnly") ||
                    Eq(name, "CertifyOnly") ||
                    Eq(name, "ExamineOnly") ||
                    Eq(name, "ScrutinizeOnly") ||
                    Eq(name, "PeruseOnly") ||
                    Eq(name, "ProbeOnly") ||
                    Eq(name, "SurveyOnly") ||
                    Eq(name, "ScanOnly") ||
                    Eq(name, "ExploreOnly") ||
                    Eq(name, "ResearchOnly") ||
                    Eq(name, "BrowseOnly") ||
                    Eq(name, "SearchOnly") ||
                    Eq(name, "InquireOnly") ||
                    Eq(name, "QueryOnly") ||
                    Eq(name, "QA"))
                { value = 1; return true; }
                if (Eq(name, "Edit") || Eq(name, "FullAccess") ||
                    name == "دسترسیکامل" ||
                    Eq(name, "Full"))
                { value = 2; return true; }
                return false;
            }
            if (string.Equals(fieldName, "VisionOverride", StringComparison.OrdinalIgnoreCase))
            {
                // never/always/automatic are the same override:
                // "never" unparsed loosened back to Yes/Auto and
                // a screenshot could be sent against the choice.
                if (Eq(name, "Auto") || Eq(name, "Automatic"))
                { value = 0; return true; }
                if (Eq(name, "Yes") || Eq(name, "Always") ||
                    Eq(name, "On") ||
                    Eq(name, "Send"))
                { value = 1; return true; }
                if (Eq(name, "No") || Eq(name, "Never") ||
                    Eq(name, "Off") || Eq(name, "Disabled") ||
                    Eq(name, "Blocked") || Eq(name, "Block") ||
                    Eq(name, "Forbidden") ||
                    Eq(name, "Prohibited") ||
                    Eq(name, "Deny") || Eq(name, "Disallow") ||
                    Eq(name, "NotAllowed") || Eq(name, "DoNotSend") ||
                    Eq(name, "NeverUpload") || Eq(name, "NoUpload") ||
                    Eq(name, "OptOut") || Eq(name, "OptedOut") ||
                    Eq(name, "NeverShare") || Eq(name, "DoNotShare") ||
                    Eq(name, "LocalOnly") || Eq(name, "NoEgress") ||
                    Eq(name, "NeverSend") ||
                    Eq(name, "NoScreenshots") ||
                    Eq(name, "VisionOff") ||
                    Eq(name, "ImagesOff") || Eq(name, "NoImages") ||
                    Eq(name, "ScreenshotsOff") ||
                    Eq(name, "CameraOff") || Eq(name, "NoCamera") ||
                    Eq(name, "ScreenOff") ||
                    Eq(name, "NoScreenCapture") ||
                    Eq(name, "CaptureOff") ||
                    Eq(name, "NoCapture") ||
                    Eq(name, "ScreenshotBlocked") ||
                    Eq(name, "ScreenCaptureOff") ||
                    name == "تصویرممنوع" ||
                    name == "تصویرنفرستید" ||
                    name == "عکسنفرستید" ||
                    name == "صفحهنفرست" ||
                    name == "اسکرینشاتنفرست" ||
                    name == "عکسنفرست" ||
                    Eq(name, "ScreenshotOff") ||
                    Eq(name, "NoScreenshot") ||
                    Eq(name, "CaptureBlocked") ||
                    Eq(name, "ImageBlocked") ||
                    Eq(name, "ImagesBlocked") ||
                    Eq(name, "ScreenshotDenied") ||
                    Eq(name, "PhotoBlocked") ||
                    Eq(name, "PhotosBlocked") ||
                    Eq(name, "CameraBlocked") ||
                    Eq(name, "ScreenBlocked") ||
                    Eq(name, "PictureBlocked") ||
                    Eq(name, "PicturesBlocked") ||
                    Eq(name, "WebcamBlocked") ||
                    Eq(name, "DisplayBlocked") ||
                    Eq(name, "SnapshotBlocked") ||
                    Eq(name, "MonitorBlocked") ||
                    Eq(name, "ThumbnailBlocked") ||
                    Eq(name, "PreviewBlocked") ||
                    Eq(name, "ViewportBlocked") ||
                    Eq(name, "CanvasBlocked") ||
                    Eq(name, "FrameBlocked") ||
                    Eq(name, "WindowBlocked") ||
                    Eq(name, "PanelBlocked") ||
                    Eq(name, "TabBlocked") ||
                    Eq(name, "DialogBlocked") ||
                    Eq(name, "PopupBlocked") ||
                    Eq(name, "ModalBlocked") ||
                    Eq(name, "OverlayBlocked") ||
                    Eq(name, "BannerBlocked") ||
                    Eq(name, "ToastBlocked") ||
                    Eq(name, "DrawerBlocked") ||
                    Eq(name, "SheetBlocked") ||
                    Eq(name, "SnackbarBlocked") ||
                    Eq(name, "RibbonBlocked") ||
                    Eq(name, "MenubarBlocked") ||
                    Eq(name, "ToolbarBlocked") ||
                    Eq(name, "SidebarBlocked") ||
                    Eq(name, "StatusbarBlocked") ||
                    Eq(name, "TaskbarBlocked") ||
                    Eq(name, "DockBlocked") ||
                    Eq(name, "ImageOff") ||
                    name == "تصویرنفرست")
                { value = 2; return true; }
                return false;
            }
            if (string.Equals(fieldName, "Theme", StringComparison.OrdinalIgnoreCase))
            {
                if (Eq(name, "System") || Eq(name, "Auto") ||
                    Eq(name, "Automatic"))
                { value = 0; return true; }
                if (Eq(name, "Light") || Eq(name, "Day"))
                { value = 1; return true; }
                if (Eq(name, "Dark") || Eq(name, "Night"))
                { value = 2; return true; }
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
            token = UnwrapStructural(token);
            if (token == null) return false;
            // An integral float (hand-edited "Privacy":0.0) is the
            // same enum value; failing to parse it fell back to
            // local-wins and loosened the other host.
            if (token.Type == JTokenType.Float)
            {
                try
                {
                    double d = (double)token;
                    if (double.IsNaN(d) || double.IsInfinity(d) ||
                        d != Math.Floor(d) ||
                        d < int.MinValue || d > int.MaxValue)
                        return false;
                    value = (int)d;
                    return true;
                }
                catch { return false; }
            }
            if (token.Type == JTokenType.String)
            {
                // Numeric-string enum ("Privacy":"0") is the
                // same value; unparsed it loosened LocalOnly.
                int parsed;
                if (int.TryParse(((string)token ?? "").Trim(),
                        out parsed))
                {
                    value = parsed;
                    return true;
                }
                return false;
            }
            if (token.Type != JTokenType.Integer) return false;
            // Hand-edited huge integers overflow Value<int> and crashed
            // the whole settings save; clamp instead of throwing.
            try
            {
                long raw = token.Value<long>();
                value = raw < int.MinValue ? int.MinValue
                    : raw > int.MaxValue ? int.MaxValue : (int)raw;
            }
            catch { value = int.MaxValue; }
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
            if (dict.TryGetValue(name, out value)) return value;
            // JSON-deserialized dictionaries are case-sensitive: a key
            // stored as "Gemini" must still be found when the merge set
            // carries "gemini", or the stored API key reads as deleted.
            foreach (var kv in dict)
                if (string.Equals(kv.Key, name,
                        StringComparison.OrdinalIgnoreCase))
                    return kv.Value;
            return null;
        }

        private static bool IsStringArray(JArray array)
        {
            if (array == null) return true;
            foreach (JToken item in array)
                if (item == null || item.Type != JTokenType.String)
                    return false;
            return true;
        }

        private static List<string> StringSet(JArray array)
        {
            var list = new List<string>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            if (array != null)
                foreach (JToken item in array)
                {
                    string value = (string)item;
                    if (value != null && seen.Add(value)) list.Add(value);
                }
            return list;
        }

        // String list in array or legacy bare-string form;
        // null when the token is neither (or holds non-strings).
        private static List<string> StringListOrNull(JToken token)
        {
            if (token == null) return null;
            if (token.Type == JTokenType.String)
            {
                string value = (string)token;
                return string.IsNullOrEmpty(value)
                    ? new List<string>()
                    : new List<string> { value };
            }
            var array = token as JArray;
            if (array == null || !IsStringArray(array)) return null;
            return StringSet(array);
        }

        // JToken.DeepEquals calls 1 and 1.0 different: a hand-
        // edited/reserialised file writes the same number as a
        // float, so an untouched local value beat the other
        // host's real change and a remote deletion was missed.
        // Numeric equality is by value; every other type keeps
        // DeepEquals semantics (1 != "1", 1 != true).
        private static bool DeepEqual(JToken a, JToken b)
        {
            if (a == null || b == null) return a == b;
            bool aNum = a.Type == JTokenType.Integer ||
                        a.Type == JTokenType.Float;
            bool bNum = b.Type == JTokenType.Integer ||
                        b.Type == JTokenType.Float;
            if (aNum || bNum)
            {
                if (!aNum || !bNum) return false;
                decimal da, db;
                var style = System.Globalization.NumberStyles.Float;
                var inv = System.Globalization.CultureInfo
                    .InvariantCulture;
                if (decimal.TryParse(a.ToString(), style, inv,
                        out da) &&
                    decimal.TryParse(b.ToString(), style, inv,
                        out db))
                    return da == db;
                try { return (double)a == (double)b; }
                catch { return false; }
            }
            var aObj = a as JObject;
            var bObj = b as JObject;
            if (aObj != null || bObj != null)
            {
                if (aObj == null || bObj == null ||
                    aObj.Count != bObj.Count) return false;
                foreach (JProperty prop in aObj.Properties())
                {
                    JProperty other = null;
                    foreach (JProperty candidate in bObj.Properties())
                        if (string.Equals(candidate.Name, prop.Name,
                                StringComparison.Ordinal))
                        { other = candidate; break; }
                    if (other == null ||
                        !DeepEqual(prop.Value, other.Value))
                        return false;
                }
                return true;
            }
            var aArr = a as JArray;
            var bArr = b as JArray;
            if (aArr != null || bArr != null)
            {
                if (aArr == null || bArr == null ||
                    aArr.Count != bArr.Count) return false;
                for (int i = 0; i < aArr.Count; i++)
                    if (!DeepEqual(aArr[i], bArr[i])) return false;
                return true;
            }
            return JToken.DeepEquals(a, b);
        }

        private static JToken Clone(JToken token)
        {
            return token == null ? null : token.DeepClone();
        }
    }
}
