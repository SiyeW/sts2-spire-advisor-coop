using System.Collections;
using System.Reflection;
using System.Reflection.Emit;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Assets;
using MegaCrit.Sts2.Core.Entities.Merchant;
using MegaCrit.Sts2.Core.Entities.Multiplayer;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Models.Events;
using MegaCrit.Sts2.Core.Nodes;
using MegaCrit.Sts2.Core.Nodes.Events.Custom;
using MegaCrit.Sts2.Core.Nodes.Screens.Shops;
using MegaCrit.Sts2.Core.Nodes.Screens;
using MegaCrit.Sts2.Core.Nodes.Screens.Map;
using MegaCrit.Sts2.Core.Rooms;
using MegaCrit.Sts2.Core.Runs;

namespace SpireAdvisorCoop;

internal static partial class Bridge
{
    static bool spectateChecked;
    static FieldInfo? rugs;
    static PropertyInfo? watching;
    const int DeckMode = 127;

    static void InstallSpectateSupport()
    {
        if (spectateChecked || !Multi) return;
        spectateChecked = true;
        var assembly = AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(a => a.GetName().Name == "SpectateMod");
        if (assembly == null) return;
        try
        {
            Type? Find(string n) => assembly.GetType("SpectateMod.SpectateModCode." + n);
            var mirror = Find("Ui.NSpectateScreenMirror");
            var controller = Find("SpectateController");
            var shop = Find("ShopState");
            if (mirror == null || controller == null || shop == null) return;
            watching = controller.GetProperty("Viewed");
            var query = AccessTools.DeclaredMethod(mirror,"WhatIsUp",new[]{typeof(Player)});
            if (query != null && shop.GetMethod("HasReport") == null)
            {
                var mode = mirror.GetNestedType("Mode",BindingFlags.NonPublic);
                if (mode?.IsEnum == true && !Enum.GetNames(mode).Contains("Deck") &&
                    query.ReturnType == typeof(ValueTuple<,>).MakeGenericType(mode,typeof(object)))
                {
                    Before(mirror,"OpenScreen",nameof(OpenPeerDeck));
                    H.Patch(query, prefix:new HarmonyMethod(AccessTools.Method(typeof(Bridge),nameof(PeerScreen)).MakeGenericMethod(mode)),
                        finalizer:Hook(nameof(ScreenError)));
                    Before(mirror,"CloseScreen",nameof(HideClosingScreen));
                }
                rugs = AccessTools.DeclaredField(shop,"rugs");
                if (rugs != null)
                {
                    Before(mirror,"OpenShop",nameof(PeerShop));
                    Before(mirror,"OpenRug",nameof(OpenFakeShop));
                    H.Patch(AccessTools.Method(mirror,"HideOurs"),postfix:Hook(nameof(HideFakeShop)));
                    H.Patch(AccessTools.Method(mirror,"FillShop"),transpiler:Hook(nameof(KeepBlitzSlots)));
                }
                Before(mirror,"HasLocalChoice",nameof(SharedMapChoice));
                Before(Find("Ui.NSpectateRunUi")!,"CloseMapWhileWatching",nameof(KeepMap));
                foreach (var method in new[]{"CanSpectate","StopWatchingPlayersOnMap"})
                    H.Patch(AccessTools.Method(controller,method),transpiler:Hook(nameof(MapCheck)));
                InstallSpectateGuards(Find);
            }
            if (Find("Ui.SpectatePredictions") == null) InstallPredictions(Find);
        }
        catch (Exception e) { GD.PrintErr("[SpireAdvisorCoop] Co-op Spectate: " + e); }
    }

    static NetScreenType ScreenOf(Player p) =>
        RunManager.Instance.InputSynchronizer?.GetScreenType(p.NetId) ?? NetScreenType.None;

    static bool SharedMap => NMapScreen.Instance is { IsOpen:true, IsTraveling:false };
    static bool MapUnavailable(Player p) => ScreenOf(p) == NetScreenType.Map && !SharedMap;
    static bool KeepMap() => !SharedMap || watching?.GetValue(null) is not Player p || ScreenOf(p) != NetScreenType.Map;
    static bool SharedMapChoice(ref bool __result)
    {
        if (KeepMap()) return true;
        __result=false;
        return false;
    }
    static IEnumerable<CodeInstruction> MapCheck(IEnumerable<CodeInstruction> instructions)
    {
        foreach (var op in instructions)
        {
            if (op.operand is MethodInfo { Name:"IsOnMap",DeclaringType.Name:"SpectateController" })
                op.operand=AccessTools.Method(typeof(Bridge),nameof(MapUnavailable));
            yield return op;
        }
    }

