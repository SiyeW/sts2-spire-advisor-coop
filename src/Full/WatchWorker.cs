using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace SpireAdvisorCoop;

internal sealed class WatchWorker : IDisposable
{
    readonly Task<Process> startup;
    readonly CancellationTokenSource stop = new();
    public WatchWorker(SpireAdvisor.Net.AdvisorClient client, SpireAdvisor.Config config)
    {
        var advisor = SpireAdvisor.Entry.ModDir;
        var addon = Path.GetDirectoryName(typeof(WatchWorker).Assembly.Location)!;
        var custom = config.ServerPython?.Trim();
        var shared = Path.IsPathFullyQualified(custom ?? "") &&
            File.Exists(Path.Combine(Path.GetDirectoryName(custom!)!, "Lib", "site-packages", "sitecustomize.py"));
        var python = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            ".spireadvisor","venv","Scripts","python.exe");
        if (!File.Exists(python) && File.Exists(custom)) python = custom;
        var models = SpireAdvisor.Entry.Server?.ModelsDir ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"SpireAdvisor","models");
        var start = new ProcessStartInfo(python) {
            UseShellExecute=false, CreateNoWindow=true, RedirectStandardInput=true,
            RedirectStandardOutput=true, RedirectStandardError=true,
            StandardInputEncoding=new UTF8Encoding(false),
            WorkingDirectory=addon
        };
        foreach(var arg in new[]{"-B","-u","-X","utf8","watch.py",advisor,models})
            start.ArgumentList.Add(arg);
        start.Environment["OMP_NUM_THREADS"]="2";
        startup=Task.Run(async ()=>{
            for (int i=0;shared && !client.Connected && i<900;i++)
                await Task.Delay(100,stop.Token).ConfigureAwait(false);
            stop.Token.ThrowIfCancellationRequested();
            start.ArgumentList.Add((shared && client.Connected ? client.Port : 0).ToString());
            return Start(start);
        });
    }
    static Process Start(ProcessStartInfo start)
    {
        var child=Process.Start(start) ?? throw new InvalidOperationException("watch worker");
        child.ErrorDataReceived+=(_,e)=>{if(e.Data!=null) Console.Error.WriteLine("[Watch] "+e.Data);};
        child.BeginErrorReadLine();
        return child;
    }
    public async Task<JsonObject> Send(object request)
    {
        var child=await startup.ConfigureAwait(false);
        await child.StandardInput.WriteLineAsync(JsonSerializer.Serialize(request)).ConfigureAwait(false);
        var line=await child.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(60)).ConfigureAwait(false);
        var result=JsonNode.Parse(line??throw new IOException("watch worker stopped"))!.AsObject();
        if(result["error"]!=null)throw new InvalidOperationException(result["error"]!.ToString());
        return result;
    }
    public void Dispose()
    {
        stop.Cancel();
        _ = startup.ContinueWith(t => {
            stop.Dispose();
            if(t.IsCanceled)return;
            if(t.IsFaulted){ _ = t.Exception; return; }
            using var child=t.Result;
            try { if(!child.HasExited)child.Kill(); }
            catch(InvalidOperationException){}
        }, TaskScheduler.Default);
    }
}
