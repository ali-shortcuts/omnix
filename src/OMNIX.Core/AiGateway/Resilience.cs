using System;
using System.Threading;
using System.Threading.Tasks;
using OMNIX.Core.AiGateway.Http;
using OMNIX.Core.Errors;

namespace OMNIX.Core.AiGateway
{
    /// <summary>
    /// Layer 9 resilience. Retries only failures that are reasonably transient; authentication,
    /// model/configuration, privacy and other deterministic failures fail fast. A 429 is retried
    /// only when the provider sent a short Retry-After (per-minute refill), never for a daily
    /// quota, so counted free-tier attempts are not wasted.
    /// Provider response bodies are never copied into retry diagnostics.
    /// </summary>
    public static class RetryPolicy
    {
        // Cancellation must release the caller even if an adapter/socket ignores its token.
        // This cancels waiting, not remote execution. Never pass abandoned results to Office.
        public static async Task<T> WaitWithCancellationAsync<T>(Task<T> pending, CancellationToken ct)
        {
            if (pending == null) throw new ArgumentNullException("pending");
            // Observe a late fault after cancellation without logging private transport payloads.
            _ = pending.ContinueWith(task => { var observed = task.Exception; }, CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default);
            ct.ThrowIfCancellationRequested();
            if (!ct.CanBeCanceled) return await pending.ConfigureAwait(false);
            var cancelled = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            using (ct.Register(() => cancelled.TrySetResult(true)))
            {
                await Task.WhenAny(pending, cancelled.Task).ConfigureAwait(false);
                // Cancellation wins a completion race; an old tool result must not reach Office.
                ct.ThrowIfCancellationRequested();
                return await pending.ConfigureAwait(false);
            }
        }

        public static async Task<T> ExecuteWithRetryAsync<T>(Func<CancellationToken, Task<T>> action, CancellationToken ct)
        {
            return await ExecuteWithRetryAsync(action, ct, null).ConfigureAwait(false);
        }

        // allowRetry lets the caller veto a resend once partial output was
        // already streamed: retrying then splices/duplicates the answer and
        // burns another counted free-tier attempt.
        public static Task<T> ExecuteWithRetryAsync<T>(Func<CancellationToken, Task<T>> action,
            CancellationToken ct, Func<bool> allowRetry,
            Action<int> onRetryWait = null,
            Func<Task> beforeRetryAsync = null)
        {
            return ExecuteWithRetryAsync(action, ct, allowRetry,
                null, null, onRetryWait, beforeRetryAsync);
        }

        /// <summary>onRetry(attemptAboutToStart, failure, delayMs) fires
        /// BEFORE the backoff wait: a retry the user/monitor cannot see
        /// looks like a hung first attempt and hides a counted second
        /// provider request. Callback faults never break the retry.</summary>
        public static Task<T> ExecuteWithRetryAsync<T>(Func<CancellationToken, Task<T>> action,
            CancellationToken ct, Func<bool> allowRetry,
            Action<int, OmnixException, int> onRetry)
        {
            return ExecuteWithRetryAsync(action, ct, allowRetry,
                onRetry, null, null, null);
        }

        /// <summary>onAttemptStart(attempt) fires immediately before
        /// each action invocation, AFTER any backoff wait: the
        /// per-attempt first-token clock must start when the attempt
        /// actually starts, not when onRetry announces the wait
        /// (a 30s Retry-After otherwise ate 30s of the 90s bound).</summary>
        public static Task<T> ExecuteWithRetryAsync<T>(Func<CancellationToken, Task<T>> action,
            CancellationToken ct, Func<bool> allowRetry,
            Action<int, OmnixException, int> onRetry,
            Action<int> onAttemptStart)
        {
            return ExecuteWithRetryAsync(action, ct, allowRetry,
                onRetry, onAttemptStart, null, null);
        }

