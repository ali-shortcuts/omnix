using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;

namespace OMNIX.Core.Tools
{
    public enum DuplicateCallDecision
    {
        Allow,
        /// <summary>Do not execute; tell the model to change approach.</summary>
        WarnBlock,
        /// <summary>Model repeated after the warning: end the request.</summary>
        Trip
    }

    /// <summary>
    /// Duplicate-call circuit breaker for the agent loop. The gateway
    /// already bounds rounds (24 x 3 segments), wall time (10 min) and
    /// repair turns, but a weak model could still burn all of them
    /// repeating the identical tool call — or worse, re-apply an identical
    /// write (duplicate sheets/rows). Proven agent frameworks pair a turn
    /// cap with repeat detection (hash name+canonical args, warn once,
    /// then stop); this is that second half, tuned for Office writes:
    ///  - identical write/build call right after it was executed: blocked
    ///    on the 2nd attempt (duplicate-deliverable risk);
    ///  - identical read/other call: blocked on the 3rd consecutive attempt;
    ///  - alternating A-B-A-B-A-B cycle: blocked at the 6th call;
    ///  - repeating again after a warning trips the breaker (request ends
    ///    with applied work retained, never silently re-applied);
    ///  - verify_execution_plan is exempt: its args are always {} while
    ///    the plan state it reports changes between calls;
    ///  - a different call in between resets the consecutive count, and
    ///    verified plan progress resets everything (real progress is not
    ///    a loop).
    /// Pure logic, per-request instance, unit-tested without Office.
    /// </summary>
    public sealed class DuplicateCallBreaker
    {
        private readonly List<string> _recent = new List<string>();
        private string _lastFingerprint;
        private int _consecutive;
        private bool _warned;
        private string _warnedFingerprint;
        private string _warnedAlternate; // second half of a warned A-B cycle
        private int _lastProgress;

        public int Trips { get; private set; }

        public void Reset()
        {
            _recent.Clear();
            _lastFingerprint = null;
            _consecutive = 0;
            _warned = false;
            _warnedFingerprint = null;
            _warnedAlternate = null;
            _lastProgress = 0;
            Trips = 0;
        }

        /// <summary>Canonical fingerprint: tool name + key-sorted args JSON.</summary>
        public static string Fingerprint(string toolName, string argumentsJson)
        {
            string args = (argumentsJson ?? "").Trim();
            try
            {
                var parsed = JToken.Parse(args.Length == 0 ? "{}" : args);
                args = Canonical(parsed);
            }
            catch { /* malformed args: raw text is the fingerprint */ }
            return (toolName ?? "").Trim().ToLowerInvariant() + "\n" + args;
        }

        private static string Canonical(JToken token)
        {
            var obj = token as JObject;
            if (obj != null)
                return "{" + string.Join(",", obj.Properties()
                    .OrderBy(p => p.Name, StringComparer.Ordinal)
                    .Select(p => "\"" + p.Name + "\":" + Canonical(p.Value))
                    .ToArray()) + "}";
            var arr = token as JArray;
            if (arr != null)
                return "[" + string.Join(",",
                    arr.Select(Canonical).ToArray()) + "]";
            return token.ToString(Newtonsoft.Json.Formatting.None);
        }

        /// <summary>
        /// Call before executing a tool call. verifiedProgress is the
        /// execution plan's verified-step count (0 when no plan): growth
        /// since the last call resets the breaker.
        /// </summary>
        public DuplicateCallDecision Check(string toolName, string argumentsJson,
            bool isWrite, int verifiedProgress = 0)
        {
            if (verifiedProgress > _lastProgress)
            {
                _lastProgress = verifiedProgress;
                _recent.Clear();
                _lastFingerprint = null;
                _consecutive = 0;
                _warned = false;
                _warnedFingerprint = null;
                _warnedAlternate = null;
            }
            string name = (toolName ?? "").Trim().ToLowerInvariant();
            if (name == ToolNames.VerifyExecutionPlan) return DuplicateCallDecision.Allow;

            string fingerprint = Fingerprint(toolName, argumentsJson);
            if (_warned && (fingerprint == _warnedFingerprint ||
                            fingerprint == _warnedAlternate))
            {
                Trips++;
                return DuplicateCallDecision.Trip;
            }

            _consecutive = fingerprint == _lastFingerprint ? _consecutive + 1 : 1;
            _lastFingerprint = fingerprint;
            _recent.Add(fingerprint);
            if (_recent.Count > 6) _recent.RemoveAt(0);

            int limit = isWrite || name == ToolNames.LoadSkill ? 2 : 3;
            bool cycle = _recent.Count == 6 &&
                         _recent[0] == _recent[2] && _recent[2] == _recent[4] &&
                         _recent[1] == _recent[3] && _recent[3] == _recent[5] &&
                         _recent[0] != _recent[1];
            if (_consecutive >= limit || cycle)
            {
                _warned = true;
                _warnedFingerprint = fingerprint;
                _warnedAlternate = cycle
                    ? _recent.First(f => f != fingerprint) : null;
                // The blocked attempt must not count as executed: the next
                // identical call trips, a different call clears the warning
                // via NoteDifferentCall below (gateway repair turn).
                return DuplicateCallDecision.WarnBlock;
            }
            return DuplicateCallDecision.Allow;
        }

        /// <summary>
        /// Gateway calls this when the model, after a warning, issues a
        /// different call: the warning clears so one later legitimate
        /// repeat is warned again instead of tripping instantly.
        /// </summary>
        public void NoteExecuted(string toolName, string argumentsJson)
        {
            if (!_warned) return;
            string fingerprint = Fingerprint(toolName, argumentsJson);
            if (fingerprint != _warnedFingerprint && fingerprint != _warnedAlternate)
            {
                _warned = false;
                _warnedFingerprint = null;
                _warnedAlternate = null;
                _consecutive = 0;
                _lastFingerprint = null;
                _recent.Clear();
            }
        }

        public static string WarningText(string toolName)
        {
            return "OMNIX DUPLICATE-CALL CIRCUIT BREAKER: you just repeated the " +
                   "identical " + toolName + " call with identical arguments. " +
                   "It was NOT executed again (re-applying it would duplicate " +
                   "work). Use the previous tool result, change the arguments, " +
                   "call a different tool, or give the final answer. Repeating " +
                   "the identical call again ends this request.";
        }

        public static string TripText(string toolName, int successfulWrites, int failedWrites)
        {
            return "OMNIX stopped this request: the model repeated the identical " +
                   toolName + " call after a duplicate-call warning, so the " +
                   "circuit breaker tripped instead of looping or duplicating " +
                   "work. " + successfulWrites + " write(s) succeeded and " +
                   failedWrites + " failed before the stop; applied changes " +
                   "remain in the document — inspect them before retrying.";
        }
    }
}
