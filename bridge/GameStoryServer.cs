using System;
using System.IO;
using System.IO.Pipes;
using System.Threading;
using System.Threading.Tasks;

namespace SailingEra;

internal sealed class GameStoryServer
{
    private sealed record Pending(StoryQuery Query, Task<int> Next, TaskCompletionSource<StoryFrame?> Reply);
    private readonly object gate = new();
    private readonly GameStoryWatch watch = new();
    private CancellationTokenSource? connection;
    private CancellationToken? watching;
    private Pending? pending;
    private Action<string>? report;
    internal Action? BeforeSend { get; set; }

    internal async Task RunAsync(string name, Action<string> log, CancellationToken stop)
    {
        report = log;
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
                var buffer = new byte[StoryWire.RequestLimit];
                lock (gate) connection = lifetime;
                lifetime.CancelAfter(3000);
                next = pipe.ReadAsync(buffer, token).AsTask();
                while (!token.IsCancellationRequested)
                {
                    int length = await next.ConfigureAwait(false);
                    if (length == 0) break;
                    if (!pipe.IsMessageComplete) throw new InvalidDataException();
                    var request = StoryWire.ReadRequest(buffer[..length]);
                    lifetime.CancelAfter(3000);
                    // 還沒回覆就收到第二筆或斷線，作廢待讀批次。
                    next = pipe.ReadAsync(buffer, token).AsTask();
                    var work = new Pending(request.Query, next, new(TaskCreationOptions.RunContinuationsAsynchronously));
                    lock (gate) pending = work;
                    await Task.WhenAny(work.Reply.Task, next).ConfigureAwait(false);
                    if (next.IsCompleted) break;
                    var frame = await work.Reply.Task.ConfigureAwait(false);
                    if (frame != null && !StoryWire.ValidFrame(frame, request.Query)) throw new InvalidDataException();
                    if (request.Protocol == StoryWire.Legacy && frame != null)
                        frame = frame with { Cargo = null, Treasures = null, Wrecks = null };
                    var bytes = StoryWire.Encode(new StoryReply(request.Protocol, StoryWire.Build, request.Id, frame));
                    if (bytes.Length > StoryWire.ReplyLimit) throw new InvalidDataException();
                    BeforeSend?.Invoke();
                    // 讀完後仍可能換局。與主執行緒共用同一把鎖核對當局及開始傳送，鎖外等候完成。
                    ValueTask send;
                    lock (watch)
                    {
                        if (next.IsCompleted) break;
                        if (frame != null && watch.SessionId != frame.SessionId)
                            bytes = StoryWire.Encode(new StoryReply(request.Protocol, StoryWire.Build, request.Id, null));
                        send = pipe.WriteAsync(bytes.AsMemory(), token);
                    }
                    await send.ConfigureAwait(false);
                    lifetime.CancelAfter(3000);
                }
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { return; }
            catch (OperationCanceledException) { log("當局攻略查詢已逾時或中斷。"); }
            catch (InvalidDataException) { log("當局攻略查詢或進度不符協定，已關閉連線。"); }
            catch (IOException ex) { log($"當局攻略管道中斷（{ex.HResult}）。"); }
            finally
            {
                lock (gate)
                {
                    pending = null;
                    connection = null;
                }
                lifetime.Cancel();
                if (next != null && !next.IsCompletedSuccessfully)
                {
                    try { await next.ConfigureAwait(false); }
                    catch (OperationCanceledException) when (token.IsCancellationRequested) { }
                    catch (IOException ex) { log($"當局攻略管道已結束（{ex.HResult}）。"); }
                }
            }
        }
    }

    // 只由 Unity 主執行緒呼叫，離開來源時連同讀檔事件一起解除。
    internal void Update(Func<(GameStoryIdentity, object)?> current, Action release)
    {
        CancellationToken? token;
        Pending? work;
        lock (gate)
        {
            token = connection?.Token;
            work = pending;
            pending = null;
        }
        try
        {
            if (token != watching)
            {
                lock (watch) watch.Invalidate();
                if (watching != null) release();
                watching = token;
            }
            if (token is not { IsCancellationRequested: false } || work?.Next.IsCompleted == true) return;
            StoryFrame? snapshot;
            lock (watch) snapshot = watch.Read(work?.Query, current);
            work?.Reply.TrySetResult(snapshot);
        }
        catch (Exception ex)
        {
            lock (watch) watch.Invalidate();
            report?.Invoke($"當局攻略主執行緒讀取中斷（{ex.GetType().Name}）。");
            lock (gate)
                if (connection != null && connection.Token == token) connection.Cancel();
        }
    }
}
