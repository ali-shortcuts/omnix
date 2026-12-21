using System;

namespace OMNIX.Core.AiGateway
{
    /// <summary>What the UI may offer after AiGateway.SuggestFailover.</summary>
    public enum FailoverOffer
    {
        None,
        /// <summary>Switch provider, let the user decide about retrying.
        /// Used when Office writes were already applied: re-sending the
        /// whole request could duplicate them.</summary>
        SwitchOnly,
        /// <summary>Switch provider and re-send the same request. Only
        /// when nothing was written yet, so the retry cannot duplicate
        /// an Office change.</summary>
        SwitchAndRetry
    }

    /// <summary>
    /// Pure decision behind the SuggestFailover UI. OMNIX never silently
    /// moves Office data to another cloud provider (gateway invariant):
    /// the suggestion becomes an explicit user choice, and the retry
    /// half of that choice is offered only when it is provably safe.
    /// No WPF/Settings here so the policy is unit-tested directly;
    /// WorkspaceController owns the dialog and the settings write.
    /// </summary>
    public static class FailoverPolicy
    {
        public static FailoverOffer Decide(
            string currentProviderId,
            string candidateProviderId,
            bool writesAppliedThisRequest,
            bool requestCancelledByUser)
        {
            if (requestCancelledByUser) return FailoverOffer.None;
            if (string.IsNullOrWhiteSpace(candidateProviderId))
                return FailoverOffer.None;
            if (string.Equals(currentProviderId, candidateProviderId,
                    StringComparison.OrdinalIgnoreCase))
                return FailoverOffer.None;
            return writesAppliedThisRequest
                ? FailoverOffer.SwitchOnly
                : FailoverOffer.SwitchAndRetry;
        }
    }
}
