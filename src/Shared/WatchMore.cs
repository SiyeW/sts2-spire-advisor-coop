using Godot;
using HarmonyLib;
using System.Collections;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Merchant;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Events.Custom.CrystalSphereEvent;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Nodes.Cards;
using MegaCrit.Sts2.Core.Nodes.CommonUi;
using MegaCrit.Sts2.Core.Nodes.Events;
using MegaCrit.Sts2.Core.Nodes.Events.Custom.CrystalSphere;
using MegaCrit.Sts2.Core.Nodes.RestSite;
using MegaCrit.Sts2.Core.Nodes.Rewards;
using MegaCrit.Sts2.Core.Nodes.Screens.Shops;
using MegaCrit.Sts2.Core.Rewards;
using SpireAdvisor.Decisions;
using SpireAdvisor.Game;
using SpireAdvisor.Ui;
using SpireHost.Driver;

namespace SpireAdvisorCoop;

internal static partial class Bridge
{
    sealed partial class WatchSession
    {
        CardSelectBuilder? selection;
        IReadOnlyCollection<CardModel> picked=Array.Empty<CardModel>();
        bool BuildSelection(Player p,Control ui,Decision d,SelectionPrompt prompt,string menu)
        {
            var expected=prompt.Kind switch {
                CardSelectKind.Hand or CardSelectKind.HandDiscard or CardSelectKind.HandUpgrade=>"Hand",
                CardSelectKind.ChooseACard=>"ChooseCards",
                _=>"Grid"
            };
            if(menu!=expected)return false;
            var b=new CardSelectBuilder(prompt,seats[p].ctx,frames.ClassProvider,0);
            if(b.Raw.Count==0)return false;
            if(menu=="Grid"){
                var options=Read<List<CardModel>>(ui,"_shownOptions");
                if(options.Count!=b.Raw.Count||!b.Raw.All(options.Contains))return false;
                picked=Read<HashSet<CardModel>>(ui,"_shownMarked");
            }else{
                var hits=Read<IDictionary>(ui,"_hitboxes");
                if(!b.Raw.All(hits.Contains))return false;
                picked=Array.Empty<CardModel>();
                if(menu=="Hand"){
                    var type=ui.GetType().Assembly.GetType("SpectateMod.SpectateModCode.HandSelection");
                    if(type!=null && AccessTools.Method(type,"GetMarked")?.Invoke(null,new object[]{p}) is IReadOnlyCollection<CardModel> marked)
                        picked=marked;
                }
            }
            if(picked.Any(x=>b.OrdinalOf(x)<0))return false;
            b.Build(d,picked,0);
            selection=b;
            return !b.UiConfirmOnly;
        }

        bool BuildMenu(Player p,Control ui,Decision d,SelectionPrompt? prompt)
        {
            var menu=Read<object>(ui,"_mode").ToString()!;
            if(prompt!=null)return BuildSelection(p,ui,d,prompt,menu);
            var source=Read<object?>(ui,"_source");
            switch(menu){
                case "RewardCards":
                    if(!offers.TryGetValue(p,out var offer))return false;
                    var options=Read<List<CardCreationResult>>(offer.Reward,"_cards");
                    var controls=Read<IDictionary>(ui,"_hitboxes");
                    if(options.Count==0||options.Any(c=>!controls.Contains(c.Card)))return false;
                    RoomDecisions.CardReward(offer.Reward,options,offer.Alt,new CardRewardContext(),new(),d);
                    return true;
                case "Rewards" when source is RewardsSet rewards:
                    RoomDecisions.Reward(run,rewards,new RewardContext{Set=rewards},d);
                    if(Read<Control?>(ui,"_screen")?.GetNodeOrNull<NProceedButton>("ProceedButton") is {} skip &&
                       !skip.IsEnabled && AccessTools.Property(typeof(NProceedButton),"ShowPos")?.GetValue(skip) is Vector2 pos){
                        if(AccessTools.Field(typeof(NProceedButton),"_animTween")?.GetValue(skip) is Tween tween && tween.IsValid())
                            tween.Kill();
                        skip.MouseFilter=Control.MouseFilterEnum.Ignore;
                        skip.Position=pos;
                        skip.Visible=d.Actions.Exists(a=>a.Verb==Verb.Proceed);
                    }
                    return true;
                case "Shop" when source is MerchantInventory shop:
                    if(Read<Control?>(ui,"_rug")?.GetNodeOrNull<NBackButton>("%BackButton") is {} back && !back.IsEnabled){
                        if(AccessTools.Field(typeof(NBackButton),"_moveTween")?.GetValue(back) is Tween move && move.IsValid())move.Kill();
                        back.MouseFilter=Control.MouseFilterEnum.Ignore;
                        back.Position=Read<Vector2>(back,"_showPos");
                    }
                    if(run.CurrentRoom is MegaCrit.Sts2.Core.Rooms.EventRoom){
                        if(PeerMerchant(p) is not {} fm || fm.Inventory!=shop || Read<bool>(shop,"_purchaseInFlight"))return false;
                        RoomDecisions.FakeMerchantShop(fm,new ShopContext(),d);
                        return true;
                    }
                    return RoomDecisions.Shop(p,run,shop,new ShopContext(),d)==null;
                case "Event" when source is EventModel ev:
                    return !ev.IsFinished&&RoomDecisions.Event(ev,p,new EventContext(),d);
                case "RestSite":
                    return !Read<bool>(ui,"_restChoosing")&&Read<bool>(ui,"_restChoicesShown")&&
                        RoomDecisions.Rest(run,p,new RestContext(),d);
                case "Bundles" when source!=null:
                    if(AccessTools.Property(source.GetType(),"Bundles").GetValue(source) is not IReadOnlyList<IReadOnlyList<CardModel>> bundles)return false;
                    RoomDecisions.Bundle(p,bundles,(bool)AccessTools.Property(source.GetType(),"CanSkip").GetValue(source)!,new BundleContext(),d);
                    return true;
                case "Sphere" when Read<CrystalSphereMinigame?>(ui,"_sphereGame") is {} sphere && !Read<bool>(ui,"_sphereFinished"):
                    RoomDecisions.Crystal(sphere,new CrystalContext(),d);
                    return true;
                default:return false;
            }
        }

