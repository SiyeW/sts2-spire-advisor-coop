using HarmonyLib;
using MegaCrit.Sts2.Core.Context;
using MegaCrit.Sts2.Core.Entities.CardRewardAlternatives;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Nodes.Screens.CardSelection;
using MegaCrit.Sts2.Core.Rewards;
using SpireAdvisor.Decisions;
using SpireHost.Driver;
using System.Runtime.CompilerServices;

namespace SpireAdvisorCoop;

internal static partial class Bridge
{
    static readonly ConditionalWeakTable<IReadOnlyList<CardCreationResult>, CardReward> directOffers = new();

    static void InstallDirectRewards()
    {
        H.Patch(AccessTools.Method(typeof(CardRewardAlternative), "Generate"), postfix: Hook(nameof(RememberOffer)));
        H.Patch(AccessTools.Method(typeof(Scanner), "CardRewardDecision"), postfix: Hook(nameof(DirectReward)));
    }

    static void RememberOffer(CardReward __0)
    {
        if (__0.Player.NetId == LocalContext.NetId)
            directOffers.AddOrUpdate(Read<IReadOnlyList<CardCreationResult>>(__0, "_cards"), __0);
    }

    static void DirectReward(Scanner __instance, NCardRewardSelectionScreen __0, ScanResult __2, ref bool __result)
    {
        if (__result || __2.Note != "card reward without its reward") return;
        var options = Read<IReadOnlyList<CardCreationResult>>(__0, "_options");
        if (options == null || !directOffers.TryGetValue(options, out var reward)
            || reward.Player.NetId != LocalContext.NetId
            || !ReferenceEquals(Read<object>(reward, "_currentlyShownScreen"), __0)) return;

        RoomDecisions.CardReward(reward, options, Read<IReadOnlyList<CardRewardAlternative>>(__0, "_extraOptions"),
            Read<CardRewardContext>(__instance, "_cardReward"), Read<List<CardRewardAlternative>>(__instance, "_exposed"),
            Read<Decision>(__instance, "_d"));
        __2.Note = "";
        __result = true;
    }
}
