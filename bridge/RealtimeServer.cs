using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Pipes;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace SailingEra;

internal sealed class RealtimeServer
{
    private sealed record Pending(RealtimeRequest Request, Task<int> Next,
        TaskCompletionSource<RealtimeState> Reply);

    private readonly object gate = new();
    private CancellationTokenSource? connection;
    private Pending? pending;
    private int disconnected;
    private Action<string>? report;

    internal async Task RunAsync(string name, Action<string> log, CancellationToken stop)
    {
        report = log;
        var buffer = new byte[4096];
        while (!stop.IsCancellationRequested)
        {
            using var pipe = new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Message,
                PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly, 8192, 8192);
            using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(stop);
            var token = lifetime.Token;
            Task<int>? next = null;
            try
            {
                await pipe.WaitForConnectionAsync(stop).ConfigureAwait(false);
                lock (gate) connection = lifetime;
                lifetime.CancelAfter(3000);
                next = pipe.ReadAsync(buffer, token).AsTask();
                while (!token.IsCancellationRequested)
                {
                    int length = await next.ConfigureAwait(false);
                    if (length == 0) break;
                    if (!pipe.IsMessageComplete || Parse(buffer.AsMemory(0, length)) is not { } request)
                    {
                        log("即時控制命令格式或版本不符，已關閉連線。");
                        break;
                    }

                    // 主執行緒尚未取件時，同時偵測對端離線。每次回覆前僅接受一筆命令。
                    lifetime.CancelAfter(3000);
                    next = pipe.ReadAsync(buffer, token).AsTask();
                    var queued = new Pending(request, next, new(TaskCreationOptions.RunContinuationsAsynchronously));
                    lock (gate) pending = queued;
                    if (await Task.WhenAny(queued.Reply.Task, next).ConfigureAwait(false) != queued.Reply.Task)
                    {
                        if (await next.ConfigureAwait(false) > 0) log("前一筆即時控制尚未完成，已關閉連線。");
                        break;
                    }
                    var state = await queued.Reply.Task.ConfigureAwait(false);
                    if (!state.Valid(InventoryServer.Build)) throw new InvalidDataException("當局回覆不符協定。");
                    await pipe.WriteAsync(JsonSerializer.SerializeToUtf8Bytes(state), token).ConfigureAwait(false);
                    lifetime.CancelAfter(3000);
                }
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { return; }
            catch (OperationCanceledException) { log("即時控制已逾時或中斷。"); }
            catch (JsonException) { log("即時控制命令格式錯誤，已關閉連線。"); }
            catch (IOException ex) { log($"即時控制管道中斷（{ex.HResult}）。"); }
            catch (Exception ex) { log($"即時控制失敗（{ex.GetType().Name}），已關閉連線。"); }
            finally
            {
                lock (gate)
                {
                    if (connection == lifetime)
                    {
                        connection = null;
                        pending = null;
                        disconnected++;
                    }
                }
                lifetime.Cancel();
                // 釋放上一條連線的預讀，才可重用緩衝區。
                if (next != null && !next.IsCompletedSuccessfully)
                {
                    try { await next.ConfigureAwait(false); }
                    catch (OperationCanceledException) when (token.IsCancellationRequested) { }
                    catch (IOException ex) { log($"即時控制連線已結束（{ex.HResult}）。"); }
                }
            }
        }
    }

    // 即使斷線後立刻重連，先由 Unity 主執行緒清除上一條連線的效果。
    internal void Update(Func<RealtimeRequest?, RealtimeState> handle, Action restore)
    {
        CancellationToken token;
        Pending? work;
        int lost;
        lock (gate)
        {
            lost = disconnected;
            disconnected = 0;
            token = connection?.Token ?? new CancellationToken(true);
            work = pending;
            pending = null;
        }
        try
        {
            for (int i = 0; i < lost; i++) restore();
            if (token.IsCancellationRequested || work?.Next.IsCompleted == true) return;
            var state = handle(work?.Request);
            work?.Reply.TrySetResult(state);
        }
        catch (Exception ex)
        {
            report?.Invoke($"即時控制主執行緒處理失敗（{ex.GetType().Name}）。");
            lock (gate)
            {
                if (connection != null && connection.Token == token) connection.Cancel();
            }
        }
    }

    private static RealtimeRequest? Parse(ReadOnlyMemory<byte> bytes)
    {
        using var document = JsonDocument.Parse(bytes);
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object) return null;
        var keys = new HashSet<string>(StringComparer.Ordinal)
            { "Protocol", "Build", "SessionId", "Action", "ExpectedSpeed", "Speed" };
        foreach (var property in root.EnumerateObject())
            if (!keys.Remove(property.Name)) return null;
        if (keys.Count != 0) return null;
        var request = root.Deserialize<RealtimeRequest>();
        return request != null && request.Valid(InventoryServer.Build) ? request : null;
    }
}
