using Godot;
using HarmonyLib;
using System.Reflection;
using OpCodes = System.Reflection.Emit.OpCodes;
using System.Text.Json.Nodes;
using MegaCrit.Sts2.Core.Modding;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.Context;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Rooms;
using MegaCrit.Sts2.Core.Entities.Actions;
using MegaCrit.Sts2.Core.GameActions;
using SpireHost.Driver.Combat;
using SpireAdvisor.Advisor;
using SpireAdvisor.Decisions;
using SpireAdvisor.Game;
using SpireAdvisor.Net;
using SpireAdvisor.Ui;
using SpireHost.Driver;
using SpireHost.Obs.Encoding;

namespace SpireAdvisorCoop;

[ModInitializer(nameof(Init))]
public static class Startup
{
    public static void Init()
    {
        var game = typeof(ModManager).GetField("_gameVersion", BindingFlags.Static | BindingFlags.NonPublic)?.GetValue(null);
        if (!AtLeast(game?.ToString(), new Version(0, 115, 0))) return;
        ModManager.OnModDetected += OnDetected;
        foreach (var mod in ModManager.GetLoadedMods()) OnDetected(mod);
    }

    static bool AtLeast(string? value, Version minimum) =>
        Version.TryParse(value?.TrimStart('v', 'V'), out var version) && version >= minimum;

