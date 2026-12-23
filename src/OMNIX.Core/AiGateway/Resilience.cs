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
            pending.ContinueWith(task => { var observed = task.Exception; }, CancellationToken.None,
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
        public static async Task<T> ExecuteWithRetryAsync<T>(Func<CancellationToken, Task<T>> action,
            CancellationToken ct, Func<bool> allowRetry)
        {
            if (action == null) throw new ArgumentNullException("action");

            int retryCount = 0;
            int rateLimitRetries = 0;
            while (true)
            {
                ct.ThrowIfCancellationRequested();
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
                    if (!IsRetryable(ex) || retryCount >= 2) throw;
                    if (allowRetry != null && !allowRetry()) throw;
                    // A short Retry-After 429 earns exactly one retry, per
                    // ProviderProtocol: a second 429 is quota, not refill.
                    // Counted separately: a network failure first must not
                    // consume the 429's one refill retry (and vice versa).
                    bool rateLimit = ProviderProtocol.RateLimitRetryDelayMs(ex.TechnicalDetails) > 0;
                    if (rateLimit && rateLimitRetries >= 1) throw;
                    if (rateLimit) rateLimitRetries++;
                    retryCount++;
                    await Task.Delay(GetDelayMs(ex, retryCount), ct).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    // Adapters are expected to normalize transport failures into OmnixException.
                    // Give an unknown transport failure one defensive retry, then return only the
                    // exception type in technical diagnostics (exception messages can contain URLs,
                    // account data or provider payload fragments).
                    if (retryCount >= 1 || (allowRetry != null && !allowRetry()))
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
            if (ex.Code == ErrorCode.NETWORK_ERROR) return true;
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
