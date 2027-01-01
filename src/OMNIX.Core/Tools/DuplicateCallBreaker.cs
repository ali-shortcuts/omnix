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
        /// <summary>
        /// The model repeated after the warning but no write has succeeded
        /// yet: do not execute the repeat, do not end the request either.
        /// Give one guided recovery turn (changed approach) instead; a
        /// further identical repeat trips.
        /// </summary>
        Recover,
        /// <summary>Model kept repeating after warning/recovery: end the request.</summary>
        Trip
    }

    /// <summary>
    /// What actually happened to a call the breaker allowed. Only executed
    /// calls count toward duplicate limits: a call that never started
    /// (skill-gate / plan / Ask-mode / preview / approval block) applied
    /// nothing, so the identical retry the rejection itself asks for must
    /// stay legal. Counting attempts instead of outcomes was the bug
    /// behind a real Excel request tripping with 0 writes succeeded and
    /// 0 failed: the first attempt never ran, the legitimate identical
    /// retry was warn-blocked, the weak model repeated it, and the
    /// request ended having written nothing.
    /// </summary>
    public enum ToolCallOutcome
    {
        /// <summary>Ran and succeeded.</summary>
        ExecutedSuccess,
        /// <summary>Ran and failed (may have partially applied).</summary>
        ExecutedFailure,
        /// <summary>Ran, failed verification/completion, but writes
        /// DID land (AppliedWrites/VerifiedWrites &gt; 0): an identical
        /// retry would re-apply them (duplicate slide/rows/sheets),
        /// so it gets successful-write protection, not the transient
        /// failure retry.</summary>
        ExecutedAppliedFailure,
        /// <summary>Never started: validation/skill/plan/mode/preview block.</summary>
        NotStarted,
        /// <summary>User cancelled at confirmation: terminal, never re-ask identically.</summary>
        CancelledByUser
    }

    /// <summary>
    /// Duplicate-call circuit breaker for the agent loop. The gateway
    /// already bounds rounds (24 x 3 segments), wall time (10 min) and
    /// repair turns, but a weak model could still burn all of them
    /// repeating the identical tool call — or worse, re-apply an identical
    /// write (duplicate sheets/rows). Proven agent frameworks pair a turn
    /// cap with repeat detection (hash name+canonical args, warn once,
    /// then stop); this is that second half, tuned for Office writes and
    /// for outcomes, not attempts:
    ///  - Check() never records the attempt. The gateway reports the
    ///    outcome via NoteOutcome; only executed calls count. A
    ///    not-started attempt (WriteNotStarted) leaves the identical
    ///    retry legal; only the 3rd consecutive identical not-started
    ///    attempt is warn-blocked, so a model ignoring a rejection still
    ///    cannot loop on it forever;
    ///  - an identical repeat of the most recent successful write is
    ///    warn-blocked even after intervening reads/load_skill (they do
    ///    not change the document); a different successful write or
    ///    verified plan progress clears that protection;
    ///  - an executed write that failed may be retried identically once
    ///    (transient failure); a second identical failure warn-blocks
    ///    the next identical attempt;
    ///  - reads and load_skill are idempotent, so they are not treated
    ///    like writes: 3 consecutive identical executed reads/loads are
    ///    allowed, the 4th is warn-blocked. A different executed (or
    ///    not-started) call in between resets the streak, so the normal
    ///    load_skill -> build -> load_skill -> build sequence never trips;
    ///  - a duplicate inside one batch (second identical Check before
    ///    the first call's outcome is reported) is warn-blocked;
    ///  - alternating A-B-A-B-A-B executed cycle: warn-blocked at the
    ///    6th call;
    ///  - repeating after a warning recovers instead of tripping while
    ///    0 writes have succeeded (one guided changed-approach turn per
    ///    warning, at most 2 per request): nothing was applied, so
    ///    ending the request only punishes a weak model. Repeating the
    ///    identical call again after recovery, or repeating after a
    ///    warning once a write has succeeded, trips the breaker (request
    ///    ends with applied work retained, never silently re-applied);
    ///  - verify_execution_plan is exempt: its args are always {} while
    ///    the plan state it reports changes between calls;
    ///  - verified plan progress resets the loop state (real progress is
    ///    not a loop).
    /// Pure logic, per-request instance, unit-tested without Office.
    /// Warning/recovery/trip texts are fa/en selected (never mixed),
    /// following the ModelCapabilityEvidence.Explain precedent for
    /// gateway chat text; each names the concrete next step.
    /// </summary>
    public sealed class DuplicateCallBreaker
    {
        // Consecutive identical executed reads/load_skill allowed before
        // the next identical attempt is warn-blocked.
        private const int ReadStreakLimit = 3;
        // Consecutive identical not-started attempts allowed before the
        // next identical attempt is warn-blocked (the rejection's own
        // "retry once" stays legal, ignoring it forever does not).
        private const int NotStartedStreakLimit = 2;
        // Consecutive identical executed write failures allowed (first
        // attempt + one identical retry) before warn-blocking.
        private const int WriteFailureStreakLimit = 2;
        // Guided recoveries per request while 0 writes have succeeded.
        private const int MaxRecoveries = 2;

        private readonly List<string> _recentExecuted = new List<string>();
        private readonly HashSet<string> _pending = new HashSet<string>();
        private readonly Dictionary<string, int> _warnCounts =
            new Dictionary<string, int>();
        private string _lastExecutedFingerprint;
        private int _consecutiveExecuted;
        private string _lastSuccessfulWriteFingerprint;
        private string _notStartedFingerprint;
        private int _consecutiveNotStarted;
        private string _cancelledFingerprint;
        private bool _warned;
        private string _warnedFingerprint;
        private string _warnedAlternate; // second half of a warned A-B cycle
        private bool _recoveredWarning; // recovery already spent on this warning
        private int _successfulWrites;
        private int _lastProgress;

        public int Trips { get; private set; }
        public int Recoveries { get; private set; }

        public void Reset()
        {
            _recentExecuted.Clear();
            _pending.Clear();
            _warnCounts.Clear();
            _lastExecutedFingerprint = null;
            _consecutiveExecuted = 0;
            _lastSuccessfulWriteFingerprint = null;
            _notStartedFingerprint = null;
            _consecutiveNotStarted = 0;
            _cancelledFingerprint = null;
            _warned = false;
            _warnedFingerprint = null;
            _warnedAlternate = null;
            _recoveredWarning = false;
            _successfulWrites = 0;
            _lastProgress = 0;
            Trips = 0;
            Recoveries = 0;
        }

        /// <summary>Canonical fingerprint: tool name + key-sorted args JSON.</summary>
        public static string Fingerprint(string toolName, string argumentsJson)
        {
            string args = (argumentsJson ?? "").Trim();
            try
            {
                var parsed = OMNIX.Core.AiGateway.Http.ProviderProtocol.ParseTokenBounded(args.Length == 0 ? "{}" : args);
                args = Canonical(parsed, true);
            }
            catch { /* malformed args: raw text is the fingerprint */ }
            // Fingerprints are retained in breaker history: a
            // huge malformed args blob must not pin megabytes
            // per entry. Length + head still distinguishes
            // respellings at any realistic size (args past the
            // gateway cap never execute anyway).
            if (args.Length > 64 * 1024)
                args = args.Substring(0, 64 * 1024) +
                    "\nlen=" + args.Length;
            return (toolName ?? "").Trim().ToLowerInvariant() + "\n" + args;
        }

        private static string Canonical(JToken token,
            bool topLevel = false, string topKey = null)
        {
            var obj = token as JObject;
            if (obj != null)
                return "{" + string.Join(",", obj.Properties()
                    // A top-level JSON null is "omitted" to the
                    // executor/schema, so adding "note":null must
                    // not respell the same write past duplicate
                    // protection. Nested nulls are data and stay.
                    .Where(p => !topLevel ||
                        p.Value.Type != JTokenType.Null)
                    // Top-level argument names are case-insensitive
                    // at the executor ({"Sheet":..} == {"sheet":..}),
                    // so respelling case must not evade duplicate
                    // protection. Nested keys (spec entity names)
                    // stay case-sensitive: they are data.
                    .OrderBy(p => topLevel
                            ? p.Name.Trim().ToLowerInvariant()
                            : p.Name,
                        StringComparer.Ordinal)
                    // Property names must be JSON-escaped: unescaped,
                    // {"x\":1,\"y":2} canonicalized to the same
                    // fingerprint as {"x":1,"y":2} and a distinct call
                    // was warn-blocked as a duplicate.
                    .Select(p => Newtonsoft.Json.JsonConvert.ToString(
                                     topLevel
                                         ? p.Name.Trim()
                                             .ToLowerInvariant()
                                         : p.Name) +
                                 ":" + Canonical(p.Value, false,
                                     topLevel
                                         ? p.Name.Trim()
                                             .ToLowerInvariant()
                                         : null))
                    .ToArray()) + "}";
            // Top-level target respellings are the same write:
            // Excel sheet names are case-insensitive and
            // A1/$a$1/B2:A1 name the same range, so respelling
            // the target must not evade successful-write
            // duplicate protection. Value strings stay exact
            // ("5" text is not the number 5).
            if (topKey != null &&
                token.Type == JTokenType.String)
            {
                string text = ((string)token).Trim();
                if (topKey == "sheet")
                    return Newtonsoft.Json.JsonConvert.ToString(
                        text.ToLowerInvariant());
                if (topKey == "address" || topKey == "range" ||
                    topKey == "cell")
                {
                    int row, column, rows, columns;
                    string sheet;
                    // Whole-column/row forms (B:B, 2:5) are NOT
                    // the bounded B1:B100/ A2:AF5 range for a
                    // write, however the read parser bounds them;
                    // only cell/cell ranges canonicalize by coords.
                    string bare = text;
                    int bang = bare.LastIndexOf('!');
                    if (bang >= 0) bare = bare.Substring(bang + 1);
                    bool cellForm = bare.Split(':')
                        .All(part => part.Any(char.IsLetter) &&
                                     part.Any(char.IsDigit));
                    if (cellForm &&
                        ToolCallParser.TryParseA1Range(text,
                            out row, out column, out rows,
                            out columns, out sheet))
                        return Newtonsoft.Json.JsonConvert
                            .ToString("R" + row + "C" + column +
                                "+" + rows + "x" + columns +
                                (sheet == null ? "" :
                                    "@" + sheet.Trim()
                                        .ToLowerInvariant()));
                    return Newtonsoft.Json.JsonConvert.ToString(
                        text.Replace("$", "")
                            .ToUpperInvariant());
                }
            }
            var arr = token as JArray;
            if (arr != null)
                return "[" + string.Join(",",
                    arr.Select(item => Canonical(item)).ToArray()) + "]";
            // Numeric canonical form: {"value":1} vs {"value":1.0}
            // (or 100 vs 1e2) is the same write and must not evade
            // successful-write duplicate protection by respelling.
            if (token.Type == JTokenType.Integer)
            {
                // Exact integer text: routing through double collapsed
                // distinct large integers (9007199254740992 vs ...993)
                // into one fingerprint, warn-blocking a different
                // write as an identical duplicate.
                string raw = token.ToString(
                    Newtonsoft.Json.Formatting.None);
                System.Numerics.BigInteger exact;
                if (System.Numerics.BigInteger.TryParse(raw,
                        System.Globalization.NumberStyles.Integer,
                        System.Globalization.CultureInfo.InvariantCulture,
                        out exact))
                    return exact.ToString(
                        System.Globalization.CultureInfo.InvariantCulture);
                return raw;
            }
            if (token.Type == JTokenType.Float)
            {
                try
                {
                    double number = (double)token;
                    if (!double.IsNaN(number) && !double.IsInfinity(number))
                    {
                        if (number == Math.Floor(number) &&
                            number >= long.MinValue && number <= long.MaxValue)
                            return ((long)number).ToString(
                                System.Globalization.CultureInfo.InvariantCulture);
                        return number.ToString("R",
                            System.Globalization.CultureInfo.InvariantCulture);
                    }
                }
                catch { /* BigInteger etc: verbatim below */ }
            }
            return token.ToString(Newtonsoft.Json.Formatting.None);
        }

        /// <summary>
        /// Call before executing a tool call. Records nothing except a
        /// pending reservation (so a duplicate inside the same batch is
        /// caught); the gateway must report the outcome via NoteOutcome.
        /// verifiedProgress is the execution plan's verified-step count
        /// (0 when no plan): growth since the last call resets the loop
        /// state.
        /// </summary>
        public DuplicateCallDecision Check(string toolName, string argumentsJson,
            bool isWrite, int verifiedProgress = 0)
        {
            if (verifiedProgress > _lastProgress)
            {
                _lastProgress = verifiedProgress;
                _warnCounts.Clear();
                _recentExecuted.Clear();
                _lastExecutedFingerprint = null;
                _consecutiveExecuted = 0;
                _lastSuccessfulWriteFingerprint = null;
                _notStartedFingerprint = null;
                _consecutiveNotStarted = 0;
                _cancelledFingerprint = null;
                _warned = false;
                _warnedFingerprint = null;
                _warnedAlternate = null;
                _recoveredWarning = false;
            }
            string name = (toolName ?? "").Trim().ToLowerInvariant();
            if (name == ToolNames.VerifyExecutionPlan) return DuplicateCallDecision.Allow;

            string fingerprint = Fingerprint(toolName, argumentsJson);
            if (_warned && (fingerprint == _warnedFingerprint ||
                            fingerprint == _warnedAlternate))
            {
                // Nothing has been written yet: a guided recovery turn
                // can still save the request, so do not hard-trip a weak
                // model for repeating itself before any write landed.
                // The warning stays armed, so one more identical repeat
                // (or a repeat after a write succeeds) trips.
                if (_successfulWrites == 0 && !_recoveredWarning &&
                    Recoveries < MaxRecoveries)
                {
                    Recoveries++;
                    _recoveredWarning = true;
                    return DuplicateCallDecision.Recover;
                }
                Trips++;
                return DuplicateCallDecision.Trip;
            }

            // Duplicate inside one batch: the identical call was already
            // allowed and its outcome has not been reported yet.
            if (_pending.Contains(fingerprint))
                return Warn(fingerprint, null);

            if (isWrite && fingerprint == _lastSuccessfulWriteFingerprint)
                return Warn(fingerprint, null);
            if (isWrite && fingerprint == _cancelledFingerprint)
                return Warn(fingerprint, null);
            if (fingerprint == _lastExecutedFingerprint)
            {
                int limit = isWrite ? WriteFailureStreakLimit : ReadStreakLimit;
                // A successful write is handled above; reaching here with
                // a write means the identical executed streak failed, so
                // the one identical retry is already spent.
                if (_consecutiveExecuted >= limit)
                    return Warn(fingerprint, null);
            }
            if (fingerprint == _notStartedFingerprint &&
                _consecutiveNotStarted >= NotStartedStreakLimit)
                return Warn(fingerprint, null);

            // Alternating executed cycle A-B-A-B-A + candidate B.
            int n = _recentExecuted.Count;
            if (n >= 5)
            {
                string a = _recentExecuted[n - 5];
                string b = _recentExecuted[n - 4];
                if (a != b && fingerprint == b &&
                    _recentExecuted[n - 3] == a &&
                    _recentExecuted[n - 2] == b &&
                    _recentExecuted[n - 1] == a)
                    return Warn(fingerprint, a);
            }

            _pending.Add(fingerprint);
            return DuplicateCallDecision.Allow;
        }

        private DuplicateCallDecision Warn(string fingerprint, string alternate)
        {
            // Warn cycles: a different intervening call clears the
            // armed warning, so warn -> read -> warn -> read could
            // repeat to the segment bound without ever tripping.
            // The third warning for the same fingerprint trips (or
            // recovers once, while nothing has been written).
            int warns;
            _warnCounts.TryGetValue(fingerprint, out warns);
            _warnCounts[fingerprint] = warns + 1;
            if (warns + 1 >= 3)
            {
                if (_successfulWrites == 0 && Recoveries < MaxRecoveries)
                {
                    Recoveries++;
                    _warned = true;
                    _warnedFingerprint = fingerprint;
                    _warnedAlternate = alternate;
                    _recoveredWarning = true;
                    return DuplicateCallDecision.Recover;
                }
                Trips++;
                return DuplicateCallDecision.Trip;
            }
            _warned = true;
            _warnedFingerprint = fingerprint;
            _warnedAlternate = alternate;
            _recoveredWarning = false;
            // The blocked attempt is not pending and not executed: a
            // different call clears the warning via NoteOutcome, an
            // identical repeat recovers (0 writes) or trips.
            return DuplicateCallDecision.WarnBlock;
        }

        /// <summary>
        /// Gateway reports what actually happened to an allowed call.
        /// Only executed outcomes count toward duplicate limits; a
        /// not-started outcome keeps the identical retry legal (bounded
        /// by NotStartedStreakLimit). A different call's outcome clears
        /// an armed warning: the model changed approach as instructed.
        /// </summary>
        public void NoteOutcome(string toolName, string argumentsJson,
            bool isWrite, ToolCallOutcome outcome)
        {
            string name = (toolName ?? "").Trim().ToLowerInvariant();
            if (name == ToolNames.VerifyExecutionPlan) return;
            string fingerprint = Fingerprint(toolName, argumentsJson);
            _pending.Remove(fingerprint);

            if (_warned && fingerprint != _warnedFingerprint &&
                fingerprint != _warnedAlternate)
            {
                _warned = false;
                _warnedFingerprint = null;
                _warnedAlternate = null;
                _recoveredWarning = false;
            }

            switch (outcome)
            {
                case ToolCallOutcome.NotStarted:
                    if (fingerprint == _notStartedFingerprint)
                        _consecutiveNotStarted++;
                    else
                    {
                        _notStartedFingerprint = fingerprint;
                        _consecutiveNotStarted = 1;
                        // An intervening blocked attempt breaks a read /
                        // load_skill streak (load_skill -> build blocked
                        // -> load_skill is progress, not a loop), but it
                        // never clears successful-write protection.
                        _lastExecutedFingerprint = null;
                        _consecutiveExecuted = 0;
                    }
                    return;
                case ToolCallOutcome.CancelledByUser:
                    _cancelledFingerprint = fingerprint;
                    _notStartedFingerprint = null;
                    _consecutiveNotStarted = 0;
                    return;
                default:
                    bool success = outcome == ToolCallOutcome.ExecutedSuccess ||
                        outcome == ToolCallOutcome.ExecutedAppliedFailure;
                    // Any executed call ends a not-started streak: the
                    // model followed the rejection or moved on.
                    _notStartedFingerprint = null;
                    _consecutiveNotStarted = 0;
                    _consecutiveExecuted = fingerprint == _lastExecutedFingerprint
                        ? _consecutiveExecuted + 1 : 1;
                    _lastExecutedFingerprint = fingerprint;
                    _recentExecuted.Add(fingerprint);
                    if (_recentExecuted.Count > 12) _recentExecuted.RemoveAt(0);
                    if (isWrite && success)
                    {
                        _successfulWrites++;
                        _lastSuccessfulWriteFingerprint = fingerprint;
                    }
                    return;
            }
        }

        /// <summary>
        /// The allowed call never started (validation / skill-gate /
        /// plan / Ask-mode / preview / approval block): it must not
        /// count as executed, so the identical retry stays legal.
        /// </summary>
        public void NoteNotExecuted(string toolName, string argumentsJson)
        {
            NoteOutcome(toolName, argumentsJson,
                ToolNames.IsWriteTool(ToolNames.Normalize(toolName)),
                ToolCallOutcome.NotStarted);
        }

        public static string WarningText(string toolName, bool persian = false)
        {
            if (persian)
                return "هشدار OMNIX: فراخوانی یکسان " + toolName +
                       " با آرگومان‌های یکسان دوباره اجرا نشد، " +
                       "چون اجرای دوباره کار تکراری می‌سازد یا حلقه ایجاد می‌کند. " +
                       "گام بعدی: دقیقاً یکی از این‌ها را همین حالا انجام بده: " +
                       "(۱) از نتیجهٔ قبلی استفاده کن و با ابزار متفاوت یا آرگومان‌های تغییرکرده ادامه بده؛ " +
                       "(۲) اگر تلاش قبلی اصلاً اجرا نشده بود، اول دستور ردشدن آن را انجام بده " +
                       "(مثلاً load_skill یا ثبت پلان اجرا) و بعد یک بار دوباره تلاش کن؛ " +
                       "(۳) پاسخ نهایی را بده. تکرار دوبارهٔ همین فراخوانی یکسان درخواست را متوقف می‌کند.";
            return "OMNIX DUPLICATE-CALL WARNING: the identical " + toolName +
                   " call with identical arguments was NOT executed again " +
                   "(re-applying it would duplicate work or loop). " +
                   "Next step: do exactly one of these now: " +
                   "(1) use the previous tool result and continue with a different tool or changed arguments; " +
                   "(2) if the previous attempt never ran, follow its rejection instruction first " +
                   "(for example load_skill or submit the execution plan), then retry once; " +
                   "(3) give the final answer. Repeating the identical call again stops this request.";
        }

        public static string RecoveryText(string toolName, bool persian = false)
        {
            if (persian)
                return "بازیابی OMNIX: فراخوانی یکسان " + toolName +
                       " بعد از هشدار هم تکرار شد و اجرا نشد، " +
                       "اما چون هنوز هیچ نوشتن موفقی انجام نشده است درخواست پایان نمی‌یابد. " +
                       "گام بعدی: روش را تغییر بده — اول سند را دوباره بخوان (read_document_map یا read_selection)، " +
                       "یا مهارت دامنه را با load_skill بارگذاری کن، یا پلان اجرا را ثبت/اصلاح کن، " +
                       "و بعد یک فراخوانی متفاوت یا با آرگومان‌های تغییرکرده انجام بده. " +
                       "همین " + toolName + " یکسان را دوباره تکرار نکن؛ تکرار بعدی درخواست را متوقف می‌کند. " +
                       "اگر نمی‌توانی ادامه بدهی، مانع را در پاسخ نهایی روشن بگو.";
            return "OMNIX RECOVERY: the identical " + toolName +
                   " call was repeated after the warning and was NOT executed, " +
                   "but the request is not ended because no write has succeeded yet. " +
                   "Next step: change approach — re-read the document (read_document_map or read_selection), " +
                   "or load the domain skill with load_skill, or submit/fix the execution plan, " +
                   "then make a different call or one with changed arguments. " +
                   "Do not repeat the identical " + toolName +
                   " call; the next identical repeat stops this request. " +
                   "If you cannot proceed, state the blocker in your final answer.";
        }

        public static string TripText(string toolName, int successfulWrites,
            int failedWrites, bool persian = false)
        {
            if (persian)
                return "OMNIX این درخواست را متوقف کرد: مدل بعد از هشدار/بازیابی، فراخوانی یکسان " +
                       toolName + " را تکرار کرد، پس برای جلوگیری از حلقه یا کار تکراری متوقف شد. " +
                       PersianDigits(successfulWrites) + " نوشتن موفق و " +
                       PersianDigits(failedWrites) + " نوشتن ناموفق پیش از توقف ثبت شد؛ " +
                       "تغییرات اعمال‌شده در سند باقی می‌مانند. گام بعدی: سند را بررسی کنید، " +
                       "بعد درخواست را با توضیح روشن‌تر دوباره بفرستید.";
            return "OMNIX stopped this request: the model repeated the identical " +
                   toolName + " call after a duplicate-call warning/recovery, so it " +
                   "stopped instead of looping or duplicating work. " +
                   successfulWrites + " write(s) succeeded and " +
                   failedWrites + " failed before the stop; applied changes " +
                   "remain in the document. Next step: inspect the document, " +
                   "then resend the request with clearer instructions.";
        }

        private static string PersianDigits(int value)
        {
            string text = value.ToString();
            var chars = text.ToCharArray();
            for (int i = 0; i < chars.Length; i++)
                if (chars[i] >= '0' && chars[i] <= '9')
                    chars[i] = (char)('\u06f0' + (chars[i] - '0'));
            return new string(chars);
        }
    }
}
