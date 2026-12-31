using MegaCrit.Sts2.Core.Models.Relics;
using MegaCrit.Sts2.Core.Models.Potions;
using MegaCrit.Sts2.Core.Multiplayer.Game;
using MegaCrit.Sts2.Core.Entities.Merchant;
using MegaCrit.Sts2.Core.Events;
using MegaCrit.Sts2.Core.GameActions.Multiplayer;
using System.Collections;
using Stopwatch = System.Diagnostics.Stopwatch;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Context;
using MegaCrit.Sts2.Core.Entities.CardRewardAlternatives;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Entities.Multiplayer;
using MegaCrit.Sts2.Core.GameActions;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Nodes;
using MegaCrit.Sts2.Core.Nodes.Events;
using MegaCrit.Sts2.Core.Nodes.Rooms;
using MegaCrit.Sts2.Core.Nodes.Screens.Map;
using MegaCrit.Sts2.Core.Nodes.Screens.TreasureRoomRelic;
using MegaCrit.Sts2.Core.Rooms;
using MegaCrit.Sts2.Core.Nodes.Screens.CardSelection;
using MegaCrit.Sts2.Core.Rewards;
using MegaCrit.Sts2.Core.Runs;
using SpireAdvisor.Advisor;
using SpireAdvisor.Decisions;
using SpireAdvisor.Game;
using SpireAdvisor.Ui;
using SpireHost.Driver;
using SpireHost.Driver.Combat;
using Environment=System.Environment;

namespace SpireAdvisorCoop;

