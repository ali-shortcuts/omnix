using System;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Text;
using Newtonsoft.Json;
namespace OMNIX.Core.AiGateway
{
    // Short-lived evidence for an exact provider/key/endpoint/protocol/model tuple.
    // No credentials or fingerprints are persisted or logged. Unknown is not a failed probe.
    public static class ModelCapabilityEvidence
    {
        private sealed class Entry { public ModelVerificationState State; public DateTime Expires; public bool TextProtocol; public DateTime RecordedUtc; public string Summary; public string ToolTransport; public long LatencyMs; }
        private static readonly object Gate = new object();
        private static readonly Dictionary<string,Entry> Entries = new Dictionary<string,Entry>(StringComparer.Ordinal);
        private static string Key(string provider, ProviderCredentials c)
        {
            if(c==null) return null;
            // Normalized tuple: the probe path clones credentials with
            // a trimmed model while the gateway path may carry the raw
            // settings values (spaces, trailing slash, provider case);
            // unnormalized, measured evidence silently never matched
            // and a TextOnly model was routed as native (or vice versa).
            string payload=JsonConvert.SerializeObject(new[]{
                (provider??"").Trim().ToLowerInvariant(),
                NormalizeBaseUrl(c.BaseUrl),
                CanonicalApiType(c.ApiType),
                (c.Model??"").Trim(),
                (c.ApiKey??"").Trim()});
            using(var sha=SHA256.Create()) return Convert.ToBase64String(sha.ComputeHash(Encoding.UTF8.GetBytes(payload)));
        }
        // Equivalent endpoint spellings (host case, default port,
        // trailing slash) are one tuple: unnormalized, measured
        // TextOnly evidence silently never matched the gateway path.
        private static string NormalizeBaseUrl(string baseUrl)
        {
            string raw=(baseUrl??"").Trim().TrimEnd('/');
            Uri uri;
            if(!Uri.TryCreate(raw,UriKind.Absolute,out uri)) return raw;
            string port=uri.IsDefaultPort ? "" : ":"+uri.Port;
            return uri.Scheme.ToLowerInvariant()+"://"+
                uri.Host.ToLowerInvariant()+port+
                uri.AbsolutePath.TrimEnd('/');
        }

        // Legacy null/empty ApiType means OpenAI (OmnixSettings);
        // the probe path always sends "OpenAI", the gateway may
        // send null for the same endpoint.
        private static string CanonicalApiType(string apiType)
        {
            string value=(apiType??"").Trim().ToLowerInvariant();
            if(value.Length==0 || value=="openai") return "openai";
            return value;
        }

