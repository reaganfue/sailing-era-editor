using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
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

    // 僅在連線失敗後查詢。隔離副本可在 Steam 目錄以外執行，以實際遊戲路徑為準。
    internal static string ConnectionHint()
    {
        const string prefix = "未連上即時模組。";
        const string unknown = prefix + "請確認遊戲已載入模組，並與修改器使用同一個 Windows 帳戶。";
        try
        {
            var games = Process.GetProcessesByName("SailingEra");
            try
            {
                if (games.Length == 0) return prefix + "尚未偵測到遊戲。請啟動已安裝模組的遊戲，再按連接。";
                if (games.Length > 1) return prefix + "偵測到多個遊戲程序，請只開啟一個已載入模組的遊戲。";
                if (Path.GetDirectoryName(games[0].MainModule?.FileName) is not { } root) return unknown;
                if (!File.Exists(Path.Combine(root, "BepInEx", "plugins", "SailingEra.Bridge.dll")))
                    return prefix + "遊戲已開啟，但在該遊戲的 BepInEx 外掛目錄找不到 SailingEra.Bridge.dll。請啟動已安裝模組的遊戲，無須更換存檔。";
                return prefix + "已找到模組檔。請等遊戲啟動完成，確認其他修改器視窗未占用連線。若仍失敗，請查看 BepInEx 的 LogOutput.log。";
            }
            finally { foreach (var game in games) game.Dispose(); }
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or NotSupportedException or UnauthorizedAccessException)
        {
            return unknown;
        }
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
        catch (Exception ex) when (ex is TimeoutException || ex is OperationCanceledException && !token.IsCancellationRequested)
        {
            bool connected = pipe.IsConnected;
            Dispose();
            token.ThrowIfCancellationRequested();
            throw new TimeoutException(connected
                ? "已連上即時模組，但遊戲回覆逾時。請等遊戲恢復後重新連線，先核對當局狀態。"
                : ConnectionHint(), ex);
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
            "Active", "SupplyLocked", "OwnSpeed", "OwnSupply", "Message", "Fleet"
        };
        foreach (var property in root.EnumerateObject())
            if (!keys.Remove(property.Name)) throw new InvalidDataException("當局狀態含未知或重複欄位。");
        keys.Remove("Fleet"); // 舊模組沒有船體控制。
        if (keys.Count != 0) throw new InvalidDataException("當局狀態不完整。");
        var state = root.Deserialize<RealtimeState>();
        if (state == null || !state.Valid(Game.Supported)) throw new InvalidDataException("當局狀態或遊戲版本不符。");
        return state;
    }

    public void Dispose() => pipe.Dispose();
}