internal static partial class Bridge
{
    [ThreadStatic] static Player? encodingPlayer;
    [ThreadStatic] static bool tracing;
    static bool watchInstalled;
    static PropertyInfo? viewed;
    static FieldInfo? hand;
    static MethodInfo? displayName;
    static WatchSession? watch;
    static long retry;
    sealed record Offer(CardReward Reward,IReadOnlyList<CardRewardAlternative> Alt);
    static readonly ConditionalWeakTable<Player,Offer> offers=new();
    static void InstallWatch()
    {
        Before(typeof(CombatReadiness),"Seat",nameof(RemoteSeat));
        Before(typeof(UiLocator),"Find",nameof(Locate));
        H.Patch(AccessTools.Method(typeof(CardRewardAlternative),"Generate"),postfix:Hook(nameof(Reward)));
        Before(typeof(AdvisorLoop),"Dispose",nameof(StopWatch));
        Before(typeof(AdvisorLoop),"RebuildUiNow",nameof(StopWatch));
#if WORKSHOP
        Before(typeof(AdvisorLoop),"Step",nameof(ScanOwnView));
#else
        Before(typeof(AdvisorLoop),"Step",nameof(ScanLocalMap));
#endif

        Before(typeof(MerchantPotionEntry),"OnTryPurchaseInternal",nameof(RememberShopPotion));
        H.Patch(AccessTools.Method(typeof(RoomDecisions),"ExtendPotions"),postfix:Hook(nameof(FilterRoomDiscards)));
        H.Patch(AccessTools.Method(typeof(MerchantInventory),"TryPurchaseEntryWithIdUnsynchronized"),
            postfix:Hook(nameof(PeerPurchase)));
        Before(typeof(EventSynchronizer),"SaveEventOptionToHistory",nameof(PeerOption));
        watchInstalled=true;
    }
    static readonly ConditionalWeakTable<PotionModel,WeakReference<object>> shopPotions=new();
    static void RememberShopPotion(MerchantPotionEntry __instance)
    {
        if(Run is {Players.Count:>1,CurrentRoom:{} room} && __instance.Model is {} potion)
            shopPotions.AddOrUpdate(potion,new(room));
    }
    static void FilterRoomDiscards(RunState __0,Player __1,Decision __2)
    {
        if(__0.Players.Count<=1 || __2.Kind is not (DecisionKind.Shop or DecisionKind.Event) ||
            __0.CurrentRoom is not {} room)return;
        var slots=__1.PotionSlots;
        bool shop=__2.Kind==DecisionKind.Shop;
        bool leaving=!shop && __2.Actions.Exists(a=>a.Verb==Verb.Proceed) &&
            !__2.Actions.Exists(a=>a.Verb==Verb.ChooseOption);
        bool spare=__1.HasOpenPotionSlots;
        bool refill=__1.Relics.Any(r=>r is DelicateFrond || (!spare && r is PetrifiedToad));
        bool noGain=!refill && (leaving || (shop && spare &&
            !__2.Actions.Exists(a=>a.Source.Object is BlitzMerchantPotionsEntry)));
        var brews=new HashSet<int>();
        foreach(var use in __2.Actions)
            if(use.Verb==Verb.UsePotion && use.Source.PotionOwner==__1 &&
                (uint)use.Source.Index<(uint)slots.Count && slots[use.Source.Index] is EntropicBrew)
                brews.Add(use.Source.Index);
        for(int i=__2.Actions.Count-1;i>=0;i--){
            var a=__2.Actions[i];
            if(a.Verb!=Verb.DiscardPotion || a.Source.PotionOwner!=__1 ||
                (uint)a.Source.Index>=(uint)slots.Count || slots[a.Source.Index] is not {} potion)continue;
            bool bought=shop && shopPotions.TryGetValue(potion,out var location) &&
                location.TryGetTarget(out var origin) && ReferenceEquals(origin,room);
            if(bought || (noGain && (brews.Count==0 || (brews.Count==1 && brews.Contains(a.Source.Index)))))
                __2.Actions.RemoveAt(i);
        }
    }
    static void PeerPurchase(MerchantInventory __instance,uint __0,Task<bool> __result)
    {
        if(watch!=null)watch.Purchase(__instance,__0,__result);
    }
    static void PeerOption(Player __0,EventOption __1)=>watch?.Option(__0,__1);
    static object? mapRoom;
    static bool ScanLocalMap(AdvisorLoop __instance)
    {
        try {
            if (!watchInstalled || Run is not { Players.Count: > 1 } run ||
                run.CurrentRoom == null || RunManager.Instance.IsChangingRooms ||
                NMapScreen.Instance is not { IsTraveling: false } map) {
                mapRoom = null;
                return true;
            }
            if (map.IsOpen) {
                mapRoom = map.IsTravelEnabled ? run.CurrentRoom : null;
                return true;
            }
            if (ReferenceEquals(mapRoom, run.CurrentRoom) &&
                __instance.AskDecision?.Kind == DecisionKind.Map &&
                viewed?.GetValue(null) is Player p && p.NetId != LocalContext.NetId &&
                run.Players.Contains(p) && !CombatManager.Instance.IsInProgress)
                return false;
        } catch (Exception e) {
            GD.PrintErr("[SpireAdvisorCoop] map observation: " + e.Message);
        }
        mapRoom = null;
        return true;
    }
    static void RemoteSeat(Player __2,ref bool __3)
    {
        if(encodingPlayer!=null && __2==encodingPlayer)__3=false;
    }
    static void Reward(CardReward __0,IReadOnlyList<CardRewardAlternative> __result)
    {
        if(__0.Player is { } p && p.NetId!=LocalContext.NetId)offers.AddOrUpdate(p,new(__0,__result));
    }
    static bool Locate(DecisionKind __0,LegalAction __1,List<UiTarget> __5)
    {
        if(!tracing || watch==null || __1.Verb==Verb.Travel)return true;
        if(__0==DecisionKind.Treasure && __1.Verb is Verb.ChooseOption or Verb.Skip)return true;
        __5.Clear();
        watch.Targets(__1,__5);
        return false;
    }
    static void StopWatch()
    {
        mapRoom=null;
        var old=watch;watch=null;
        old?.Dispose();
    }
    static bool Covered(DecisionKind? kind) =>
        MegaCrit.Sts2.Core.Nodes.Screens.Capstones.NCapstoneContainer.Instance is { InUse:true } ||
        (NMapScreen.Instance is { IsOpen:true } && kind!=DecisionKind.Map);