        static IEnumerable<T> Children<T>(Node? root) where T:Control
        {
            if(root==null||!GodotObject.IsInstanceValid(root))yield break;
            foreach(var child in root.GetChildren()){
                if(child.IsQueuedForDeletion())continue;
                if(child is T t&&t.IsVisibleInTree())yield return t;
                foreach(var sub in Children<T>(child))yield return sub;
            }
        }
        Control? OtherTarget(Control ui,LegalAction a)
        {
            if(a.Verb==Verb.SelectCard&&selection is {} b){
                if(ReadGrid(b.Prompt.Kind))
                    return Read<NCardGrid?>(ui,"_grid") is {} grid?GridTarget(grid,b,picked,a.Source.Index):null;
                return CardBounds(ui,a.Source.Card);
            }
            if(last?.Kind==DecisionKind.Combat)return null;
            if(a.Verb==Verb.Skip&&selection?.Prompt.Kind is CardSelectKind.Hand or CardSelectKind.HandDiscard or CardSelectKind.HandUpgrade)return null;
            if(a.Verb==Verb.Skip)return Read<Control?>(ui,"_screen")?.GetNodeOrNull<Control>("SkipButton");
            if(a.Verb==Verb.Proceed&&last?.Kind==DecisionKind.Reward)return Read<Control?>(ui,"_screen")?.GetNodeOrNull<Control>("ProceedButton");
            if(a.Verb==Verb.Proceed&&last?.Kind==DecisionKind.Shop)return Read<Control?>(ui,"_rug")?.GetNodeOrNull<NBackButton>("%BackButton");
            if(a.Verb is not (Verb.ChooseOption or Verb.CrystalClick))return null;
            var obj=a.Source.Object;
            if(last?.Kind==DecisionKind.Event && ui is NEventOptionButton)
                return obj!=null && voteButtons.TryGetValue(obj,out var button) ? button : null;
            return last?.Kind switch{
                DecisionKind.Event=>Children<NEventOptionButton>(Read<Node?>(ui,"_eventLayout")).FirstOrDefault(b=>ReferenceEquals(b.Option,obj)),
                DecisionKind.Shop=>Children<NMerchantSlot>(Read<Node?>(ui,"_rug")).FirstOrDefault(s=>s.Entry==obj)?.Hitbox,
                DecisionKind.Reward=>Children<NRewardButton>(Read<Node?>(ui,"_rewardList")).FirstOrDefault(b=>b.Reward==obj),
                DecisionKind.Rest=>Read<List<NRestSiteButton>>(ui,"_restButtons").FirstOrDefault(b=>ReferenceEquals(b.Option,obj)),
                DecisionKind.Bundle=>Read<Control>(ui,"_bundleRow").GetChildren().OfType<Control>().Where(c=>!c.IsQueuedForDeletion()).ElementAtOrDefault(a.Source.Index),
                DecisionKind.Crystal=>Children<NCrystalSphereCell>(Read<Node?>(ui,"_sphere")).FirstOrDefault(c=>c.Entity==obj),
                _=>null
            };
        }
    }
}
