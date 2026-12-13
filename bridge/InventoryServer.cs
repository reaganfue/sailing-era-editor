using System;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace SailingEra;

internal sealed record InventoryReading(Guid SessionId, int HeroId, int PortId, string ContainerId, int Count, int? Room,
    int? VisibleCount = null);

internal static class InventoryServer
{
    internal const string Name = "SailingEra.Inventory";
    internal const string Build = "12609440";
    private const string Protocol = "SailingEra.Inventory.Read/1";

    private sealed record Preview(Guid Id, int Item, InventoryReading Reading, CancellationToken Connection)
    {
        internal bool Matches(InventoryCommand c) => c.WriteSession == Id && c.ItemTid == Item &&
            c.SessionId == Reading.SessionId && c.HeroId == Reading.HeroId && c.PortId == Reading.PortId &&
            c.Before == Reading.Count && c.Room == Reading.Room;
    }

    internal static async Task RunAsync(string name, Func<int, CancellationToken, Task<InventoryReading?>> read,
        Action<string> log, CancellationToken stop,
        Func<InventoryCommand, CancellationToken, Task<GiveResult>>? execute = null,
        Action<bool>? connected = null)
    {
        var instanceId = Guid.NewGuid();
        Preview? active = null;
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(stop);
        var commands = execute == null ? null : ServeCommands(name + ".Give", instanceId,
            () => Volatile.Read(ref active), execute, log, lifetime.Token);
        var watch = ServeReads(name, instanceId, read, log, lifetime.Token, (item, reading, token) =>
        {
            if (execute == null || reading == null || reading.Room is not > 0 ||
                reading.ContainerId != "背包" || !LiveInventory.Supports(item))
            {
                Volatile.Write(ref active, null);
                return Guid.Empty;
            }
            var previous = Volatile.Read(ref active);
            if (previous != null && previous.Item == item && previous.Reading == reading) return previous.Id;
            var preview = new Preview(Guid.NewGuid(), item, reading, token);
            Volatile.Write(ref active, preview);
            return preview.Id;
        }, connected);
        if (commands == null) await watch.ConfigureAwait(false);
        else
        {
            await Task.WhenAny(watch, commands).ConfigureAwait(false);
            lifetime.Cancel();
            await Task.WhenAll(watch, commands).ConfigureAwait(false);
        }
    }

    private static async Task ServeReads(string name, Guid instanceId,
        Func<int, CancellationToken, Task<InventoryReading?>> read, Action<string> log, CancellationToken stop,
        Func<int, InventoryReading?, CancellationToken, Guid> publish, Action<bool>? connected)
    {
        var buffer = new byte[4096];
        while (!stop.IsCancellationRequested)
        {
            using var pipe = new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Message,
                PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly, 8192, 8192);
            using var connection = CancellationTokenSource.CreateLinkedTokenSource(stop);
            try
            {
                await pipe.WaitForConnectionAsync(stop).ConfigureAwait(false);
                connected?.Invoke(true);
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
                        WriteSession = publish(item, reading, connection.Token),
                        Bag = reading == null ? null : new
                        {
                            Target = new { reading.SessionId, reading.ContainerId, ItemTid = item },
                            reading.Count, reading.Room, reading.VisibleCount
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
            finally
            {
                connection.Cancel();
                publish(0, null, default);
                connected?.Invoke(false);
            }
        }
    }

    private static async Task ServeCommands(string name, Guid instance, Func<Preview?> current,
        Func<InventoryCommand, CancellationToken, Task<GiveResult>> execute, Action<string> log, CancellationToken stop)
    {
        var buffer = new byte[4096];
        while (!stop.IsCancellationRequested)
        {
            using var pipe = new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Message,
                PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly, 8192, 8192);
            try
            {
                await pipe.WaitForConnectionAsync(stop).ConfigureAwait(false);
                using var deadline = CancellationTokenSource.CreateLinkedTokenSource(stop);
                deadline.CancelAfter(TimeSpan.FromSeconds(2));
                int length = await pipe.ReadAsync(buffer, deadline.Token).ConfigureAwait(false);
                if (length == 0 || !pipe.IsMessageComplete ||
                    InventoryCommand.Parse(buffer.AsMemory(0, length), Build, instance) is not { } command) continue;
                var preview = current();
                GiveResult result;
                if (command.Lookup) result = await execute(command, deadline.Token).ConfigureAwait(false);
                else if (preview == null || !preview.Matches(command))
                    result = new(GiveStatus.Rejected, "當局預覽已失效，請重新核對背包。");
                else
                {
                    using var linked = CancellationTokenSource.CreateLinkedTokenSource(deadline.Token, preview.Connection);
                    result = await execute(command, linked.Token).ConfigureAwait(false);
                }
                var receipt = new InventoryReceipt(InventoryCommand.Version, Build, instance, command.OperationId, result);
                await pipe.WriteAsync(JsonSerializer.SerializeToUtf8Bytes(receipt), deadline.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { return; }
            catch (OperationCanceledException) { log("背包操作已中斷，請依原操作編號核對。"); }
            catch (Exception ex) { log($"背包操作未確認（{ex.GetType().Name}）。"); }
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