    static void WatchFrame(AdvisorLoop loop)
    {
        try{
            if(!watchInstalled || Run is not {Players.Count:>1} run){StopWatch();return;}
            if(watch!=null&&(watch.run!=run||watch.loop!=loop))StopWatch();
            long now=Environment.TickCount64;
            if(now<retry)return;
            if(viewed==null){
                var asm=AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(a=>a.GetName().Name=="SpectateMod");
                var t=asm?.GetType("SpectateMod.SpectateModCode.SpectateController");
                if(t==null){retry=now+3000;return;}
                viewed=t.GetProperty("Viewed");displayName=t.GetMethod("GetDisplayName");
                hand=asm!.GetType("SpectateMod.SpectateModCode.SpectateView")?.GetField("_hand",BindingFlags.Static|BindingFlags.NonPublic);
            }
            if(viewed==null || hand==null || LocalContext.NetId is not ulong me ||
                !run.Players.Any(x=>x.NetId==me) || RunManager.Instance.ActionExecutor==null)return;
            var p=viewed.GetValue(null) as Player;
            if(watch==null && run.CurrentRoom!=null)
                watch=new WatchSession(loop,run,p??run.Players.First(x=>x.NetId!=me));
            if(p==null || p.NetId==LocalContext.NetId || !run.Players.Contains(p)){
                watch?.Select(null);return;
            }
            if(watch==null)return;
            watch.Select(p);watch.Tick(now);
        }catch(Exception e){
            retry=Environment.TickCount64+10000;
            GD.PrintErr("[SpireAdvisorCoop] watch: "+e);
            StopWatch();
        }
    }

    sealed partial class WatchSession : IDisposable
    {
        public readonly AdvisorLoop loop;
        public readonly RunState run;
        readonly WatchWorker worker;
        readonly ActionExecutor executor;
        readonly FrameSource frames;
        readonly Highlighter marks,local;
        readonly PanelContainer panel;
        readonly CanvasLayer localLayer,layer;
        readonly Label badge;
        readonly Dictionary<Player,Seat> seats=new();
        sealed class Seat {
            public int flags,step;
            public ulong pendingHash;
            public object? room;
            public JsonObject? reply;
            public Decision? submitted;
            public Task<bool>? purchase;
            public int previous=-1;
            public bool invalidated;
            public readonly RunContext ctx;
            public Seat(RunState run)=>ctx=new(run,new EpisodeCounters());
        }
        Player? player;
        Control? surface;
        string name="";
        long next,fastUntil;
        long? lastHighlightTick;
        ulong hash;
        Decision? last;
        int submittedPrevious=-1;
        Task<JsonObject>? job;
        Player? requested;