    static void OnDetected(Mod mod)
    {
        if (mod.manifest?.id != "SpireAdvisor") return;
        ModManager.OnModDetected -= OnDetected;
        if (mod.state != ModLoadState.Loaded || mod.errors?.Count > 0 ||
            !AtLeast(mod.manifest.version, new Version(1, 9, 0)) ||
            !mod.assemblies.Any(a => a.GetName().Name == "SpireAdvisor")) return;
        try { Bridge.Install(); }
        catch (Exception ex) { GD.PrintErr("[SpireAdvisorCoop] startup: " + ex); }
    }
}
internal static partial class Bridge
{
    internal static string Localize(string zh, string en) => Labels.Chinese ? zh : en;
    const string Id = "SiyeW.SpireAdvisorCoop";
    static readonly Harmony H = new(Id);
    static readonly MethodInfo Copy = AccessTools.Method(typeof(object), "MemberwiseClone");
    static readonly FieldInfo Roster = AccessTools.Field(typeof(RunState), "_players");
    static readonly MethodInfo Getter = AccessTools.PropertyGetter(typeof(RunState), "Players");
    static readonly Dictionary<(Type, string), FieldInfo> Fields = new();
    static FieldInfo Field(object x, string name)
    {
        var k = (x.GetType(), name);
        if (!Fields.TryGetValue(k, out var f)) Fields[k] = f = AccessTools.Field(k.Item1, name) ?? throw new MissingFieldException(name);
        return f;
    }
    static T Read<T>(object x, string name) => (T)Field(x, name).GetValue(x)!;
    static void Write(object x, string name, object? v) => Field(x, name).SetValue(x, v);
    static RunState? Run => RunManager.Instance?.DebugOnlyGetState();
    static bool Multi => Run?.Players.Count > 1;
    static HarmonyMethod Hook(string n) => new(typeof(Bridge), n);
    static void Before(Type t, string n, string h) => H.Patch(AccessTools.Method(t, n), prefix: Hook(h));
    public static void Install()
    {
        try
        {
            foreach (var t in new[] { typeof(Scanner), typeof(AdvisorLoop), typeof(InputLog), typeof(WinHistory), typeof(RoomDecisions), typeof(CardSelectBuilder) })
            {
                foreach (var m in AccessTools.GetDeclaredMethods(t))
                {
                    if (m.ContainsGenericParameters || m.GetMethodBody() == null || m.Name == "IsInSoloRun") continue;
                    if (PatchProcessor.GetOriginalInstructions(m).Any(i => i.Calls(Getter))) H.Patch(m, transpiler: Hook(nameof(Seat)));
                }
            }
            H.Patch(AccessTools.Method(typeof(Scanner), "BuildDecision"), transpiler: Hook(nameof(EventReadiness)));
            H.Patch(AccessTools.Method(typeof(ObsEncoder), "Begin"), transpiler: Hook(nameof(Encode)));
            H.Patch(AccessTools.Method(typeof(SelectionCapture), "Top"), postfix: Hook(nameof(ChoosePrompt)));
            H.Patch(AccessTools.Method(typeof(SelectionCapture), "Post"), postfix: Hook(nameof(TrackPrompt)));
            H.Patch(AccessTools.Method(typeof(CombatReadiness), "Engine"), postfix: Hook(nameof(RemoteChoice)));
            H.Patch(AccessTools.Method(typeof(AdvisorLoop), "ResolvePrevious"), postfix: Hook(nameof(ShopReturn)));
            H.Patch(AccessTools.Method(typeof(Labels), "Of"), postfix: Hook(nameof(PlayerTargetLabel)));
            H.Patch(AccessTools.Method(typeof(CombatDecision), "Enumerate"), postfix: Hook(nameof(FilterTargets)));
            Before(typeof(AdvisorLoop), "Keys", nameof(GuardActionKeys));
            H.Patch(AccessTools.Method(typeof(SettingsPanel), "RefreshFromConfig"), postfix: Hook(nameof(QuietSettings)));
            InstallAutomation();
            Before(typeof(RunContext), "SeatScreen", nameof(EmptyScreen));
            Before(typeof(RunContext), "SeatStatusBits", nameof(EmptyStatus));
            H.Patch(AccessTools.Method(typeof(AdvisorLoop), "OnFrame"), postfix: Hook(nameof(Frame)));
            H.Patch(AccessTools.Method(typeof(AdvisorClient), "TakeControlReply"), postfix: Hook(nameof(Receive)));
            Before(typeof(UiLocator), "CardSelect", nameof(LocateGridCard));
            Before(typeof(AdvisorLoop),"OnFrame",nameof(Pulse));
            Before(typeof(AdvisorLoop),"Dispose",nameof(DetachPulse));
            InstallDirectRewards();
            InstallControls();
            try { InstallWatch(); }
            catch (Exception e) { GD.PrintErr("[SpireAdvisorCoop] watch unavailable " + e); }
            GD.Print("[SpireAdvisorCoop] ready");
        }
        catch { H.UnpatchAll(Id); throw; }
    }
    static readonly ShopVisit visit = new();
    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Decision,Decision> teamChoices = new();
    static void FilterTargets(Player __2, Decision __4, NotReady __result)
    {
        teamChoices.Remove(__4);
        if (__result != NotReady.Ready || Run is not { Players.Count: > 1 }) return;
        bool Hidden(LegalAction a) => a.Target.Object is Creature c &&
            (c.IsPlayer ? c.Player != __2 : c.PetOwner != null && c.PetOwner != __2);
        if (!__4.Actions.Exists(Hidden)) return;
        if (encodingPlayer == null)
        {
            var all = new Decision().Reset(DecisionKind.Combat, null, 0, 0, __4.Context);
            all.Actions.AddRange(__4.Actions);
            teamChoices.Add(__4, all.SealForTest(false));
        }
        __4.Actions.RemoveAll(Hidden);
    }
    static Decision TeamDecision(Decision d)
    {
        if (d.Kind != DecisionKind.Combat || !teamChoices.TryGetValue(d, out var all)) return d;
        all.Episode = d.Episode;
        return all;
    }

