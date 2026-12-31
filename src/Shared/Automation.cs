using HarmonyLib;
using System.Reflection;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Context;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.GameActions;
using MegaCrit.Sts2.Core.Nodes.Screens.Map;
using MegaCrit.Sts2.Core.Nodes.Screens;
using MegaCrit.Sts2.Core.Nodes.Screens.Overlays;
using MegaCrit.Sts2.Core.Runs;
using SpireAdvisor.Advisor;
using SpireAdvisor.Decisions;
using SpireAdvisor.Game;
using SpireHost.Driver;
using SpireHost.Driver.Combat;
using SpireHost.Obs.Encoding;

namespace SpireAdvisorCoop;

internal static partial class Bridge
{
    static readonly MethodInfo StepNow = AccessTools.Method(typeof(AdvisorLoop), "Step");
    static RunState? autoRun;
    static object? scannedRoom;
    static FieldInfo? swappedBoard;
    static bool localScan;
    static bool undoSent;
    static int? endedAt;
    static Player? endedPlayer;
    static int endedTurn;
    static (object? CardOrPlayer, int Slot, int Verb, object? Target, int State)? resumeOnce;

    static void InstallAutomation()
    {
        H.Patch(AccessTools.Method(typeof(AutoPlay),"Tick"),prefix:Hook(nameof(LocalTick)),transpiler:Hook(nameof(DisplayedActions)));
        H.Patch(AccessTools.Method(typeof(Assist),"Reward"),postfix:Hook(nameof(AfterReward)));
        Before(typeof(Assist), "Apply", nameof(LocalApply));
        H.Patch(AccessTools.Method(typeof(AdvisorLoop),"AssistTop"),prefix:Hook(nameof(LocalAssist)),transpiler:Hook(nameof(DisplayedActions)));
        H.Patch(StepNow, postfix:Hook(nameof(Scanned)));
        H.Patch(AccessTools.Method(typeof(CombatReadiness),"Seat"), postfix:Hook(nameof(Reconsider)));
        H.Patch(AccessTools.Method(typeof(ObsEncoder),"EncodeSeats"),transpiler:Hook(nameof(EncodePlayPhase)));
        H.Patch(AccessTools.Method(typeof(CombatManager),"SetReadyToEndTurn"),postfix:Hook(nameof(Ended)));
    }

    static IEnumerable<CodeInstruction> DisplayedActions(IEnumerable<CodeInstruction> code)
    {
        var ask=AccessTools.PropertyGetter(typeof(AdvisorLoop),nameof(AdvisorLoop.AskDecision));
        var decision=AccessTools.Field(typeof(ScanResult),nameof(ScanResult.Decision));
        foreach(var op in code)
        {
            yield return op;
            if(op.Calls(ask) || (decision!=null && op.LoadsField(decision)))
                yield return CodeInstruction.Call(typeof(Bridge),nameof(Displayed));
        }
    }

    static Decision? Displayed(Decision? d) => shown && d!=null && ReferenceEquals(d,SpireAdvisor.Entry.Loop?.AskDecision) ? TeamDecision(d) : d;

    static NRewardsScreen? proceededRewards;

    static void AfterReward(LegalAction __0, bool __result)
    {
        if (__result && __0.Verb == Verb.Proceed && Multi && OwnScreen() &&
            NMapScreen.Instance is { IsOpen:true, IsTravelEnabled:true } &&
            NOverlayStack.Instance?.Peek() is NRewardsScreen screen)
            proceededRewards = screen;
    }

    static bool ManualMapPreview(ScanResult scan) => scan.MapPeek &&
        (scan.Decision?.Kind != DecisionKind.Map || proceededRewards == null ||
         NOverlayStack.Instance?.Peek() != proceededRewards);

    static bool OwnScreen()
    {
        if (suspended || encodingPlayer!=null || RunManager.Instance.IsChangingRooms) return false;
        var peer=(viewed??watching)?.GetValue(null) as Player;
        if(peer!=null && peer.NetId!=LocalContext.NetId)return false;
        if(hand?.DeclaringType is {} view)
            swappedBoard??=AccessTools.Field(view,"_uiSwapped");
        return swappedBoard?.GetValue(null) is not true;
    }

    static void Scanned(AdvisorLoop __instance)
    {
        if (proceededRewards != null && (NMapScreen.Instance is not { IsOpen:true, IsTravelEnabled:true, IsTraveling:false } ||
            NOverlayStack.Instance?.Peek() != proceededRewards || scannedRoom != Run?.CurrentRoom || !OwnScreen()))
            proceededRewards = null;
        localScan=Multi && OwnScreen() && __instance.LastScan?.State is ScanState.Ask or ScanState.Auto;
        scannedRoom=localScan ? Run?.CurrentRoom : null;
    }