        /// <summary>Full form: onRetryWait(delayMs) announces the
        /// wait to watchdog clocks and beforeRetryAsync re-validates
        /// (privacy/mode tightening during the wait stops the resend)
        /// after the delay, before the next attempt.</summary>
        public static async Task<T> ExecuteWithRetryAsync<T>(Func<CancellationToken, Task<T>> action,
            CancellationToken ct, Func<bool> allowRetry,
            Action<int, OmnixException, int> onRetry,
            Action<int> onAttemptStart,
            Action<int> onRetryWait,
            Func<Task> beforeRetryAsync)
        {
            if (action == null) throw new ArgumentNullException("action");

            int retryCount = 0;
            int otherRetries = 0;
            int transientRetries = 0;
            int rateLimitRetries = 0;
            int genericRetries = 0;
            while (true)
            {
                ct.ThrowIfCancellationRequested();
                if (onAttemptStart != null)
                {
                    try { onAttemptStart(retryCount + 1); }
                    catch { }
                }
                try
                {
                    return await action(ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    // Only the caller's token is the user's Stop.
                    // An adapter/HttpClient inner timeout (or a
                    // privacy revalidation) surfacing as OCE with
                    // ct untouched is a timeout: rethrowing it raw
                    // labelled it user-cancelled upstream, skipping
                    // health accounting and deterministic rescue.
                    // Timeout is never retried (IsRetryable).
                    if (ct.IsCancellationRequested) throw;
                    throw OmnixException.Timeout(
                        "Provider request timed out.");
                }
                catch (OmnixException ex)
                {
                    if (!IsRetryable(ex)) throw;
                    if (allowRetry != null && !allowRetry()) throw;
                    // A short Retry-After 429 earns exactly one retry, per
                    // ProviderProtocol: a second 429 is quota, not refill.
                    // Per-class budgets (RetryBudgetAllows): transient
                    // failures must not consume the 429's refill retry
                    // through a shared counter, nor vice versa.
                    bool rateLimit = ProviderProtocol.RateLimitRetryDelayMs(ex.TechnicalDetails) > 0;
                    // Separate caps: transient/other failures get
                    // two retries, a short-Retry-After 429 gets
                    // exactly its one refill retry; neither eats
                    // the other's budget.
                    if ((rateLimit && rateLimitRetries >= 1) ||
                        (!rateLimit && otherRetries >= 2))
                        throw;
                    if (!ProviderProtocol.RetryBudgetAllows(transientRetries,
                            rateLimitRetries, genericRetries, rateLimit, false))
                        throw;
                    if (rateLimit) rateLimitRetries++;
                    else { transientRetries++; otherRetries++; }
                    retryCount++;
                    int delayMs = GetDelayMs(ex, retryCount);
                    if (onRetry != null)
                    {
                        try { onRetry(retryCount + 1, ex, delayMs); }
                        catch { }
                    }
                    // Announce the wait BEFORE it starts so watchdog
                    // clocks cover wait + next attempt (a 30s
                    // Retry-After must not be killed as a stall).
                    if (onRetryWait != null)
                    {
                        try { onRetryWait(delayMs); } catch { }
                    }
                    await Task.Delay(delayMs, ct).ConfigureAwait(false);
                    // Privacy may have tightened during the wait:
                    // re-validate before resending the document.
                    await BeforeRetryAsync(beforeRetryAsync, ct)
                        .ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    // Adapters are expected to normalize transport failures into OmnixException.
                    // Give an unknown transport failure one defensive retry, then return only the
                    // exception type in technical diagnostics (exception messages can contain URLs,
                    // account data or provider payload fragments).
                    // Deterministic failures (bad argument/URI,
                    // parse error) can never heal on a resend.
                    if (ProviderProtocol.IsDeterministicExceptionType(
                            ex.GetType().Name) ||
                        !ProviderProtocol.RetryBudgetAllows(transientRetries,
                            rateLimitRetries, genericRetries, false, true) ||
                        (allowRetry != null && !allowRetry()))
                        throw OmnixException.Provider("Unexpected transport failure type=" + ex.GetType().Name + "; provider_response_body=REDACTED");
                    genericRetries++;
                    retryCount++;
                    if (onRetryWait != null)
                    {
                        try { onRetryWait(400); } catch { }
                    }
                    await Task.Delay(400, ct).ConfigureAwait(false);
                    await BeforeRetryAsync(beforeRetryAsync, ct)
                        .ConfigureAwait(false);
                }
            }
        }

        private static async Task BeforeRetryAsync(
            Func<Task> beforeRetryAsync, CancellationToken ct)
        {
            if (beforeRetryAsync == null) return;
            try
            {
                await beforeRetryAsync().ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                if (ct.IsCancellationRequested) throw;
                throw OmnixException.Timeout(
                    "Provider request timed out.");
            }
        }

        public static bool IsRetryable(OmnixException ex)
        {
            if (ex == null) return false;
            // Timeout: never resend the same heavy request — gateway
            // deterministic rescue / exact inline error is faster and honest;
            // the selected model is never switched automatically.
            if (ex.Code == ErrorCode.NETWORK_ERROR)
            {
                // Only a provably pre-send failure (DNS/connect/TLS)
                // may retry; a post-send reset
                // (transport_phase=uncertain) means the provider may
                // have generated and billed the turn — never resent.
                // Fail closed: only an explicit pre_send marker may
                // retry, matched as an exact detail field (a nested
                // note= or lookalike value earns no resend), and an
                // uncertain category/phase vetoes it even then.
                string networkDetails = ex.TechnicalDetails ?? string.Empty;
                return ProviderProtocol.HasExactDetailField(networkDetails,
                        "transport_phase", "pre_send") &&
                    ProviderProtocol.ProviderCategory(networkDetails) !=
                        "transport_uncertain" &&
                    !ProviderProtocol.HasExactDetailField(networkDetails,
                        "transport_phase", "uncertain");
            }
            if (ex.Code == ErrorCode.TIMEOUT) return false;
            if (ex.Code != ErrorCode.PROVIDER_ERROR) return false;

            string details = ex.TechnicalDetails ?? string.Empty;
            string category = ProviderProtocol.ProviderCategory(details);
            if (category == "provider_timeout") return false;
            // provider_unavailable with a long Retry-After (overloaded
            // 529/503 asking for >30s) must not be resent after ~1s.
            if (ProviderProtocol.UnavailableRetryDelayMs(details) < 0) return false;
            return category == "provider_unavailable" ||
                   ProviderProtocol.RateLimitRetryDelayMs(details) > 0;
        }

        private static int GetDelayMs(OmnixException ex, int retryCount)
        {
            int rateLimitDelay = ex == null ? 0
                : ProviderProtocol.RateLimitRetryDelayMs(ex.TechnicalDetails);
            if (rateLimitDelay > 0) return rateLimitDelay;
            int serverDelay = ex == null ? 0
                : ProviderProtocol.ServerRetryDelayMs(ex.TechnicalDetails);
            if (serverDelay > 0) return Math.Max(750, serverDelay);
            bool providerOutage = ex != null && ex.Code == ErrorCode.PROVIDER_ERROR;
            if (providerOutage)
                return retryCount <= 1 ? 750 : 1800;
            return retryCount <= 1 ? 400 : 1200;
        }
    }

}