    static void PlayerTargetLabel(Decision __0, int __1, ref string __result)
    {
        if (__0.Kind != DecisionKind.Combat || Run is not { Players.Count: > 1 } run) return;
        var a = __0.Actions[__1];
        if (a.Verb is not (Verb.UsePotion or Verb.PlayCard) || a.Target.IsNone ||
            a.Target.Creature is not { IsPlayer:true, Player: { } target }) return;
        var actor = a.Verb == Verb.UsePotion ? a.Source.PotionOwner : a.Source.Card.Owner;
        if (target == actor) return;
        var suffix = Labels.Chinese ? " -> 自己" : " -> self";
        if (!__result.EndsWith(suffix, StringComparison.Ordinal)) return;
        var label = __result[..^suffix.Length];
        if (a.Verb == Verb.UsePotion && label.StartsWith("喝下 ", StringComparison.Ordinal))
            label = "使用 " + label[3..];
        string name = "";
        try { name = MegaCrit.Sts2.Core.Platform.PlatformUtil.GetPlayerName(RunManager.Instance.NetService.Platform, target.NetId); }
        catch {  }
        if (string.IsNullOrWhiteSpace(name)) name = "P" + (run.Players.ToList().IndexOf(target) + 1);
        __result = label + (Labels.Chinese ? " -> 队友 " : " -> ally ") + name;
    }

    static void ShopReturn(ScanResult __0, DecisionKind ____askedKind, List<LegalAction> ____asked,
        ref int ____prevAction, ref int ____prevStepId)
    {
        if (__0.State != ScanState.Ask || __0.MapPeek) return;
        var run = Run;
        if (run == null || run.Players.Count <= 1) { visit.Clear(); return; }
        visit.Update(run, run.TotalFloor, ____askedKind, ____asked, __0.Decision.Kind,
            ref ____prevAction, ref ____prevStepId);
    }
    static void GuardActionKeys(ref bool ____assistDown, ref bool ____autoplayDown)
    {
        if (suspended) ____assistDown = ____autoplayDown = true;
    }
    static void QuietSettings(SettingsPanel __instance)
    {
        Controls(__instance);
    }
    static IReadOnlyList<Player> Local(RunState run)
    {
        if (encodingPlayer is {} viewer) return new[] { viewer };
        if (run.Players.Count <= 1) return run.Players;
        return run.Players.FirstOrDefault(p => p.NetId == LocalContext.NetId) is { } me ? new[] { me } : Array.Empty<Player>();
    }
    static IEnumerable<CodeInstruction> Seat(IEnumerable<CodeInstruction> code)
    {
        foreach (var c in code) { if (c.Calls(Getter)) { c.opcode = OpCodes.Call; c.operand = AccessTools.Method(typeof(Bridge), nameof(Local)); } yield return c; }
    }
    sealed record PromptOrigin(object Room, object? Combat);
    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<SelectionPrompt, PromptOrigin> Origins = new();
    static void TrackPrompt(SelectionScope? __1)
    {
        if (__1 is not { Created: true, Prompt: { IsOpen: true } p } ||
            Run is not { Players.Count: > 1, CurrentRoom: {} room }) return;
        started=true;
        Origins.AddOrUpdate(p, new(room, CombatManager.Instance.IsInProgress ? p.Player?.Creature.CombatState : null));
    }
    static SelectionPrompt? CurrentPrompt(Player? player)
    {
        var open=(List<SelectionPrompt>)AccessTools.Field(typeof(SelectionCapture), "_open").GetValue(null)!;
        var room=Run?.CurrentRoom;
        SelectionPrompt? result=null;
        for(int i=open.Count-1;i>=0;i--)
        {
            var p=open[i];
            if (!p.IsOpen || (Origins.TryGetValue(p,out var origin) &&
                (!ReferenceEquals(origin.Room,room) || (origin.Combat!=null &&
                    (!CombatManager.Instance.IsInProgress || !ReferenceEquals(origin.Combat,p.Player?.Creature.CombatState))))))
            {
                open.RemoveAt(i);
                continue;
            }
            if (player!=null && ReferenceEquals(p.Player,player)) result ??= p;
        }
        return result;
    }
    static void ChoosePrompt(ref SelectionPrompt? __result)
    {
        if (Run is { Players.Count: > 1 } run && __result != null)
            __result = CurrentPrompt(run.Players.FirstOrDefault(p=>p.NetId==LocalContext.NetId));
    }
    static IEnumerable<CodeInstruction> EventReadiness(IEnumerable<CodeInstruction> code)
    {
        var exists = AccessTools.Method(typeof(List<Task>), nameof(List<Task>.Exists));
        foreach (var instruction in code)
        {
            yield return instruction;
            if (!instruction.Calls(exists)) continue;
            yield return new CodeInstruction(OpCodes.Ldarg_1);
            yield return new CodeInstruction(OpCodes.Ldarg_3);
            yield return CodeInstruction.Call(typeof(Bridge), nameof(WaitForEventOption));
        }
    }

