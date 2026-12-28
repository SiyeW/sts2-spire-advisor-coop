using Godot;
using System.Collections;
using System.Text.Json.Nodes;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Nodes.Cards;
using MegaCrit.Sts2.Core.Nodes.Rooms;
using SpireAdvisor.Decisions;
using SpireAdvisor.Ui;
using SpireHost.Driver;

namespace SpireAdvisorCoop;
internal static partial class Bridge
{
    sealed partial class WatchSession
    {
        readonly Hud own,remote;
        readonly Label end;
        string? status,error;
        static Control? CardBounds(Control surface,CardModel card){
            if(Read<IDictionary>(surface,"_slots")[card] is not Control slot||!GodotObject.IsInstanceValid(slot))return null;
            var bounds=slot.GetNodeOrNull<Control>("AdvisorBounds");
            if(bounds==null){
                bounds=new Control{Name="AdvisorBounds",Size=NCard.defaultSize,Position=-NCard.defaultSize*.5f,
                    MouseFilter=Control.MouseFilterEnum.Ignore};
                slot.AddChild(bounds);
            }
            return bounds;
        }
        float endScale;
        void PlaceEnd(){
            var vp=layer.GetViewport().GetVisibleRect().Size;
            float scale=Math.Clamp(vp.X/1920f,.65f,1.5f);
            if(endScale!=scale){endScale=scale;end.AddThemeFontSizeOverride("font_size",(int)(22*scale));}
            end.Size=new Vector2(176,76)*scale;
            end.Position=new Vector2(vp.X-end.Size.X-68*scale,vp.Y*.70f-end.Size.Y*.5f);
        }
        void Present(Decision d,JsonObject reply){
            status=null;
            var cfg=Read<SpireAdvisor.Config>(loop,"_cfg");
            double? Metric(string key)=>reply[key]?.GetValue<double>();
            badge.Text=Bridge.Localize("观战 · ", "Watching · ")+name;
            if(d.Kind==DecisionKind.Crystal&&ranking is {Count:>0})
                badge.Text+=d.Actions[ranking[0].row].Aux==2?Bridge.Localize(" · 大占卜", " · Divine (big)"):Bridge.Localize(" · 小占卜", " · Divine (small)");
            remote.SetStatus(null);
            remote.SetModel(Bridge.Localize("观战 · ", "Watching · ")+name+"  "+reply["model"]);
            remote.SetContext(Labels.Kind(d.Kind)+" · "+name);
            remote.SetMetrics(Metric("pwin"),Metric("value"),Metric("hp_pred"),Metric("floors_pred"),Metric("infer_ms"));
            var rows=new List<HudRow>();
            var more=new List<HudRow>();
            double sum=0;
            foreach(var action in reply["actions"]!.AsArray().OrderByDescending(x=>x!["prob"]!.GetValue<double>())){
                int i=action!["row"]!.GetValue<int>();
                if((uint)i>=(uint)d.Actions.Count)continue;
                var row=new HudRow{Text=Labels.Of(d,i),Prob=action["prob"]!.GetValue<double>(),
                    Banned=action["banned"]?.GetValue<bool>()??false,DeltaLogit=action["delta_logit"]?.GetValue<double>()??0,
                    Best=ranking!.Count>0&&ranking[0].row==i};
                if(rows.Count<cfg.TopN&&(row.Best||cfg.TopP>=.999||sum<cfg.TopP)){
                    rows.Add(row);if(!row.Banned)sum+=row.Prob;
                }else if(cfg.ShowCombatExtraRows&&d.Kind==DecisionKind.Combat&&d.Actions[i].Verb is Verb.UsePotion or Verb.EndTurn)more.Add(row);
            }
            remote.SetRows(rows,more,"",$"{Localize("熵", "Entropy")} {Metric("entropy"):0.00} · {Localize("合法动作", "Legal actions")} {d.Actions.Count}");
            Size.Invoke(remote,null);
        }
    }
}
