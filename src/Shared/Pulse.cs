using HarmonyLib;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.GameActions;
using MegaCrit.Sts2.Core.Runs;
using SpireAdvisor.Advisor;

namespace SpireAdvisorCoop;

internal static partial class Bridge
{
    static ActionExecutor? observed;
    static bool pending, started;
    static long deadline, burst;
    static void ActionStarted(GameAction _) { started = true; }
    static void ActionFinished(GameAction _) { pending = true; }
    static void DetachPulse()
    {
        if (observed != null) {
            observed.BeforeActionExecuted -= ActionStarted;
            observed.AfterActionExecuted -= ActionFinished;
            observed = null;
        }
        pending = started = false;
        deadline = burst = 0;
    }
    static void Pulse(AdvisorLoop __instance)
    {
        var rm = RunManager.Instance;
        var current = rm is {IsInProgress:true} && CombatManager.Instance.IsInProgress
            ? rm.ActionExecutor : null;
        if (current != observed) {
            DetachPulse();
            if (current != null) {
                observed = current;
                observed.BeforeActionExecuted += ActionStarted;
                observed.AfterActionExecuted += ActionFinished;
                pending = true;
            }
        }
        if (current == null) return;
        long now = Environment.TickCount64;
        bool settled = pending && !current.IsRunning && current.CurrentlyRunningAction == null && rm!.ActionQueueSet.IsEmpty;
        if (settled) { pending = false; }
        if (started || settled) {
            started = false;
            burst = now + 250;
            watch?.Wake(now);
        } else if (now < deadline) return;
        deadline = now + (now < burst ? 16 : 50);
        __instance.RequestImmediateScan();
    }
}