    static bool WaitForEventOption(bool pending, RunManager manager, Player me)
    {
        if (!pending || !Multi || me.NetId != LocalContext.NetId) return pending;
        var sync = manager.EventSynchronizer;
        if (sync.IsShared) return true;
        var own = sync.GetEventForPlayer(me);
        foreach (var state in Read<System.Collections.IList>(sync, "_playerEvents"))
        {
            if (ReferenceEquals(Read<object>(state, "eventModel"), own))
                return Read<Task?>(state, "lastOptionTask") is { IsCompleted: false };
        }
        return true;
    }

    static void RemoteChoice(RunManager __1, ref NotReady __result)
    {
        if (__result is not (NotReady.QueueNotEmpty or NotReady.ExecutorRunning) || (encodingPlayer?.NetId ?? LocalContext.NetId) is not ulong local ||
            Run is not { Players.Count: > 1 } run) return;
        var executor = __1.ActionExecutor;
        if (executor.IsRunning || executor.IsPaused) return;
        var current = executor.CurrentlyRunningAction;
        bool accounted = current == null && __result == NotReady.QueueNotEmpty;
        bool foundLocal = false, waiting = false;
        foreach (var queue in Read<System.Collections.IList>(__1.ActionQueueSet, "_actionQueues"))
        {
            var owner = Read<ulong>(queue, "ownerId");
            var actions = Read<List<GameAction>>(queue, "actions");
            if (owner == local) foundLocal = true;
            if (actions.Count == 0) continue;
            if (owner == local || actions[0].State != GameActionState.GatheringPlayerChoice ||
                !run.Players.Any(p => p.NetId == owner)) return;
            if (ReferenceEquals(current, actions[0])) accounted = true;
            waiting = true;
        }
        if (foundLocal && waiting && accounted) __result = NotReady.Ready;
    }
    [ThreadStatic] static bool preview;
    static RunState View(RunState run)
    {
        if (run.Players.Count <= 1) return run;
        var players = encodingPlayer == null ? Local(run).ToList() : new List<Player> { encodingPlayer };
        if (players.Count != 1) throw new InvalidOperationException("local player unavailable");
        if (preview) players.AddRange(run.Players.Where(p => p != players[0]));
        var view = (RunState)Copy.Invoke(run, null)!;
        Roster.SetValue(view, players);
        return view;
    }
    static CombatState CombatView(CombatState combat, RunState view)
    {
        if (combat == null || preview || view.Players.Count != 1 || combat.Players.Count <= 1) return combat!;
        var actor = view.Players[0];
        if (!combat.Allies.Contains(actor.Creature)) throw new InvalidOperationException("Missing combat actor");
        var allies = combat.Allies.Where(c => c.IsPlayer ? c.Player == actor : c.PetOwner == actor).ToList();
        var copy = (CombatState)Copy.Invoke(combat, null)!;
        Write(copy, "_allies", allies);
        return copy;
    }
    static IEnumerable<CodeInstruction> Encode(IEnumerable<CodeInstruction> code)
    {
        int n = 0, rooms = 0;
        var roomState = AccessTools.PropertyGetter(typeof(CombatRoom), "CombatState");
        var run = AccessTools.Field(typeof(ObsEncoder), "_run");
        foreach (var c in code)
        {
            yield return c;
            if (c.Calls(AccessTools.PropertyGetter(typeof(RunContext), "Run"))) { n++; yield return CodeInstruction.Call(typeof(Bridge), nameof(View)); }
            if (c.Calls(roomState))
            {
                rooms++;
                yield return new CodeInstruction(OpCodes.Ldarg_0);
                yield return new CodeInstruction(OpCodes.Ldfld, run);
                yield return CodeInstruction.Call(typeof(Bridge), nameof(CombatView));
            }
        }
        if (n != 1 || rooms != 1) throw new InvalidOperationException("Encoder version mismatch");
    }
    static bool EmptyScreen(ref DecisionKind __result) { __result = DecisionKind.None; return !preview; }
    static bool EmptyStatus(ref int __result) { __result = 0; return !preview; }

