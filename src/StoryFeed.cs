using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Pipes;
using System.Security.Principal;
using System.Threading;
using System.Threading.Tasks;

namespace SailingEra;

// 這條管道只有查詢，不共用背包、航行控制的連線或命令。
internal sealed class StoryFeed : IDisposable
{
    private readonly string name;
    private readonly object gate = new();
    private readonly HashSet<Guid> sessions = new();
    private readonly byte[] buffer = new byte[StoryWire.ReplyLimit];
    private NamedPipeClientStream? pipe;
    private StoryFrame? previous;
    private bool waiting, disposed;

    internal StoryFeed(string name = StoryWire.Name) => this.name = name;

    internal async Task<StoryFrame?> ReadAsync(CancellationToken token, StoryQuery? query = null)
    {
        token.ThrowIfCancellationRequested();
        var bytes = StoryWire.Encode(new StoryRequest(StoryWire.Protocol, Game.Supported, Guid.NewGuid(),
            query ?? new StoryQuery([], [], [])));
        var request = StoryWire.ReadRequest(bytes);
        NamedPipeClientStream connection;
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            if (waiting) throw new InvalidOperationException("上一筆當局攻略查詢尚未結束。");
            connection = pipe ??= new NamedPipeClientStream(".", name, PipeDirection.InOut,
                PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly, TokenImpersonationLevel.Identification);
            waiting = true;
        }
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(3000);
        bool success = false;
        try
        {
            if (!connection.IsConnected)
            {
                await connection.ConnectAsync(3000, deadline.Token).ConfigureAwait(false);
                connection.ReadMode = PipeTransmissionMode.Message;
            }
            await connection.WriteAsync(bytes, deadline.Token).ConfigureAwait(false);
            int length = await connection.ReadAsync(buffer, deadline.Token).ConfigureAwait(false);
            if (length == 0) throw new EndOfStreamException("遊戲端已中斷當局攻略。");
            if (!connection.IsMessageComplete) throw new InvalidDataException("當局攻略回覆過長。");
            var frame = StoryWire.ReadReply(buffer[..length], request);
            lock (gate)
            {
                deadline.Token.ThrowIfCancellationRequested();
                ObjectDisposedException.ThrowIf(disposed, this);
                if (frame == null || Current(frame))
                {
                    previous = frame;
                    success = true;
                    return frame;
                }
            }
            throw new InvalidDataException("當局攻略批次重複、過期或身分不符，請重新連線。");
        }
        catch (Exception ex) when (token.IsCancellationRequested &&
            ex is IOException or ObjectDisposedException or OperationCanceledException or TimeoutException)
        {
            throw new OperationCanceledException(token);
        }
        catch (Exception ex) when (ex is TimeoutException or OperationCanceledException)
        {
            throw new TimeoutException("未收到當局攻略。請確認遊戲已載入支援此功能的模組。", ex);
        }
        finally
        {
            lock (gate)
            {
                if (!success) Disconnect();
                waiting = false;
            }
        }
    }

    // 每次皆為完整基線。序號中斷則關閉此連線，下次在新局重讀，不把先前的值補進新資料。
    private bool Current(StoryFrame frame)
    {
        if (previous?.SessionId != frame.SessionId)
            return frame.Sequence == 1 && sessions.Add(frame.SessionId);
        return frame.Sequence == previous.Sequence + 1 && frame.Hero == previous.Hero &&
            frame.Scene == previous.Scene && frame.Slot == previous.Slot && frame.Port == previous.Port;
    }

    private void Disconnect()
    {
        previous = null;
        pipe?.Dispose();
        pipe = null;
    }

    public void Dispose()
    {
        lock (gate)
        {
            disposed = true;
            Disconnect();
        }
    }
}