        List<(int row,double prob)>? ranking;
        bool wasVisible,marksVisible;
        readonly string mode;
        public WatchSession(AdvisorLoop l,RunState r,Player first){
            loop=l;run=r;executor=RunManager.Instance.ActionExecutor;
            mode=(string?)AccessTools.Method(typeof(AdvisorLoop),"CurrentRunGameMode").Invoke(l,null)??"";
            frames=new FrameSource(Path.Combine(SpireAdvisor.Entry.ModDir,"vocab"),"v0.115.0");

            local=Read<Highlighter>(l,"_marks");
            localLayer=Read<CanvasLayer>(local,"_layer");
            panel=Read<PanelContainer>(Read<Hud>(l,"_hud"),"_panel");
            worker=new WatchWorker(Read<SpireAdvisor.Net.AdvisorClient>(loop,"_client"),Read<SpireAdvisor.Config>(loop,"_cfg"));

            marks=new Highlighter(Read<Node>(l,"_root"),Read<float>(local,"_scale"));
            layer=Read<CanvasLayer>(marks,"_layer");layer.Name="CoopWatchHighlights";layer.Layer=90;
            own=Read<Hud>(l,"_hud");
            remote=new Hud(Read<Node>(l,"_root"),Read<float>(local,"_scale"),own.Position,false,own.Detailed,own.Collapsed);
            var cfg=Read<SpireAdvisor.Config>(l,"_cfg");
            remote.SetKeysHint(cfg.DetailKey,cfg.ToggleKey,cfg.SettingsKey);
            remote.OpenSettings=()=>own.OpenSettings?.Invoke();
            remote.CollapsedChanged=v=>own.SetCollapsed(v,true);
            remote.DetailToggled=()=>{if(own.Detailed!=remote.Detailed){own.ToggleDetail();own.DetailToggled?.Invoke();}};
            var mini=Read<HBoxContainer>(remote,"_miniBar");
            badge=new Label{Name="WatchAdvice",MouseFilter=Control.MouseFilterEnum.Ignore};
            badge.AddThemeFontSizeOverride("font_size",15);
            badge.AddThemeColorOverride("font_color",Hud.Gold);
            mini.AddChild(badge);mini.MoveChild(badge,0);
            Read<CanvasLayer>(remote,"_layer").Layer=91;
            end=new Label{Name="WatchedEndTurn",Text=Bridge.Localize("队友结束回合", "End Turn"),Visible=false,MouseFilter=Control.MouseFilterEnum.Ignore,
                HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center};
            end.AddThemeStyleboxOverride("normal",new StyleBoxFlat{BgColor=new Color(.04f,.12f,.17f,.95f)});
            layer.AddChild(end);
            layer.Visible=false;
            executor.BeforeActionExecuted+=Observe;

            requested=first;seats[first]=new Seat(run);
#if !WORKSHOP
            job=worker.Send(new {role=first.Character.Id.Entry,mode});
#endif
        }
        public void Dispose(){
            executor.BeforeActionExecuted-=Observe;

            worker.Dispose();Select(null);remote.Dispose();marks.Dispose();
        }
        public void Select(Player? p){
            if(p==player)return;
            if(player==null){wasVisible=panel.Visible;marksVisible=localLayer.Visible;}
#if WORKSHOP
            worker.Switch();
            if(p==null)loop.RequestImmediateScan();
#endif
            player=p;Clear();next=0;lastHighlightTick=null;
            fastUntil=Environment.TickCount64+250;
            if(p==null){
                remote.SetVisible(false);layer.Visible=false;
                if(GodotObject.IsInstanceValid(panel))panel.Visible=wasVisible;
                if(GodotObject.IsInstanceValid(localLayer))localLayer.Visible=marksVisible;
                return;
            }
            name=displayName?.Invoke(null,new object[]{p})?.ToString()??p.Character.Id.Entry;
            if(!seats.ContainsKey(p))seats[p]=new Seat(run);
            remote.SetCollapsed(own.Collapsed);
            if(remote.Detailed!=own.Detailed)remote.ToggleDetail();
            Read<PanelContainer>(remote,"_panel").Position=own.Position;
            remote.SetVisible(true);
            Status(Bridge.Localize("正在读取", "Reading state"));
        }
        void Status(string text){
            if(status==text&&badge.Text.StartsWith(Bridge.Localize("观战 · ", "Watching · ")+name+" "))return;
            status=text;
            end.Visible=false;
            badge.Text=Bridge.Localize("观战 · ", "Watching · ")+name+" "+text;
            remote.SetModel(Bridge.Localize("观战 · ", "Watching · ")+name);
            remote.SetStatus(text);
            remote.SetMetrics(null,null,null,null,null);
            remote.SetContext("");
            remote.ClearRows();
            Size.Invoke(remote,null);
        }
        void Clear(){
            hash=0;last=null;ranking=null;surface=null;marks.Clear();
        }
        public void Pause(){
            Select(null);
            foreach(var seat in seats.Values){
                seat.invalidated=true; seat.reply=null; seat.previous=-1; seat.submitted=null;seat.purchase=null;
            }
        }
        public void Wake(long now){
            next=0;
            fastUntil=now+250;
        }
        public void Purchase(MerchantInventory inventory,uint id,Task<bool> result){
            foreach(var (owner,seat) in seats){
                if(seat.submitted is not {Kind:DecisionKind.Shop} d || !ReferenceEquals(seat.room,run.CurrentRoom))continue;
                int row=d.Actions.FindIndex(a=>a.Verb==Verb.ChooseOption && a.Source.Object is MerchantEntry e &&
                    e.Player==owner && e.Id==id && inventory.AllEntries.Contains(e));
                if(row<0)continue;
                seat.previous=seat.purchase==null?row:-1;
                seat.purchase=result;
                return;
            }
        }
        public void Option(Player owner,EventOption option){
            if(!seats.TryGetValue(owner,out var seat)||seat.submitted is not {Kind:DecisionKind.Event} d)return;
            seat.previous=d.Actions.FindIndex(a=>a.Verb==Verb.ChooseOption && ReferenceEquals(a.Source.Object,option));
            seat.submitted=null;
        }
        void Observe(GameAction action){

            foreach(var (owner,seat) in seats){
                if(owner.NetId!=action.OwnerId)continue;
                seat.reply=null;
                seat.invalidated=true;
                seat.previous=-1;
                var decision=seat.submitted;
                seat.submitted=null;
                if(decision==null)return;
                if(action is UsePotionAction use){
                    seat.previous=decision.Actions.FindIndex(a=>a.Verb==Verb.UsePotion && a.Source.Index==use.PotionIndex &&
                        (a.Target.IsNone || a.Target.Object==owner.Creature.CombatState?.GetCreature(use.TargetId)));
                    return;
                }
                if(action is DiscardPotionGameAction discard){
                    if(AccessTools.Field(typeof(DiscardPotionGameAction),"_potionSlotIndex")?.GetValue(discard) is IConvertible slot)
                        seat.previous=decision.Actions.FindIndex(a=>a.Verb==Verb.DiscardPotion && a.Source.Index==slot.ToInt32(null));
                    return;
                }
                if(action is not PlayCardAction play)return;
                try{
                    var card=play.NetCombatCard.ToCardModel();
                    seat.previous=decision.Actions.FindIndex(a=>a.Verb==Verb.PlayCard&&a.Source.Object==card&&
                        (a.Target.IsNone||a.Target.Object==play.Target));
                }catch{seat.previous=-1;}
                return;
            }
        }
        Control? Mirror=>NRun.Instance?.GlobalUi?.GetNodeOrNull<Control>("SpectateRunUi");
        public void Targets(LegalAction a,List<UiTarget> dest){
            if(surface==null)return;
            Control? node=null;
            if(a.Verb is Verb.PlayCard or Verb.PickOfferCard){
                node=CardBounds(surface,a.Source.Card);
            }else if(a.Verb==Verb.EndTurn){
                node=end;
            }else if(a.Verb==Verb.ChooseOption&&last?.Kind==DecisionKind.CardReward){
                var alt=Read<Control?>(surface,"_alternativeRow");
                node=alt?.GetChildren().OfType<NCardRewardAlternativeButton>().Where(b=>!b.IsQueuedForDeletion()).ElementAtOrDefault(a.Source.Index);
            }else if(a.Verb is Verb.UsePotion or Verb.DiscardPotion && Mirror is {} ui &&
                Read<Control?>(ui,"_potionBelt") is {} belt && Read<Player?>(belt,"_player")==player){
                var holders=Read<IList>(belt,"_holders");
                if((uint)a.Source.Index<(uint)holders.Count)node=holders[a.Source.Index] as Control;
            }
            else node=OtherTarget(surface,a);
            if(node!=null && GodotObject.IsInstanceValid(node))dest.Add(new UiTarget{Node=node});
            if(a.Verb==Verb.CrystalClick&&ranking is {Count:>0}&&last is {} current&&
                current.Actions[ranking[0].row].Source.Object==a.Source.Object&&current.Actions[ranking[0].row].Aux==a.Aux&&
                Read<Control?>(surface,"_sphere") is {} sphere&&
                Read<Control?>(sphere,a.Aux==2?"_bigDivinationButton":"_smallDivinationButton") is {} tool&&
                GodotObject.IsInstanceValid(tool)&&tool.IsVisibleInTree())
                dest.Add(new UiTarget{Node=tool});
            if(last?.Kind==DecisionKind.Combat && !a.Target.IsNone && NCombatRoom.Instance?.GetCreatureNode(a.Target.Creature)?.Hitbox is {} target)
                dest.Add(new UiTarget{Node=target,Role=1});
        }
        readonly Dictionary<object,NEventOptionButton> voteButtons=new(ReferenceEqualityComparer.Instance);
        bool SharedEvent(Player p,Decision d,out Control? ui){
            ui=null;
            var rm=RunManager.Instance;
            if(rm.IsChangingRooms || NRun.Instance?.EventRoom?.Layout is not {} layout ||
               !layout.IsVisibleInTree() || !rm.EventSynchronizer.IsShared)return false;
            var me=run.Players.FirstOrDefault(x=>x.NetId==LocalContext.NetId);
            if(me==null)return false;
            var localEvent=rm.EventSynchronizer.GetEventForPlayer(me);
            var peerEvent=rm.EventSynchronizer.GetEventForPlayer(p);
            var localOptions=localEvent.CurrentOptions;
            var peerOptions=peerEvent.CurrentOptions;
            if(localEvent.IsFinished || peerEvent.IsFinished || localEvent.Id!=peerEvent.Id ||
               localOptions.Count==0 || localOptions.Count!=peerOptions.Count)return false;
            var buttons=Children<NEventOptionButton>(layout).ToList();
            for(int i=0;i<peerOptions.Count;i++){
                if(localOptions[i].TextKey!=peerOptions[i].TextKey)return false;
                var button=buttons.FirstOrDefault(b=>ReferenceEquals(b.Option,localOptions[i]));
                if(button==null)return false;
                voteButtons[peerOptions[i]]=button;
                ui??=button;
            }
            return RoomDecisions.Event(peerEvent,p,new EventContext(),d);
        }
        Decision? Build(Player p, out Control? ui){
            voteButtons.Clear();
            ui=null;
            var d=new Decision();
            selection=null;
            picked=Array.Empty<CardModel>();
            var prompt=CurrentPrompt(p);
            var screen=RunManager.Instance.InputSynchronizer?.GetScreenType(p.NetId);
            if(screen==NetScreenType.Map){
                if(NMapScreen.Instance is not { IsOpen:true, IsTravelEnabled:true, IsTraveling:false } map ||
                   RunManager.Instance.IsChangingRooms || !RoomDecisions.Map(run,new MapContext(),d))return null;
                ui=map;
            }else if(screen==NetScreenType.SharedRelicPicking ||
                     (run.CurrentRoom is TreasureRoom && screen is NetScreenType.Room or NetScreenType.None)){
                if(run.CurrentRoom is not TreasureRoom room || RunManager.Instance.IsChangingRooms ||
                   NRun.Instance?.TreasureRoom is not {} chest || !chest.IsVisibleInTree() ||
                   !Read<bool>(chest,"_isRelicCollectionOpen") ||
                   RunManager.Instance.TreasureRoomRelicSynchronizer.CurrentRelics is not {Count:>0} relics)return null;
                var collection=Read<NTreasureRoomRelicCollection>(chest,"_relicCollection");
                var holders=collection.HoldersInUse;
                if(!collection.IsVisibleInTree() || holders.Count!=relics.Count)return null;
                for(int i=0;i<holders.Count;i++)
                    if(!holders[i].IsVisibleInTree() || holders[i].Relic?.Model!=relics[i])return null;
                RoomDecisions.Treasure(room,TreasurePhase.Relic,relics,false,new TreasureContext(),d);
                if(!chest.ProceedButton.IsSkip || !chest.ProceedButton.IsEnabled)
                    d.Actions.RemoveAll(a=>a.Verb==Verb.Skip);
                ui=collection;
            }else if(Mirror is {} root&&Read<Control?>(root,"_mirror") is {} mirror&&mirror.IsVisibleInTree()&&
               !Equals(Read<object>(mirror,"_mode")?.ToString(),"None")){
                if(Read<Player?>(mirror,"_player")!=p||!BuildMenu(p,mirror,d,prompt))return null;
                ui=mirror;
            }else if(run.CurrentRoom is EventRoom && !CombatManager.Instance.IsInProgress &&
                     screen is NetScreenType.Room or NetScreenType.None){
                if(prompt!=null||!SharedEvent(p,d,out ui))return null;
            }else{
                if(hand?.GetValue(null) is not Control h||!GodotObject.IsInstanceValid(h)||!h.IsVisibleInTree()||
                   Read<Player?>(h,"_player")!=p||!CombatManager.Instance.IsInProgress)return null;
                ui=h;
                if(prompt!=null){
                    if(!BuildSelection(p,h,d,prompt,"Hand"))return null;
                }else{
                    var c=new CombatContext();
                    if(CombatDecision.Enumerate(CombatManager.Instance,RunManager.Instance,p,c,
                       d.Reset(DecisionKind.Combat,null,0,0,c))!=NotReady.Ready)return null;
                }
            }
            d.Episode=seats[p].ctx;
            if(d.Kind is DecisionKind.Shop or DecisionKind.Reward or DecisionKind.Event or DecisionKind.Rest or DecisionKind.Treasure)
                RoomDecisions.ExtendPotions(run,p,d);
            WinHistory.Fill(run,d.Episode.Counters);
            return d.SealForTest(false);
        }
        void AdvanceHighlights(long timestamp){
            var seconds=lastHighlightTick is long previous
                ? (timestamp-previous)/(double)Stopwatch.Frequency : 0.0;
            lastHighlightTick=timestamp;
            marks.Update(seconds);
        }
        public void Tick(long now){
            Refresh(now);
            if(Covered(last?.Kind))layer.Visible=false;
        }
        void Refresh(long now){
            var p=player!;
            localLayer.Visible=false;panel.Visible=false;
            int topK=Read<SpireAdvisor.Config>(loop,"_cfg").HighlightTopK;
            if(remote.Detailed!=own.Detailed)remote.ToggleDetail();
            var settingsOpen=Read<SettingsPanel>(loop,"_settings").Visible;
            remote.SetVisible(own.Visible&&!settingsOpen);
            layer.Visible=local.Enabled && topK>0 && !settingsOpen;
            if(end.Visible)PlaceEnd();
            if(!layer.Visible && !remote.Visible){lastHighlightTick=null;if(last!=null)Clear();return;}
            AdvanceHighlights(Stopwatch.GetTimestamp());
            if(now<next && job?.IsCompleted!=true)return;
            next=now+(CombatManager.Instance.IsInProgress ? 50 : 100);
            var seat=seats[p];
            var role=p.Character.Id.Entry;
#if WORKSHOP
            if(worker.ConnectionChanged()){
                Clear();
                foreach(var cached in seats.Values){
                    cached.reply=null;cached.invalidated=true;cached.flags=0;
                    cached.previous=-1;cached.submitted=null;cached.purchase=null;
                }
                Status(Bridge.Localize("等待推理服务", "Waiting for server"));
            }
            if(!worker.Online)return;
#endif
            if(job is {IsCompleted:true} done){
                job=null;
#if WORKSHOP
                if(done.IsCanceled) return;
                if(done.IsFaulted){
                    var failure=done.Exception!.GetBaseException();
                    if(requested!=p){next=0;return;}
                    Status(failure.Message);
                    next=now+1200;return;
                }
#endif
                var result=done.GetAwaiter().GetResult();
                var origin=seats[requested!];
                if(result["flags"]!=null)origin.flags=result["flags"]!.GetValue<int>();
                else if(!origin.invalidated && result["step"]!.GetValue<int>()==origin.step &&
                    result["role"]!.ToString()==requested!.Character.Id.Entry)origin.reply=result;
            }
            if(seat.flags==0){
#if WORKSHOP
                seat.flags=Read<FrameSource>(loop,"_frames").CurrentResetFlags;
                next=0;
#else
                if(job==null){requested=p;job=worker.Send(new{role,mode});}
#endif
                Status(Bridge.Localize("加载模型", "Loading model"));return;
            }
            Decision? dec;
            byte[]? bytes=null;
            Control? ui;
            var old=LocalContext.NetId;
            try{
                encodingPlayer=p;
                frames.SetResetFlags(seat.flags);
                dec=Build(p,out ui);
                if(dec!=null&&dec.Actions.Count>0){
                    bytes=frames.Encode(dec,1,seat.step+1,0);
                }
            }catch(Exception ex){
                if(error!=ex.Message){GD.PrintErr("[SpireAdvisorCoop] skipped watch frame: "+ex);error=ex.Message;}
                Clear();Status(Bridge.Localize("画面数据暂不可用", "Screen data unavailable"));next=now+500;return;
            }finally{encodingPlayer=null;if(LocalContext.NetId!=old)LocalContext.NetId=old;}
            if(bytes==null||dec==null){
                if(surface!=null)Clear();
                if(now<fastUntil)next=now+16;
                Status(Bridge.Localize("等待可用动作", "Waiting for actions"));return;
            }
            ulong current=FrameSource.ContentHash(bytes);
            if(current!=hash||surface!=ui||seat.invalidated||!ReferenceEquals(seat.room,run.CurrentRoom)){
                hash=current;surface=ui;ranking=null;marks.Clear();
            }
            if(ranking==null && seat.reply is {} response && seat.pendingHash==current &&
                ReferenceEquals(seat.room,run.CurrentRoom)){
                ranking=response["actions"]!.AsArray().Where(x=>x!["banned"]?.GetValue<bool>()!=true)
                  .Select(x=>(row:x!["row"]!.GetValue<int>(),prob:x["prob"]!.GetValue<double>()))
                  .Where(x=>(uint)x.row<(uint)dec.Actions.Count&&double.IsFinite(x.prob))
                  .OrderByDescending(x=>x.prob).ToList();
                Present(dec,response);
            }
            if(ranking==null){
                Status(Bridge.Localize("计算中", "Calculating"));
                if(job!=null)return;
#if WORKSHOP
                if(!worker.Ready(now)){next=now+16;return;}
#endif
                int prev=ReferenceEquals(seat.room,run.CurrentRoom) &&
                    (seat.purchase==null || (seat.purchase.IsCompletedSuccessfully && seat.purchase.Result))?seat.previous:-1;
                seat.purchase=null;
                submittedPrevious=prev;
                seat.previous=-1;seat.submitted=dec;
                seat.pendingHash=current;seat.reply=null;seat.invalidated=false;seat.room=run.CurrentRoom;
                requested=p;last=dec;
#if WORKSHOP
                job=worker.Infer(role,mode,p.NetId,++seat.step,prev,seat.flags,bytes);
#else
                job=worker.Send(new{role,mode,seat=p.NetId.ToString(),step=++seat.step,prev,flags=seat.flags,data=bytes});
#endif
                return;
            }
            if(ranking.Count==0){Status(Bridge.Localize("无推荐", "No recommendations"));return;}
            last=dec;
            if(!local.Enabled||topK<=0){marks.Clear();end.Visible=false;return;}
            var shown=ranking.Take(topK).ToList();
            end.Visible=shown.Any(x=>dec.Actions[x.row].Verb==Verb.EndTurn);
            if(end.Visible)PlaceEnd();
            try{tracing=true;marks.Set(dec.Kind,dec.Actions,selection?.Prompt.Kind??default,picked,selection,shown,false);}
            finally{tracing=false;}
        }
    }
}