    static bool ReadyForAction(AdvisorLoop loop) =>
        loop.LastScan?.State == ScanState.Auto ||
        (want == shown && (!want || serial == Read<long>(loop, "_serial")));

    static bool LocalAssist() => !suspended && (!Multi || (OwnScreen() && localScan && SpireAdvisor.Entry.Loop is {} loop && ReadyForAction(loop)));

    static void ClearAutomation()
    {
        proceededRewards=null;
        endedPlayer=null;
        endedAt=null;
        resumeOnce=null;
        undoSent=false;
        localScan=false;
        scannedRoom=null;
    }

    static bool LocalTick(AutoPlay __instance, AdvisorLoop __0, bool __2)
    {
        if (Run is not { Players.Count:>1 } run)
        {
            if (autoRun!=null)
            {
                autoRun=null;
                ClearAutomation();
                __instance.Enabled=false;
                __instance.ResetPending();
            }
            return !suspended;
        }
        if (autoRun!=run)
        {
            autoRun=run;
            ClearAutomation();
            __instance.ResetPending();
            __0.RequestImmediateScan();
        }
        if (!OwnScreen() || run.IsGameOver || RunManager.Instance.HasRunEnded || __2)
        {
            localScan=false;
            resumeOnce=null;
            __instance.ResetPending();
            return false;
        }
        if (!localScan || scannedRoom!=run.CurrentRoom || !ReadyForAction(__0) || __0.LastScan is {} latest && ManualMapPreview(latest))
        {
            if (__instance.Enabled) __instance.ResetPending();
            return false;
        }
        if (resumeOnce is {} pendingPlay)
        {
            if (endedPlayer is not {} me || me.PlayerCombatState?.TurnNumber!=endedTurn ||
                me.Creature.CombatState==null || StateOf(me)!=pendingPlay.State)
                resumeOnce=null;
            else if (!CombatManager.Instance.IsPlayerReadyToEndTurn(me) && __0.AskReply!=null)
            {
                resumeOnce=null;
                int index=TopAction(__0);
                if (Displayed(__0.AskDecision) is {Kind:DecisionKind.Combat} d &&
                    (uint)index<(uint)d.Actions.Count && Match(d.Actions[index],pendingPlay.State)==pendingPlay)
                    __0.AssistTop();
            }
            return false;
        }
        if (__0.LastScan is { Decision.Kind:DecisionKind.Combat } scan &&
            Local(run).FirstOrDefault() is {} actor && CombatManager.Instance.IsPlayerReadyToEndTurn(actor))
        {
            var row=scan.State==ScanState.Auto ? scan.AutoIndex : TopAction(__0);
            var actions=Displayed(scan.Decision)!.Actions;
            if ((uint)row>=(uint)actions.Count || actions[row].Verb is not (Verb.PlayCard or Verb.UsePotion))
                return false;
        }
        if (__0.LastScan?.Decision?.Kind==DecisionKind.Map && Local(run).FirstOrDefault() is {} voter &&
            RunManager.Instance.MapSelectionSynchronizer.GetVote(voter)!=null)return false;
        return true;
    }

    static int TopAction(AdvisorLoop loop) =>
        loop.AskReply?["actions"] is System.Text.Json.Nodes.JsonArray {Count:>0} actions ?
            actions[0]?["row"]?.GetValue<int>() ?? -1 : -1;

    static (object?,int,int,object?,int) Match(LegalAction a,int state) =>
        (a.Source.Object,a.Source.Index,(int)a.Verb,a.Target.Object,state);

