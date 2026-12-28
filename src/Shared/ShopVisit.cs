using SpireHost.Driver;

namespace SpireAdvisorCoop;

internal sealed class ShopVisit
{
    WeakReference<object>? leftRun;
    int leftFloor;
    public void Clear() => leftRun = null;

    public void Update(object run, int floor, DecisionKind previous, List<LegalAction> actions,
        DecisionKind current, ref int action, ref int step)
    {
        if (current == DecisionKind.Shop && previous == DecisionKind.Map &&
            floor == leftFloor && leftRun != null && leftRun.TryGetTarget(out var last) &&
            ReferenceEquals(last, run))
        {
            action = step = -1;
        }
        if (current == DecisionKind.Map && previous == DecisionKind.Map) return;
        Clear();
        if (previous == DecisionKind.Shop && current == DecisionKind.Map &&
            (uint)action < (uint)actions.Count && actions[action].Verb == Verb.Proceed)
        {
            leftRun = new(run);
            leftFloor = floor;
        }
    }
}
