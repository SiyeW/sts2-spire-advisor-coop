using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.HoverTips;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Nodes.HoverTips;

namespace SpireAdvisorCoop;

internal static partial class Bridge
{
    static Func<CardModel,IReadOnlyList<IHoverTip>>? cardTips;
    static Func<PotionModel,IReadOnlyList<IHoverTip>>? potionTips;
    sealed class Preview
    {
        public CardModel? Card;
        public Control? Anchor;
        public NHoverTipSet? Tooltip;
        public IReadOnlyList<IHoverTip>? Tips;
        public bool Dirty;
        public void Clear()
        {
            if (GodotObject.IsInstanceValid(Anchor)) NHoverTipSet.Remove(Anchor!);
            Card=null;
            Anchor=null;
        }
    }
    static readonly ConditionalWeakTable<Control,Preview> previews=new();

    static void InstallPredictions(Func<string,Type?> find)
    {
        Func<T,IReadOnlyList<IHoverTip>>? Resolve<T>(string name)
        {
            var type=AppDomain.CurrentDomain.GetAssemblies().Select(a=>a.GetType(name)).FirstOrDefault(t=>t!=null);
            var method=type?.GetMethod("GetHoverTips",[typeof(T)]);
            return method?.IsStatic==true && typeof(IReadOnlyList<IHoverTip>).IsAssignableFrom(method.ReturnType)
                ? method.CreateDelegate<Func<T,IReadOnlyList<IHoverTip>>>() : null;
        }
        cardTips=Resolve<CardModel>("RandomForeseer.InCombat.CombatCardPrediction");
        potionTips=Resolve<PotionModel>("RandomForeseer.Common.PotionPrediction");
        if(cardTips==null && potionTips==null)return;
        if(cardTips!=null && find("Ui.NSpectateHand") is {} handType)
        {
            Before(handType,"Unbind",nameof(RemovePreview));
            foreach(var name in new[]{"OnPileChanged","OnCombatStateChanged"})
                Before(handType,name,nameof(DirtyPreview));
            H.Patch(AccessTools.Method(handType,"_Process"),postfix:Hook(nameof(PredictHand)));
        }
        if(find("Ui.NSpectateWindows") is {} windows)
            foreach(var name in new[]{"ShowCard","ShowPreview"})
                H.Patch(AccessTools.Method(windows,name),transpiler:Hook(nameof(WindowTips)));
    }
    static void RemovePreview(Control __instance)
    {
        if(previews.TryGetValue(__instance,out var state))state.Clear();
        previews.Remove(__instance);
    }
    static void DirtyPreview(Control __instance)
    {
        if(previews.TryGetValue(__instance,out var state))state.Dirty=true;
    }
    static IReadOnlyList<IHoverTip> Predict(AbstractModel model)
    {
        try
        {
            if(model is CardModel card && card.IsMutable && card.Pile?.Type==PileType.Hand)
                return cardTips?.Invoke(card) ?? [];
            if(model is PotionModel potion)return potionTips?.Invoke(potion) ?? [];
        }
        catch(Exception) {}
        return [];
    }
    static IEnumerable<IHoverTip> CardPreview(CardModel model)=>model.HoverTips.Concat(Predict(model));
    static IEnumerable<IHoverTip> PotionPreview(PotionModel model)=>model.HoverTips.Concat(Predict(model));
    static IEnumerable<CodeInstruction> WindowTips(IEnumerable<CodeInstruction> code)
    {
        foreach(var op in code)
        {
            if(op.operand is MethodInfo { Name:"get_HoverTips" } m &&
                (m.DeclaringType==typeof(CardModel) || m.DeclaringType==typeof(PotionModel)))
            {
                op.opcode=OpCodes.Call;
                op.operand=AccessTools.Method(typeof(Bridge),m.DeclaringType==typeof(CardModel)?nameof(CardPreview):nameof(PotionPreview));
            }
            yield return op;
        }
    }
    static void PredictHand(Control __instance, bool ____windowed, CardModel? ____localHovered,
        CardModel? ____remoteHovered, CardModel? ____playCard, Player? ____player,
        Dictionary<CardModel,Control> ____hitboxes)
    {
        if(____windowed)return;
        var state=previews.GetOrCreateValue(__instance);
        var card=____localHovered??____remoteHovered;
        if(card==null || ____playCard!=null || ____player==null || !CombatManager.Instance.IsInProgress ||
            !__instance.IsVisibleInTree() || !____hitboxes.TryGetValue(card,out var anchor) ||
            !GodotObject.IsInstanceValid(anchor) || card.Owner!=____player)
        {
            state.Clear();
            return;
        }
        if(card!=state.Card || state.Dirty || state.Anchor!=anchor)
        {
            state.Clear();
            state.Dirty=false;
            state.Card=card;
            state.Anchor=anchor;
            state.Tips=Predict(card);
        }
        if(state.Tips is not { Count: > 0 })return;
        if(GodotObject.IsInstanceValid(state.Tooltip) && !state.Tooltip!.IsQueuedForDeletion() && state.Tooltip.IsInsideTree())return;
        state.Tooltip=NHoverTipSet.CreateAndShow(anchor,state.Tips,HoverTip.GetHoverTipAlignment(anchor));
    }
}
