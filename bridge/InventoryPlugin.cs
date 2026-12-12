using System;
using System.IO;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using BepInEx;
using BepInEx.Unity.IL2CPP;
using UnityEngine;

[assembly: SupportedOSPlatform("windows")]

namespace SailingEra;

[BepInPlugin("sailingera.editor.inventory", "Sailing Era Inventory Reader", "0.1.0")]
[BepInProcess("SailingEra.exe")]
public sealed class InventoryPlugin : BasePlugin
{
    private readonly InventoryRequests requests = new();
    private readonly GameInventory inventory = new();
    private CancellationTokenSource? lifetime;
    private InventoryPump? pump;
    private Task server = Task.CompletedTask;

    public override void Load()
    {
        if (!MatchesBuild(Paths.GameRootPath))
        {
            Log.LogWarning($"遊戲檔與 Build {InventoryServer.Build} 基準不符，未開啟背包連線。");
            return;
        }
        pump = AddComponent<InventoryPump>();
        pump.Read = inventory.Read;
        pump.Requests = requests;
        pump.Shutdown = Stop;
        lifetime = new CancellationTokenSource();
        var token = lifetime.Token;
        server = Task.Run(async () =>
        {
            try
            {
                await InventoryServer.RunAsync(InventoryServer.Name, requests.ReadAsync,
                    message => Log.LogWarning(message), token);
            }
            catch (Exception ex) { Log.LogError($"背包服務已停止（{ex.GetType().Name}）。"); }
        });
    }

    internal static bool MatchesBuild(string root)
    {
        // 與 tools/Test-RealtimeEnvironment.ps1 共用同一組安裝基準。僅讀取檔案。
        static bool Matches(string path, string hash)
        {
            using var stream = File.OpenRead(path);
            using var sha = SHA256.Create();
            return Convert.ToHexString(sha.ComputeHash(stream)) == hash;
        }
        try
        {
            string data = Path.Combine(root, "SailingEra_Data");
            return Matches(Path.Combine(data, "app.info"),
                       "BEFB8A90EE2129DC2EC36B8E637F9548B5EBD7F1E95CE41C4892CC71A8D827A2") &&
                   Matches(Path.Combine(root, "GameAssembly.dll"),
                       "3509793B6B9EC542A5AE36B277D7EDC56A2EB4C8ABD43B0B5CE55ED1F2ABEBA2") &&
                   Matches(Path.Combine(data, "il2cpp_data", "Metadata", "global-metadata.dat"),
                       "F25D129FE68F65AAC5D3BFE35F47F695EEAD4E73993133D1F3931879D8BD198A");
        }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
    }

    private void Stop()
    {
        var source = Interlocked.Exchange(ref lifetime, null);
        if (source == null) return;
        source.Cancel();
        _ = server.ContinueWith(_ => source.Dispose(), TaskScheduler.Default);
        inventory.Dispose();
    }

    public override bool Unload()
    {
        Stop();
        if (pump != null) UnityEngine.Object.Destroy(pump);
        return true;
    }
}

public sealed class InventoryPump : MonoBehaviour
{
    internal InventoryRequests? Requests;
    internal Func<int, InventoryReading?>? Read;
    internal Action? Shutdown;

    public InventoryPump(IntPtr pointer) : base(pointer) { }
    public void Update()
    {
        if (Read != null) Requests?.Update(Read);
    }
    public void OnDestroy() => Shutdown?.Invoke();
    public void OnApplicationQuit() => Shutdown?.Invoke();
}
