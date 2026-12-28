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
    static Control? GridTarget(NCardGrid grid, CardSelectBuilder builder,
        IReadOnlyCollection<CardModel> picked, int ordinal)
    {
        foreach(var holder in grid.CurrentlyDisplayedCardHolders){
            if(!GodotObject.IsInstanceValid(holder)||holder.IsQueuedForDeletion()||
               !holder.IsVisibleInTree()||holder.CardModel is not {} card||
               picked.Contains(card)||builder.OrdinalOf(card)!=ordinal)continue;
            var center=holder.GetGlobalTransformWithCanvas()*(holder.Size*.5f);
            if(!holder.GetViewportRect().HasPoint(center))continue;
            bool clipped=false;
            for(var parent=holder.GetParent();parent!=null;parent=parent.GetParent()){
                if(parent is Control {ClipContents:true} c &&
                   !new Rect2(Vector2.Zero,c.Size).HasPoint(c.GetGlobalTransformWithCanvas().AffineInverse()*center)){
                    clipped=true;
                    break;
                }
            }
            if(!clipped)return holder.Hitbox;
        }
        return null;
    }

    static bool LocateGridCard(LegalAction __0, CardSelectKind __1, IReadOnlyCollection<CardModel> __2,
        CardSelectBuilder? __3, object? __4, List<UiTarget> __5)
    {
        if(__0.Verb!=Verb.SelectCard||__3==null||!ReadGrid(__1)||
           __4 is not Node screen||!GodotObject.IsInstanceValid(screen)||
           screen.GetNodeOrNull<NCardGrid>("%CardGrid") is not {} grid)return true;
        if(GridTarget(grid,__3,__2,__0.Source.Index) is {} node)
            __5.Add(new UiTarget{Node=node});
        return false;
    }

    static bool ReadGrid(CardSelectKind kind)=>kind is not (CardSelectKind.Hand or CardSelectKind.HandDiscard or CardSelectKind.HandUpgrade or CardSelectKind.ChooseACard);

}