        public static void Record(string provider,ProviderCredentials credentials,ModelVerificationResult result)
        {
            if(result==null || credentials==null || !string.Equals((result.ModelId??"").Trim(),(credentials.Model ?? "").Trim(),StringComparison.Ordinal)) return;
            // Router substitution: the verdict belongs to the model
            // that actually answered, not the requested id. Recording
            // it under the requested id later routed that (untested)
            // model as verified Working/TextOnly.
            if(!string.IsNullOrWhiteSpace(result.ActualModelId) &&
               !string.Equals(result.ActualModelId.Trim(),(credentials.Model ?? "").Trim(),StringComparison.Ordinal)) return;
            string key=Key(provider,credentials);
            lock(Gate)
            {
                if(result.State!=ModelVerificationState.TextOnly && result.State!=ModelVerificationState.Incompatible && !result.Working)
                {
                    // deterministic failure evicts cached Working: a
                    // fresh AccessDenied/NotFound/PaymentRequired proof
                    // must not be overwritten by republishing the old
                    // Working row from cache. Transient network/timeout/
                    // quota failures keep prior evidence until expiry.
                    if(result.State==ModelVerificationState.AccessDenied ||
                       result.State==ModelVerificationState.NotFoundOrUnavailable ||
                       result.State==ModelVerificationState.PaymentRequired)
                        Entries.Remove(key);
                    return;
                }
                if(Entries.Count>=1000 && !Entries.ContainsKey(key))
                {
                    // Evict expired evidence first; clearing everything
                    // discarded fresh Working/TextOnly verdicts for
                    // unrelated models at an arbitrary threshold.
                    var expired=new System.Collections.Generic.List<string>();
                    foreach(var kv in Entries)
                        if(kv.Value.Expires<=DateTime.UtcNow) expired.Add(kv.Key);
                    foreach(string stale in expired) Entries.Remove(stale);
                    // Still full: evict oldest-first, never clear
                    // every fresh verdict for one new entry.
                    while(Entries.Count>=1000)
                    {
                        string oldestKey=null; DateTime oldest=DateTime.MaxValue;
                        foreach(var kv in Entries)
                            if(kv.Value.RecordedUtc<oldest)
                            { oldest=kv.Value.RecordedUtc; oldestKey=kv.Key; }
                        if(oldestKey==null) break;
                        Entries.Remove(oldestKey);
                    }
                }
                Entries[key]=new Entry { State=result.State,Expires=DateTime.UtcNow.AddHours(2),TextProtocol=result.Working && result.ToolTransport=="text-fallback",RecordedUtc=DateTime.UtcNow,Summary=result.Summary,ToolTransport=result.ToolTransport,LatencyMs=result.LatencyMs };
            }
        }
        /// <summary>Speed lane probe cache: a Working/TextOnly row
        /// recorded within maxAge may be republished by Test
        /// model(s) without a new provider request (repeat clicks
        /// used to re-probe all 33 models). Failures are never
        /// cached here, so a fixed key/quota is retested live.
        /// The caller always re-probes the selected model fresh.</summary>
        public static ModelVerificationResult TryGetFreshProbeResult(
            string provider, ProviderCredentials credentials, TimeSpan maxAge)
        {
            string key=Key(provider,credentials); if(key==null) return null;
            lock(Gate)
            {
                Entry entry;
                if(!Entries.TryGetValue(key,out entry)) return null;
                DateTime now=DateTime.UtcNow;
                if(entry.Expires<=now || now-entry.RecordedUtc>maxAge) return null;
                if(entry.State!=ModelVerificationState.Working &&
                   entry.State!=ModelVerificationState.TextOnly) return null;
                // Working evidence must name the verified transport;
                // a transport-less entry cannot prove tool calling.
                if(entry.State==ModelVerificationState.Working &&
                   string.IsNullOrEmpty(entry.ToolTransport)) return null;
                return new ModelVerificationResult
                {
                    ModelId=credentials.Model,
                    State=entry.State,
                    ErrorCategory="None",
                    LatencyMs=entry.LatencyMs,
                    ToolCallingVerified=entry.State==ModelVerificationState.Working,
                    ToolTransport=entry.ToolTransport,
                    Summary=(entry.Summary ?? "") +
                        " (cached result from " +
                        Math.Max(0,(int)(now-entry.RecordedUtc).TotalMinutes) +
                        " min ago; select the model and test again for a fresh probe.)"
                };
            }
        }
        /// <summary>Drop evidence for one exact tuple: a proven-dead
        /// key (fresh 401) must not keep serving cached Working
        /// verdicts to the next run or gateway routing.</summary>
        public static void Forget(string provider,ProviderCredentials credentials)
        {
            string key=Key(provider,credentials); if(key==null) return;
            lock(Gate) { Entries.Remove(key); }
        }
        public static bool BlocksOfficeActions(string provider,ProviderCredentials credentials)
        {
            string key=Key(provider,credentials); if(key==null) return false;
            lock(Gate)
            {
                Entry entry;
                if(!Entries.TryGetValue(key,out entry)) return false;
                if(entry.Expires<=DateTime.UtcNow) { Entries.Remove(key); return false; }
                return entry.State==ModelVerificationState.TextOnly || entry.State==ModelVerificationState.Incompatible;
            }
        }
        public static bool PrefersTextProtocol(string provider,ProviderCredentials credentials)
        {
            string key=Key(provider,credentials);
            if(key!=null)
            {
                lock(Gate)
                {
                    Entry entry;
                    if(Entries.TryGetValue(key,out entry) && entry.Expires>DateTime.UtcNow)
                    {
                        // Measured evidence for THIS exact model wins
                        // over every provider blanket rule: a model
                        // verified Working with native tool calling
                        // must not be reported/routed as not
                        // tool-calling just because its provider is
                        // NVIDIA/custom/agentrouter (strong models
                        // were demoted to text protocol that way).
                        if(entry.State==ModelVerificationState.Working &&
                           !entry.TextProtocol)
                            return false;
                        // TextOnly/Incompatible evidence means "native
                        // tools did not verify" — never "this
                        // connected model may not work". Route it
                        // through the text tool protocol (repair +
                        // deterministic fallback behind it) instead
                        // of blocking Office actions.
                        if(entry.TextProtocol ||
                           entry.State==ModelVerificationState.TextOnly ||
                           entry.State==ModelVerificationState.Incompatible)
                            return true;
                    }
                }
            }
            // No measured evidence: NVIDIA/custom endpoints vary
            // widely in native tool-schema support and free models
            // time out under 30 schemas. The bounded text tool
            // protocol is the reliable default there; the selected
            // model itself never changes.
            return string.Equals(provider,"nvidia",StringComparison.OrdinalIgnoreCase) ||
                string.Equals(provider,"custom",StringComparison.OrdinalIgnoreCase) ||
                string.Equals(provider,"agentrouter",StringComparison.OrdinalIgnoreCase);
        }
        // Particle-level capability evidence for the monitor: exact
        // verification state of the selected provider/model, or
        // "unknown" (never tested / expired — unknown is not failure).
        public static string EvidenceToken(string provider,ProviderCredentials credentials)
        {
            string key=Key(provider,credentials); if(key==null) return "unknown";
            lock(Gate)
            {
                Entry entry;
                if(!Entries.TryGetValue(key,out entry) || entry.Expires<=DateTime.UtcNow)
                    return "unknown";
                return entry.State.ToString() +
                    (entry.TextProtocol ? "+text-fallback" : "");
            }
        }
        public static string Explain(bool persian)
        {
            return persian ? "این مدل در آخرین تست، اجرای ابزارهای Office را تأیید نکرد. تغییری در فایل انجام نشد. مدل انتخاب‌شده همان می‌ماند؛ نتیجهٔ «آزمایش مدل(ها)» را در تنظیمات بررسی و دوباره تلاش کن. گفت‌وگوی متنی همچنان ممکن است." :
                "This model did not pass the latest Office tool test. No document changes were made. The selected model stays selected; check its Test model(s) result in Settings, then retry. Text chat remains available.";
        }
    }
}
