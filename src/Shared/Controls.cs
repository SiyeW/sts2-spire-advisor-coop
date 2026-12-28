using SpireAdvisor.Decisions;
using Godot;
using HarmonyLib;
using SpireAdvisor.Advisor;
using SpireAdvisor.Net;
using SpireAdvisor.Ui;
using Entry = SpireAdvisor.Entry;

namespace SpireAdvisorCoop;
internal static partial class Bridge
{
#if WORKSHOP
    static bool suspended;
    static Button? pauseButton;
#else
    static bool suspended, unloaded;
    static Button? pauseButton, unloadButton;
#endif
    static readonly System.Reflection.MethodInfo ResetDecision = AccessTools.Method(typeof(AdvisorLoop),"ResetRunState");
    static void InstallControls()
    {
        Before(typeof(AdvisorLoop),"Step",nameof(AllowAdvice));
        Before(typeof(AdvisorLoop),"Render",nameof(AllowAdvice));
        Before(typeof(AdvisorLoop),"RefreshMarks",nameof(AllowAdvice));
        Before(typeof(AdvisorLoop),"RequestSelectModel",nameof(AllowAdvice));
    }
    static bool AllowAdvice() => !suspended;
    static void Controls(SettingsPanel settings)
    {
        var panel=Read<PanelContainer>(settings,"_panel");
        if (!GodotObject.IsInstanceValid(pauseButton) || !panel.IsAncestorOf(pauseButton!)){
            var restart=panel.FindChildren("*","Button",true,false).OfType<Button>()
                .FirstOrDefault(b=>b.Text.Contains("重启服务")||b.Text.Contains("Restart")&&b.Text.Contains("🔄"));
            if(restart?.GetParent() is not Control row)return;
            Button Add(string name,Action action){
                var b=(Button)AccessTools.Method(typeof(SettingsPanel),"MakeButton")
                    .Invoke(settings,[row,"",12,new Color(1,1,1,.06f),new Color(Hud.Gold,.55f),Hud.Cream])!;
                b.Name=name;
                b.Pressed+=action;
                return b;
            }
            pauseButton=Add("CoopPause",()=>SetPower(!suspended,false));
#if !WORKSHOP
            unloadButton=Add("CoopUnload",()=>SetPower(true,true));
#endif
        }
        RefreshControls();
    }
    static void RefreshControls(){
#if WORKSHOP
        if(!GodotObject.IsInstanceValid(pauseButton))return;
#else
        if(!GodotObject.IsInstanceValid(pauseButton)||!GodotObject.IsInstanceValid(unloadButton))return;
#endif
        bool zh=Labels.Chinese;
        pauseButton!.Text=suspended?(zh?"恢复推理":"Resume"):(zh?"暂停推理":"Pause");
#if !WORKSHOP
        unloadButton!.Text=unloaded?(zh?"已卸载":"Unloaded"):(zh?"卸载模型":"Unload");
        unloadButton.Disabled=unloaded||SpireAdvisor.Entry.Server==null||!Entry.Config.AutoManageServer;
#endif
    }
    static void Invalidate(AdvisorLoop loop)
    {
        Forget();
        Write(loop,"_serial",Read<long>(loop,"_serial")+1);
        var client=Read<AdvisorClient>(loop,"_client");
        lock(Read<object>(client,"_lock")){
            Write(client,"_pending",null);
            var queue=Read<Queue<Request>>(client,"_controlQueue");
            for(int i=queue.Count;i>0;i--){ var r=queue.Dequeue(); if(r.Header["op"]?.ToString()!="infer")queue.Enqueue(r); }
        }
        ResetDecision.Invoke(loop,null);
        Read<Highlighter>(loop,"_marks").Clear();
        var h=Read<Hud>(loop,"_hud");
        h.ClearRows();h.SetContext("");h.SetMetrics(null,null,null,null,null);h.SetQuickActions(null);
        h.SetStatus(suspended?(Labels.Chinese?"推理已暂停":"Paused"):null);
        loop.RequestImmediateScan();
    }
    static void SetPower(bool pause,bool unload)
    {
        if(Entry.Loop is not {} loop)return;
#if !WORKSHOP
        if(unload && (unloaded||Entry.Server==null||!Entry.Config.AutoManageServer))return;
#endif
        suspended=pause;
        if(unload)StopWatch();
        else if(pause)watch?.Pause();
        Invalidate(loop);
#if !WORKSHOP
        if(unload && Entry.Server is {} server){
            var temporary=(SpireAdvisor.Config)Copy.Invoke(Entry.Config,null)!;
            temporary.AutoManageServer=false;
            Write(server,"_cfg",temporary);
            unloaded=true;
            server.ApplyAutoManageSetting(false);
        }else if(!pause && unloaded && Entry.Server is {} owned){
            Write(owned,"_cfg",Entry.Config);
            unloaded=false;
            owned.ApplyAutoManageSetting(Entry.Config.AutoManageServer);
        }
#endif
        RefreshControls();
    }
}