    static bool LocalApply(ref Decision __0,int __1)
    {
        if (suspended) return false;
        if (!Multi) return true;
        if (!LocalAssist() || Assist.Running || SpireAdvisor.Entry.Loop is not {} loop ||
            Run is not {} run || Local(run).FirstOrDefault() is not {} me ||
            run.CurrentRoom!=scannedRoom || run.IsGameOver || RunManager.Instance.HasRunEnded ||
            loop.LastScan is not {} scan || Displayed(scan.Decision)!=__0 || ManualMapPreview(scan) ||
            (uint)__1>=(uint)__0.Actions.Count)return false;

        var a=__0.Actions[__1];
        var kind=__0.Kind;
        var hash=loop.DecisionHash;
        var gen=loop.ScanGeneration;
        bool team=shown && scan.State==ScanState.Ask;
        var priorTeam=teamHash;
        var clock=Read<System.Diagnostics.Stopwatch>(loop,"_clock");
        StepNow.Invoke(loop,new object[]{clock.Elapsed.TotalMilliseconds});
        if (team)
        {
            if(loop.AskDecision==null || serial!=Read<long>(loop,"_serial"))return false;
            Compare(loop,loop.AskDecision,System.Environment.TickCount64);
            if(!shown || priorTeam!=teamHash)return false;
            __0=TeamDecision(loop.AskDecision);
        }
        if (gen==loop.ScanGeneration || !localScan || loop.DecisionHash!=hash ||
            Displayed(loop.LastScan?.Decision)!=__0 || __0.Kind!=kind || (uint)__1>=(uint)__0.Actions.Count ||
            Match(a,0)!=Match(__0.Actions[__1],0) || loop.LastScan is not {} fresh || ManualMapPreview(fresh))return false;
        if (loop.LastScan.State==ScanState.Auto ? loop.LastScan.AutoIndex!=__1 :
            Displayed(loop.AskDecision)!=__0 || TopAction(loop)!=__1)return false;
        if (a.Verb==Verb.Travel)
            return NMapScreen.Instance is {IsOpen:true,IsTravelEnabled:true,IsTraveling:false} &&
                RunManager.Instance.MapSelectionSynchronizer.GetVote(me)==null;
        if (a.Verb is Verb.UsePotion or Verb.DiscardPotion && a.Source.PotionOwner!=me)return false;
        if (a.Verb==Verb.PlayCard && a.Source.Card.Owner!=me)return false;
        if (kind!=DecisionKind.Combat)return true;

        var cm=CombatManager.Instance;
        if (me.PlayerCombatState is not {} pcs || !cm.IsInProgress)return false;
        if (!cm.IsPlayerReadyToEndTurn(me))
            return CombatReadiness.Seat(cm,RunManager.Instance,me,true)==NotReady.Ready;
        if (a.Verb is not (Verb.PlayCard or Verb.UsePotion) || undoSent ||
            !CombatReadiness.CanUndoEndTurn(cm,me,run.Players.Count))return false;
        int state=StateOf(me);
        if (endedAt==state)return false;
        undoSent=true;
        resumeOnce=Match(a,state);
        RunManager.Instance.ActionQueueSynchronizer.RequestEnqueue(new UndoEndPlayerTurnAction(me,pcs.TurnNumber));
        loop.RequestImmediateScan();
        return false;
    }

    static void Ended(Player __0,bool __1)
    {
        if (!Multi || __0.NetId!=LocalContext.NetId || !__1 || __0.PlayerCombatState==null)return;
        endedPlayer=__0;
        endedTurn=__0.PlayerCombatState.TurnNumber;
        endedAt=StateOf(__0);
        undoSent=false;
        resumeOnce=null;
    }

    static void Reconsider(CombatManager __0,Player __2,bool __3,ref NotReady __result)
    {
        if (!__3 || encodingPlayer!=null || __result!=NotReady.ReadyToEndTurn ||
            Run is not {Players.Count:>1} run || __2.NetId!=LocalContext.NetId ||
            !CombatReadiness.CanUndoEndTurn(__0,__2,run.Players.Count) ||
            endedPlayer!=__2 || __2.PlayerCombatState?.TurnNumber!=endedTurn ||
            endedAt==StateOf(__2))return;
        __result=NotReady.Ready;
    }

    static IEnumerable<CodeInstruction> EncodePlayPhase(IEnumerable<CodeInstruction> code)
    {
        var ready=AccessTools.Method(typeof(CombatManager),"IsPlayerReadyToEndTurn");
        foreach(var op in code)
            yield return op.Calls(ready) ? CodeInstruction.Call(typeof(Bridge),nameof(EncodedReady)).MoveLabelsFrom(op) : op;
    }

    static bool EncodedReady(CombatManager cm,Player player) =>
        cm.IsPlayerReadyToEndTurn(player) && !(encodingPlayer==null && player==endedPlayer &&
            player.NetId==LocalContext.NetId && player.PlayerCombatState?.TurnNumber==endedTurn &&
            cm.CanUnEndTurn(player));

    static int StateOf(Player p)
    {
        var h=new HashCode();
        var pcs=p.PlayerCombatState!;
        h.Add(pcs.TurnNumber); h.Add(pcs.Energy); h.Add(pcs.Stars);
        foreach(var card in pcs.Hand.Cards){h.Add(card);h.Add(card.CurrentUpgradeLevel);h.Add(card.EnergyCost.Canonical);}
        foreach(var potion in p.PotionSlots)h.Add(potion);
        if(p.Creature.CombatState is {} state)
        foreach(var c in state.Allies.Concat(state.Enemies))
        {
            if(c.IsPlayer && c!=p.Creature)continue;
            h.Add(c);h.Add(c.CurrentHp);h.Add(c.Block);h.Add(c.Monster?.NextMove);
            foreach(var power in c.Powers){h.Add(power.Id);h.Add(power.Amount);}
        }
        return h.ToHashCode();
    }
}
