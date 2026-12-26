namespace OMNIX.Core.AiGateway
{
    /// <summary>
    /// Speed lane: shared repair-turn budget. Mutation repair (2)
    /// and protocol repair (3) used to stack: one request could
    /// burn 5 extra full provider rounds (each up to the round
    /// bound) before deterministic rescue / honest failure — the
    /// "165 s, no verified progress" shape. A repair turn is now
    /// granted only while BOTH its per-kind cap and the shared
    /// total allow it. Verification repair after a successful
    /// write is deliberately NOT charged here: progress was made
    /// and read-back proof matters more than one round.
    /// </summary>
    public static class RepairTurnBudget
    {
        public const int MaxTotalRepairTurns = 4;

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
