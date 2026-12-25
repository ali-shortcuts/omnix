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
            CancellationToken ct, Func<bool> allowRetry)
        {
            return ExecuteWithRetryAsync(action, ct, allowRetry, null);
        }

        /// <summary>onRetry(attemptAboutToStart, failure, delayMs) fires
        /// BEFORE the backoff wait: a retry the user/monitor cannot see
        /// looks like a hung first attempt and hides a counted second
        /// provider request. Callback faults never break the retry.</summary>
        public static Task<T> ExecuteWithRetryAsync<T>(Func<CancellationToken, Task<T>> action,
            CancellationToken ct, Func<bool> allowRetry,
            Action<int, OmnixException, int> onRetry)
        {
            return ExecuteWithRetryAsync(action, ct, allowRetry, onRetry, null);
        }

        /// <summary>onAttemptStart(attempt) fires immediately before
        /// each action invocation, AFTER any backoff wait: the
        /// per-attempt first-token clock must start when the attempt
        /// actually starts, not when onRetry announces the wait
        /// (a 30s Retry-After otherwise ate 30s of the 90s bound).</summary>
        public static async Task<T> ExecuteWithRetryAsync<T>(Func<CancellationToken, Task<T>> action,
            CancellationToken ct, Func<bool> allowRetry,
            Action<int, OmnixException, int> onRetry,
            Action<int> onAttemptStart)
        {
            if (action == null) throw new ArgumentNullException("action");

            int retryCount = 0;
            int rateLimitRetries = 0;
            int otherRetries = 0;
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
                    throw;
                }
                catch (OmnixException ex)
                {
                    if (!IsRetryable(ex)) throw;
                    if (allowRetry != null && !allowRetry()) throw;
                    // A short Retry-After 429 earns exactly one retry, per
                    // ProviderProtocol: a second 429 is quota, not refill.
                    // Counted separately: a network failure first must not
                    // consume the 429's one refill retry (and vice versa).
                    // The caps are separate too -- a shared retryCount
                    // ceiling let two pre-send failures eat the refill
                    // retry before any 429 was seen.
                    bool rateLimit = ProviderProtocol.RateLimitRetryDelayMs(ex.TechnicalDetails) > 0;
                    if (rateLimit && rateLimitRetries >= 1) throw;
                    if (!rateLimit && otherRetries >= 2) throw;
                    if (rateLimit) rateLimitRetries++; else otherRetries++;
                    retryCount++;
                    int delayMs = GetDelayMs(ex, retryCount);
                    if (onRetry != null)
                    {
                        try { onRetry(retryCount + 1, ex, delayMs); }
                        catch { }
                    }
                    await Task.Delay(delayMs, ct).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    // Adapters are expected to normalize transport failures into OmnixException.
                    // One defensive retry only for a provably pre-send
                    // transport failure: an unknown exception (or a
                    // reset after the provider accepted the request)
                    // resent here duplicated a counted attempt.
                    // Only the exception type is surfaced (messages
                    // can contain URLs, account data or payloads).
                    bool preSendTransport =
                        (ex is System.Net.Http.HttpRequestException ||
                         ex is System.Net.WebException ||
                         ex is System.Net.Sockets.SocketException) &&
                        !ProviderProtocol.IsTransportUncertain(ex);
                    if (!preSendTransport || retryCount >= 1 ||
                        (allowRetry != null && !allowRetry()))
                        throw OmnixException.Provider("Unexpected transport failure type=" + ex.GetType().Name + "; provider_response_body=REDACTED");
                    retryCount++;
                    await Task.Delay(400, ct).ConfigureAwait(false);
                }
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
            if (details.IndexOf("category=provider_timeout",
                    StringComparison.OrdinalIgnoreCase) >= 0) return false;
            // provider_unavailable with a long Retry-After (overloaded
            // 529/503 asking for >30s) must not be resent after ~1s.
            if (ProviderProtocol.UnavailableRetryDelayMs(details) < 0) return false;
            return details.IndexOf("category=provider_unavailable", StringComparison.OrdinalIgnoreCase) >= 0 ||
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
