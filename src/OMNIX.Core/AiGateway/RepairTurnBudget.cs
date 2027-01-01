namespace OMNIX.Core.AiGateway
{
    /// <summary>
    /// Shared repair-turn budget, capped at 2 consecutive repair
    /// rounds total (Ali v0.3 log: bare-JSON tool text looped 3
    /// rounds of 20-90s with zero writes). Mutation/protocol/
    /// stale-Ask repairs all draw from this one budget; after 2
    /// the request fails fast with a visible reason (or the
    /// deterministic rescue) instead of burning another full
    /// provider round. Executed tool progress refills the budget
    /// in the gateway, so a long multi-step task is not killed
    /// by two early slips. Verification repair after a
    /// successful write is deliberately NOT charged here:
    /// progress was made and read-back proof matters more.
    /// </summary>
    public static class RepairTurnBudget
    {
        public const int MaxTotalRepairTurns = 2;

        public static bool TrySpend(ref int kindTurns, int kindMax,
            ref int totalTurns)
        {
            if (kindTurns >= kindMax || totalTurns >= MaxTotalRepairTurns)
                return false;
            kindTurns++;
            totalTurns++;
            return true;
        }
    }
}
