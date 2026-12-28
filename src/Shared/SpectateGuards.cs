using Godot;
using HarmonyLib;
using System.Reflection;
using System.Reflection.Emit;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Models;

namespace SpireAdvisorCoop;

internal static partial class Bridge
{
    static void InstallSpectateGuards(Func<string,Type?> find)
    {
        if(find("SpectateBoard") is {} board) Before(board,"RefreshIntents",nameof(ActiveBoard));
        if(find("FoolCompat") is {} fool) Before(fool,"RebindPanel",nameof(LivePanel));
        foreach(var (type,method) in new[]{("Ui.NSpectateGridSync","ReadLocalGrid"),
            ("Ui.NSpectatePotionBelt","Fill"),("Patches.EventMirrorPatches","BeforeAncientExitTree")})
            if(find(type) is {} target && AccessTools.DeclaredMethod(target,method) is {} original)
                H.Patch(original,transpiler:Hook(nameof(GuardScreen)));
    }
    static bool ActiveBoard(CombatState? ____state, Player? ____localPlayer) =>
        ____state!=null && ____localPlayer?.Creature.CombatState==____state &&
        ____state.Players.Contains(____localPlayer) && CombatManager.Instance.IsInProgress;

    static bool LivePanel(object __0,Player __1,bool __3,ref bool __result)
    {
        __result=__3;
        if(__1.PlayerCombatState==null || Read<Control?>(__0,"_foolCombatUi") is not {} panel ||
           !GodotObject.IsInstanceValid(panel) || !panel.IsInsideTree() || panel.IsQueuedForDeletion())return false;
        return Read<Player?>(panel,"_player") is not { PlayerCombatState:null };
    }
    static Func<CardModel,bool> AllCards(Func<CardModel,bool>? filter)=>filter??(_=>true);
    static void DisconnectSignal(GodotObject? target,StringName signal,Callable action)
    {
        if(GodotObject.IsInstanceValid(target) && target!.IsConnected(signal,action))target.Disconnect(signal,action);
    }
    static IEnumerable<CodeInstruction> GuardScreen(IEnumerable<CodeInstruction> instructions,ILGenerator generator)
    {
        foreach(var op in instructions)
        {
            if(op.operand is MethodInfo { Name:"Disconnect",DeclaringType.Name:"GodotObject" })
            {
                op.opcode=OpCodes.Call;
                op.operand=AccessTools.Method(typeof(Bridge),nameof(DisconnectSignal));
            }
            yield return op;
            if(op.opcode==OpCodes.Ldfld && op.operand is FieldInfo { Name:"_filter" } field &&
                field.FieldType==typeof(Func<CardModel,bool>))
                yield return CodeInstruction.Call(typeof(Bridge),nameof(AllCards));
            if(op.operand is MethodInfo { Name:"Create",DeclaringType.Name:"NPotion" })
            {
                var present=generator.DefineLabel();
                yield return new CodeInstruction(OpCodes.Dup);
                yield return new CodeInstruction(OpCodes.Brtrue,present);
                yield return new CodeInstruction(OpCodes.Pop);
                yield return new CodeInstruction(OpCodes.Ret);
                yield return new CodeInstruction(OpCodes.Nop).WithLabels(present);
            }
        }
    }
}