    static readonly MethodInfo Draw = AccessTools.Method(typeof(AdvisorLoop), "Render");
    static readonly MethodInfo Make = AccessTools.Method(typeof(Hud), "MakeHeaderButton");
    static readonly MethodInfo Size = AccessTools.Method(typeof(Hud), "ResetSize");
    static Hud? hud;
    static Button? compact, expanded;
    static RunState? active;
    static bool want, shown, failed, disabled;
    static long serial = -1, requestId, waiting, start;
    static JsonObject? normal, other, received;
    static ulong teamHash;
    static long generation;
    static bool visible;

    static Vector2? originalPosition, adjusted;
    static long nextCheck;
    static bool manuallyMoved;
    static void AvoidOverlap(Hud h)
    {
        long now = System.Environment.TickCount64;
        if (now < nextCheck || !h.Visible) return;
        nextCheck = now + 300;
        if (manuallyMoved || Read<bool>(h, "_dragging")) return;
        var panel = Read<PanelContainer>(h, "_panel");

        var root = panel.GetViewport();
        IEnumerable<Control?> Obstacles()
        {
            var notices = root.GetNodeOrNull<Node>("Game/RitsuToastHost/Root");
            if (notices != null) foreach (var toast in notices.GetChildren().OfType<Control>()) yield return toast;
            foreach (var layer in root.GetChildren().OfType<CanvasLayer>())
                yield return layer.GetNodeOrNull<Control>("CoopSolverHUD/HudBar");
        }
        foreach (var bar in Obstacles())
        {
            if (bar == null || !bar.IsVisibleInTree()) continue;
            var rect = bar.GetGlobalTransformWithCanvas() * new Rect2(Vector2.Zero, bar.Size);
            if (!rect.Intersects(panel.GetGlobalRect())) continue;
            var y = rect.End.Y + 8;
            if (y + panel.Size.Y > root.GetVisibleRect().Size.Y) y = rect.Position.Y - panel.Size.Y - 8;
            var left = rect.Position.X - Math.Max(panel.Size.X, 520f) - 12;
            if (y < 0 && left < 0) continue;
            originalPosition ??= panel.Position;
            panel.Position = left >= 0 && rect.Position.X > root.GetVisibleRect().Size.X * 0.65f
                ? new Vector2(left, panel.Position.Y)
                : new Vector2(panel.Position.X, Math.Max(0,y));
            adjusted = panel.Position;
            return;
        }
    }
    static void ResetHudPosition()
    {

        originalPosition = adjusted = null; nextCheck = 0; manuallyMoved = false;
    }
    static void Restore(AdvisorLoop loop, Hud h)
    {

        var panelNode = Read<PanelContainer>(h, "_panel");
        if (adjusted.HasValue && originalPosition.HasValue && panelNode.Position.DistanceTo(adjusted.Value) < 2) panelNode.Position = originalPosition.Value;
        h.RefreshLanguage();
        var panel = Read<SettingsPanel>(loop, "_settings");
        foreach (var b in Read<PanelContainer>(panel, "_panel").FindChildren("*", "Button", true, false).OfType<Button>())
            if (b.Text.EndsWith(" · 联机禁用") || b.Text.EndsWith(" · Unavailable in co-op")) b.Disabled = false;
        panel.RefreshFromConfig();
    }
    static void Attach(AdvisorLoop loop, Hud h)
    {
        hud = h;
        h.Moved += _ => { manuallyMoved = true; originalPosition = null; };
        var mini = Read<HBoxContainer>(h, "_miniBar");
        var root = Read<VBoxContainer>(h, "_expandedRoot");
        compact = (Button)Make.Invoke(h, [mini, Localize("只看自己", "Self only")])!;
        expanded = (Button)Make.Invoke(h, [root, ""])!;
        root.MoveChild(expanded, 1);
        foreach (var btn in new[] { compact, expanded })
        {
            btn.Name = "CoopView";
            btn.TooltipText = Localize("切换战斗时是否将队友及其召唤物的状态一并输入模型。", "Choose whether to include teammates and their summons in the model input during combat.");
            btn.Pressed += () =>
            {
                if (active == null) return;
                if (h.Collapsed) h.SetCollapsed(false);
                want = !want;
                if (!want) { waiting = 0; received = null; }
                failed = false; loop.RequestImmediateScan();
            };
        }
        ResetHudPosition(); visible = true;
        Size.Invoke(h, null);
    }
    static void Paint(AdvisorLoop loop, JsonObject reply, bool alt)
    {
        if (loop.AskDecision is { Kind: DecisionKind.Combat } dec)
        {
            var display = alt ? TeamDecision(dec) : dec;
            var actions = Read<List<LegalAction>>(loop,"_shownActions");
            var labels = Read<List<string>>(loop,"_shownLabels");
            actions.Clear(); actions.AddRange(display.Actions);
            labels.Clear();
            for(int i=0;i<actions.Count;i++) labels.Add(Labels.Of(display,i));
        }
        Write(loop, "_reply", reply);
        Read<Highlighter>(loop, "_marks").Clear();
        Write(loop, "_lastMarked", -1L);
        Draw.Invoke(loop, null);
        shown = alt;
    }
    static void Forget()
    {
        serial = -1; waiting = 0; normal = other = received = null; teamHash = 0; shown = failed = false;
    }
    static void Receive(ref JsonObject? __result, long __0)
    {
        if (__0 >= 0 || __result == null) return;
        if (__0 == waiting) received = __result;
        __result = null;
    }
    static void Compare(AdvisorLoop loop, Decision dec, long now)
    {
        var client = Read<AdvisorClient>(loop, "_client");
        if (!client.Connected || normal == null) return;
        if (waiting != 0 && received == null && now - start > 15000) throw new TimeoutException("preview timeout");
        if (generation == loop.ScanGeneration) return;
        generation = loop.ScanGeneration;
        dec = TeamDecision(dec);
        var frames = Read<FrameSource>(loop, "_frames");
        var episode = Read<Scanner>(loop, "_scanner").Episode;
        byte[] bytes;
        var localId = LocalContext.NetId;
        try
        {
            preview = true;
            bytes = frames.Encode(dec, episode, Math.Max(1, Read<int>(loop, "_step")), 0);
        }
        finally { preview = false; if (LocalContext.NetId != localId) LocalContext.NetId = localId; }
        var hash = FrameSource.ContentHash(bytes);
        if (hash != teamHash)
        {
            if (shown) Paint(loop, normal, false);
            other = received = null; waiting = 0; teamHash = hash;
        }
        if (received != null)
        {
            var result = received; received = null; waiting = 0;
            if (result["ok"]?.GetValue<bool>() != true || result["actions"] is not JsonArray actions || actions.Count == 0 ||
               actions.Any(x => x?["row"]?.GetValue<int>() is not int row || row < 0 || row >= dec.Actions.Count) ||
               result["model_file"]?.ToString() != normal["model_file"]?.ToString()) throw new InvalidOperationException("invalid preview " + result["error"]);
            other = result;
        }
        if (other != null) { if (!shown) Paint(loop, other, true); return; }
        if (waiting != 0) return;
        waiting = --requestId; start = now;
        var req = new Request { Serial = waiting, Frame = bytes };
        req.Header["op"] = "infer"; req.Header["id"] = -waiting;
        req.Header["game"] = Read<string>(loop, "_session") + "-" + episode;
        req.Header["reset_flags"] = frames.CurrentResetFlags;
        req.Header["prev_action"] = -1; req.Header["peek"] = true;
        var mode = (string?)AccessTools.Method(typeof(AdvisorLoop), "CurrentRunGameMode").Invoke(loop, null);
        if (!string.IsNullOrEmpty(mode)) req.Header["game_mode"] = mode;
        client.PostControl(req);
    }
    static void Frame(AdvisorLoop __instance)
    {
        InstallSpectateSupport();
        if (disabled || suspended) return;
        var loop = __instance;
        WatchFrame(loop);
#if WORKSHOP
        if(WatchingPeer())return;
#endif
        try
        {
            var run = Run;
            if (run == null || run.Players.Count < 2 || run != active)
            {
                if (active != null) { Forget(); want = false; active = null; }
                if (run == null || run.Players.Count < 2)
                {
                    if (visible && hud != null && GodotObject.IsInstanceValid(compact))
                    {
                        Restore(loop, hud); compact!.Hide(); expanded!.Hide(); Size.Invoke(hud, null); visible = false;
                    }
                    return;
                }
                active = run;
            }
            var h = Read<Hud>(loop, "_hud");
            if (h != hud) Attach(loop, h);
            if (!visible) { ResetHudPosition(); compact!.Show(); expanded!.Show(); Size.Invoke(h, null); visible = true; }
            AvoidOverlap(h);
            var id = Read<long>(loop, "_serial");
            if (id != serial) { Forget(); serial = id; }
            if (loop.AskDecision is { } dec && loop.AskReply is { } reply)
            {
                normal ??= reply;
                if (!want && shown) Paint(loop, normal, false);
                if (want)
                {
                    try { Compare(loop, dec, System.Environment.TickCount64); }
                    catch (Exception e)
                    {
                        want = false; failed = true; waiting = 0; other = received = null;
                        Paint(loop, normal, false);
                        GD.PrintErr("[SpireAdvisorCoop] fallback " + e);
                    }
                }
            }
            var label = shown ? Localize("包含队友", "Include teammates")
                : want ? Localize("只看自己 · 切换中", "Self only · Switching")
                : failed ? Localize("只看自己 · 切换失败", "Self only · Switch failed")
                : Localize("只看自己", "Self only");
            if (compact!.Text != label || expanded!.Text.Length == 0)
            {
                compact.Text = label;
                expanded!.Text = shown ? Localize("包含队友   ·   切回只看自己", "Include teammates · Switch to self only")
                    : want ? Localize("只看自己   ·   正在切换至包含队友，点击取消", "Self only · Switching to include teammates · Cancel")
                    : failed ? Localize("只看自己   ·   切换至包含队友失败，点击重试", "Self only · Could not include teammates · Retry")
                    : Localize("只看自己   ·   切换至包含队友", "Self only · Switch to include teammates");
                Size.Invoke(h, null);
            }
        }
        catch (Exception e) { disabled = true; GD.PrintErr("[SpireAdvisorCoop] panel " + e); }
        finally
        {
            if (Run is { Players.Count: > 1 } && Covered(Read<DecisionKind>(loop, "_shownKind")))
                Read<Highlighter>(loop, "_marks").Clear();
        }
    }
}
