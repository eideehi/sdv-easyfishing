namespace EideeEasyFishing
{
    internal enum IslandCatchOutcome
    {
        Normal,
        Walnut,
        Trash,
        FarmhandWalnutDrop,
        NoOrdinaryCatch,
        HostWalnutDrop
    }

    internal static class IslandCatchPreview
    {
        public static IslandCatchOutcome GetOutcomeWithoutWalnuts(bool isStardropPool, bool poolWalnutCollected)
            => !isStardropPool ? IslandCatchOutcome.Normal : poolWalnutCollected
                ? IslandCatchOutcome.Trash : IslandCatchOutcome.NoOrdinaryCatch;

        // Mirrors the vanilla island getFish overrides without awarding or requesting any nuts.
        public static IslandCatchOutcome GetOutcome(bool isStardropPool, bool poolWalnutCollected,
            bool multiplayer, bool isHost, int limitedNutsCollected, double seededRoll)
        {
            if (isStardropPool)
            {
                if (poolWalnutCollected) return IslandCatchOutcome.Trash;
                return multiplayer
                    ? (isHost ? IslandCatchOutcome.HostWalnutDrop : IslandCatchOutcome.FarmhandWalnutDrop)
                    : IslandCatchOutcome.Walnut;
            }

            if (limitedNutsCollected < 5 && seededRoll < 0.15)
                return multiplayer
                    ? (isHost ? IslandCatchOutcome.HostWalnutDrop : IslandCatchOutcome.FarmhandWalnutDrop)
                    : IslandCatchOutcome.Walnut;

            return IslandCatchOutcome.Normal;
        }
    }
}
