using MegaCrit.Sts2.Core.Context;
using MegaCrit.Sts2.Core.Entities.Players;
using SpireAdvisor.Advisor;
using SpireAdvisor.Net;
using System.Text.Json.Nodes;

namespace SpireAdvisorCoop;

internal static partial class Bridge
{
    static bool WatchingPeer() =>
        watchInstalled && watch != null && watch.run == Run &&
        viewed?.GetValue(null) is Player peer && peer.NetId != LocalContext.NetId &&
        watch.run.Players.Contains(peer);

    static bool ScanOwnView(AdvisorLoop __instance) =>
        !WatchingPeer() && ScanLocalMap(__instance);
}

internal sealed class WatchWorker(AdvisorClient original, SpireAdvisor.Config config) : IDisposable
{
    readonly string session = Guid.NewGuid().ToString("N");
    readonly CancellationTokenSource stop = new();
    AdvisorClient? client;
    long earliest, serial;
    int generation, observedGeneration;
    bool wasOnline;
    public bool Online => original.Connected;

    public bool ConnectionChanged()
    {
        var current = original.ConnectGeneration;
        if (wasOnline == Online && observedGeneration == current) return false;
        wasOnline = Online;
        observedGeneration = current;
        return true;
    }
    public void Switch() => earliest = Environment.TickCount64 + 120;

    public bool Ready(long now)
    {
        if (now < earliest || !original.Connected) return false;
        if (client == null || client.Port != original.Port || generation != original.ConnectGeneration)
        {
            var previous = client;
            if (previous != null) _ = Task.Run(previous.Dispose);
            generation = original.ConnectGeneration;
            client = new AdvisorClient(config.ServerHost, original.Port);
        }
        return client.Connected;
    }

    public async Task<JsonObject> Infer(string role, string mode, ulong seat, int step, int prev, int flags, byte[] bytes)
    {
        var channel = client!;
        var id = ++serial;
        var connected = channel.ConnectGeneration;
        var token = stop.Token;
        var req = new Request { Serial = id, Frame = bytes };
        var header = req.Header;
        header["op"]="infer";
        header["game"]=$"watch-{session}-{seat}";
        header["id"]=id;
        header["prev_action"]=prev;
        header["prev_step_id"]=step-1;
        header["reset_flags"]=flags;
        if(mode.Length!=0) header["game_mode"]=mode;
        channel.Post(req);
        long deadline = Environment.TickCount64 + 60000;
        while (channel.Connected && channel.ConnectGeneration == connected && Environment.TickCount64 < deadline)
        {
            await Task.Delay(15,token).ConfigureAwait(false);
            var reply = channel.TakeReply(out var received);
            if(reply == null || received != id) continue;
            if(reply["error"]?.ToString()=="reset_flags_mismatch" && reply["reset_flags"]?.GetValue<int>() is > 0)
                return new JsonObject { ["flags"]=reply["reset_flags"]!.GetValue<int>() };
            if(reply["ok"]?.GetValue<bool>()!=true || reply["actions"] is not JsonArray)
                throw new IOException(Bridge.Localize("观战推理失败", "Spectator inference failed"));
            if(reply["model_is_dread"] is JsonValue modelMode && reply["frame_is_dread"] is JsonValue frameMode &&
               modelMode.GetValue<bool>() != frameMode.GetValue<bool>())
                throw new InvalidOperationException(Bridge.Localize("请检查当前模式的角色权重", "Check character weights for this mode"));
            if(reply["character_mismatch"]?.GetValue<bool>()==true ||
               reply["frame_character"]?.ToString()!=role || reply["model_character"]?.ToString()!=role)
                throw new InvalidOperationException(Bridge.Localize("请检查角色权重和自动选模设置", "Check character weights and automatic model selection"));
            reply["role"]=role;
            reply["step"]=step;
            reply["model"]=Path.GetFileNameWithoutExtension(reply["model_file"]?.ToString() ?? role);
            return reply;
        }
        throw new IOException(Bridge.Localize("等待原版推理服务", "Waiting for SpireAdvisor server"));
    }

    public void Dispose()
    {
        stop.Cancel();
        stop.Dispose();
        if(client is {} owned) _ = Task.Run(owned.Dispose);
    }
}