    sealed class ScreenRetry { public long Next; public Player? Owner; public object? Room; }
    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<object,ScreenRetry> retries = new();
    static bool PeerScreen<T>(object __instance, Player __0, ref (T,object?) __result) where T:struct,Enum
    {
        var screen=ScreenOf(__0);
        if(screen==NetScreenType.Map){__result=default;return false;}
        if(screen==NetScreenType.DeckView)
        {
            __result=((T)Enum.ToObject(typeof(T),DeckMode),__0);
            return false;
        }
        if(retries.TryGetValue(__instance,out var retry) && retry.Owner==__0 &&
            ReferenceEquals(retry.Room,Run?.CurrentRoom) && System.Environment.TickCount64<retry.Next)
        { __result=default;return false; }
        return true;
    }
    static Exception? ScreenError(object __instance,Player __0,Exception? __exception)
    {
        if (__exception == null) return null;
        var retry=retries.GetOrCreateValue(__instance);
        var now=System.Environment.TickCount64;
        if(now-retry.Next>30000 || retry.Next==0) GD.PrintErr("[SpireAdvisorCoop] Screen: "+__exception.Message);
        retry.Next=now+500;retry.Owner=__0;retry.Room=Run?.CurrentRoom;
        return null;
    }
    static void HideClosingScreen(object __instance)
    {
        if(Read<Control?>(__instance,"_screen") is {} screen && GodotObject.IsInstanceValid(screen))screen.Hide();
    }
    static bool OpenPeerDeck(Control __instance)
    {
        if (Convert.ToInt32(Read<object>(__instance,"_mode"))!=DeckMode) return true;
        var path=(string)AccessTools.Property(typeof(NDeckViewScreen),"ScenePath").GetValue(null)!;
        var deck=PreloadManager.Cache.GetScene(path).Instantiate<NDeckViewScreen>();
        deck.Name="MirrorDeck";
        Write(deck,"_player",Read<Player>(__instance,"_player"));
        deck.Visible=true;
        Write(__instance,"_screen",deck);
        __instance.AddChild(deck);
        var back=Read<Control>(deck,"_backButton");
        AccessTools.Method(back.GetType(),"Disable",Type.EmptyTypes)?.Invoke(back,null);
        back.Hide();
        back.ProcessMode=Node.ProcessModeEnum.Disabled;
        Read<Control>(deck,"_grid").SetBlockSignals(true);
        return false;
    }

    static FakeMerchant? PeerMerchant(Player player)
    {
        var rm=RunManager.Instance;
        if (Run?.CurrentRoom is not EventRoom || rm.IsChangingRooms ||
            NRun.Instance?.EventRoom?.CustomEventNode is not NFakeMerchant ||
            MegaCrit.Sts2.Core.Combat.CombatManager.Instance.IsInProgress) return null;
        return rm.EventSynchronizer.GetEventForPlayer(player) is FakeMerchant { StartedFight:false, Inventory:not null } fm ? fm : null;
    }

    static bool OpenFakeShop(Control __instance)
    {
        if (Read<Player?>(__instance,"_player") is not {} player ||
            PeerMerchant(player) is not {} fm || !ReferenceEquals(fm.Inventory,Read<object>(__instance,"_source")) ||
            NRun.Instance?.EventRoom?.CustomEventNode is not NFakeMerchant room) return true;
        var rug=PreloadManager.Cache.GetScene(room.Inventory.SceneFilePath).Instantiate<NMerchantInventory>();
        rug.Name="MirrorMerchantInventory";
        __instance.AddChild(rug);
        NGame.Instance?.SetScreenShakeTarget(room);
        Write(__instance,"_screen",rug);
        Write(__instance,"_rug",rug);
        rug.Initialize(fm.Inventory,FakeMerchant.Dialogue);
        Write(__instance,"_shopEntries",fm.Inventory.AllEntries.ToList());
        var slots=rug.GetNode<Control>("%SlotsContainer");
        slots.Position=new Vector2(slots.Position.X,80f);
        rug.GetNode<ColorRect>("Backstop").Modulate=new Color(1,1,1,.8f);
        rug.MouseFilter=Control.MouseFilterEnum.Stop;
        return false;
    }

    static void HideFakeShop(Control __instance,bool __0)
    {
        if(!__0 || Read<bool>(__instance,"_windowed") ||
           NRun.Instance?.EventRoom?.CustomEventNode is not NFakeMerchant room ||
           room.Inventory is not {} local || !GodotObject.IsInstanceValid(local))return;
        var hidden=Read<Dictionary<CanvasItem,Color>>(__instance,"_hidden");
        if(hidden.TryAdd(local,local.Modulate))local.Modulate=Colors.Transparent;
    }

    static bool PeerShop(Player __0,ref MerchantInventory? __result)
    {
        if(Run is not {} run || ScreenOf(__0) is not (NetScreenType.None or NetScreenType.Room)) return false;
        if(run.CurrentRoom is EventRoom){
            __result=PeerMerchant(__0)?.Inventory;
            return false;
        }
        if(run.CurrentRoom is not MerchantRoom)return false;
        if(rugs?.GetValue(null) is not IDictionary reports) return true;
        if(reports[__0.NetId] is {} report && report.GetType().GetProperty("Open")?.GetValue(report) is not true)
            return false;
        var sync=RunManager.Instance.MerchantSynchronizer;
        int index=run.GetPlayerSlotIndex(__0);
        if(sync!=null && index>=0 && index<Read<ICollection>(sync,"_inventories").Count)
            __result=sync.GetInventoryFor(__0);
        return false;
    }
    static int SoldIndex(List<MerchantEntry> entries, MerchantEntry entry) =>
        entry is BlitzMerchantEntry ? -1 : entries.IndexOf(entry);
    static IEnumerable<CodeInstruction> KeepBlitzSlots(IEnumerable<CodeInstruction> instructions)
    {
        foreach(var op in instructions)
        {
            if(op.operand is MethodInfo { Name:"IndexOf" } method && method.DeclaringType==typeof(List<MerchantEntry>))
            {
                op.opcode=OpCodes.Call;
                op.operand=AccessTools.Method(typeof(Bridge),nameof(SoldIndex));
            }
            yield return op;
        }
    }
}
