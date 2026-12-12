using System;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace SailingEra;

internal sealed record InventoryReading(Guid SessionId, int HeroId, int PortId, string ContainerId, int Count, int? Room);

internal static class InventoryServer
{
    internal const string Name = "SailingEra.Inventory";
    internal const string Build = "12609440";
    private const string Protocol = "SailingEra.Inventory.Read/1";

    internal static async Task RunAsync(string name, Func<int, CancellationToken, Task<InventoryReading?>> read,
        Action<string> log, CancellationToken stop)
    {
        var instanceId = Guid.NewGuid();
        var buffer = new byte[4096];
        while (!stop.IsCancellationRequested)
        {
            using var pipe = new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Message,
                PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly, 8192, 8192);
            try
            {
                await pipe.WaitForConnectionAsync(stop).ConfigureAwait(false);
                while (!stop.IsCancellationRequested)
                {
                    using var deadline = CancellationTokenSource.CreateLinkedTokenSource(stop);
                    deadline.CancelAfter(TimeSpan.FromSeconds(3));
                    var token = deadline.Token;
                    int length = await pipe.ReadAsync(buffer, token).ConfigureAwait(false);
                    if (length == 0) break;
                    if (!pipe.IsMessageComplete || !TryReadItem(buffer.AsMemory(0, length), out int item))
                    {
                        log("背包查詢不符合唯讀協定，已關閉連線。");
                        break;
                    }
                    // 桌面端每輪等候三秒。限制遊戲端等待時間，避免卡住下一次連線。
                    deadline.CancelAfter(TimeSpan.FromSeconds(2));
                    var reading = await read(item, token).ConfigureAwait(false);
                    var response = JsonSerializer.SerializeToUtf8Bytes(new
                    {
                        Protocol, Build, InstanceId = instanceId, HeroId = reading?.HeroId ?? 0, PortId = reading?.PortId ?? 0,
                        Bag = reading == null ? null : new
                        {
                            Target = new { reading.SessionId, reading.ContainerId, ItemTid = item },
                            reading.Count, reading.Room, VisibleCount = (int?)null
                        }
                    });
                    await pipe.WriteAsync(response, token).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { return; }
            catch (OperationCanceledException) { log("背包查詢逾時，已關閉連線。"); }
            catch (JsonException) { log("背包查詢格式錯誤，已關閉連線。"); }
            catch (IOException ex) { log($"背包管道已中斷（{ex.HResult}）。"); }
            catch (Exception ex) { log($"背包查詢失敗（{ex.GetType().Name}），已關閉連線。"); }
        }
    }

    private static bool TryReadItem(ReadOnlyMemory<byte> message, out int item)
    {
        item = 0;
        using var document = JsonDocument.Parse(message);
        var root = document.RootElement;
        // 僅接受三個指定欄位，拒絕額外指令與重複鍵。
        return root.ValueKind == JsonValueKind.Object && root.EnumerateObject().Count() == 3 &&
            root.TryGetProperty("Protocol", out var protocol) && protocol.ValueKind == JsonValueKind.String &&
            protocol.ValueEquals(Protocol) &&
            root.TryGetProperty("Build", out var build) && build.ValueKind == JsonValueKind.String &&
            build.ValueEquals(Build) &&
            root.TryGetProperty("ItemTid", out var id) && id.ValueKind == JsonValueKind.Number &&
            id.TryGetInt32(out item) && item > 0;
    }
}
