using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Pipes;
using System.Security.Principal;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace SailingEra;

internal sealed class RealtimePipe : IDisposable
{
    private readonly NamedPipeClientStream pipe;
    private readonly byte[] buffer = new byte[4096];
    private int sending;

    internal RealtimePipe(string name)
    {
        pipe = new NamedPipeClientStream(".", name, PipeDirection.InOut,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly, TokenImpersonationLevel.Identification);
    }

    internal async Task<RealtimeState> SendAsync(RealtimeRequest request, CancellationToken token)
    {
        if (!request.Valid(Game.Supported)) throw new InvalidDataException("即時控制命令或版本不符。");
        if (Interlocked.Exchange(ref sending, 1) != 0) throw new InvalidOperationException("上一筆即時控制尚未完成。");
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(3000);
        try
        {
            if (!pipe.IsConnected)
            {
                await pipe.ConnectAsync(3000, deadline.Token).ConfigureAwait(false);
                pipe.ReadMode = PipeTransmissionMode.Message;
            }
            await pipe.WriteAsync(JsonSerializer.SerializeToUtf8Bytes(request), deadline.Token).ConfigureAwait(false);
            int length = await pipe.ReadAsync(buffer, deadline.Token).ConfigureAwait(false);
            if (length == 0) throw new EndOfStreamException("遊戲端已中斷即時控制。");
            if (!pipe.IsMessageComplete) throw new InvalidDataException("即時控制回覆超過長度限制。");
            deadline.Token.ThrowIfCancellationRequested();
            return Parse(buffer.AsMemory(0, length));
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            Dispose();
            throw new TimeoutException("即時控制逾時，請核對遊戲狀態後重新連線。");
        }
        catch (JsonException ex)
        {
            Dispose();
            throw new InvalidDataException("遊戲端回覆格式錯誤。", ex);
        }
        catch
        {
            // 逾時、取消或中斷後，不再沿用可能殘留前一筆回覆的管道，也不重送修改。
            Dispose();
            throw;
        }
        finally { Volatile.Write(ref sending, 0); }
    }

    private static RealtimeState Parse(ReadOnlyMemory<byte> bytes)
    {
        using var document = JsonDocument.Parse(bytes);
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object) throw new InvalidDataException("當局狀態格式錯誤。");
        var keys = new HashSet<string>(StringComparer.Ordinal)
        {
            "Protocol", "Build", "SessionId", "HeroId", "PortId", "Coins", "Supply", "Speed",
            "Active", "SupplyLocked", "OwnSpeed", "OwnSupply", "Message"
        };
        foreach (var property in root.EnumerateObject())
            if (!keys.Remove(property.Name)) throw new InvalidDataException("當局狀態含未知或重複欄位。");
        if (keys.Count != 0) throw new InvalidDataException("當局狀態不完整。");
        var state = root.Deserialize<RealtimeState>();
        if (state == null || !state.Valid(Game.Supported)) throw new InvalidDataException("當局狀態或遊戲版本不符。");
        return state;
    }

    public void Dispose() => pipe.Dispose();
}
