using System;

namespace SailingEra;

// 限 Unity 主執行緒。讀檔代數可辨認槽號、Guid、指標均未改變的同槽重讀。
internal readonly record struct GameStoryIdentity(int Load, int Slot, int Scene, long Save,
    IntPtr Player, IntPtr World, IntPtr Tasks, int Hero, int Port);

internal sealed class GameStoryWatch
{
    private GameStoryIdentity? previous;
    internal Guid SessionId { get; private set; }
    private long sequence;

    internal void Invalidate()
    {
        previous = null;
        SessionId = Guid.Empty;
        sequence = 0;
    }

    // 連線中每幀只比對身分。收到查詢才取這一批資料，回覆前重驗身分。
    internal StoryFrame? Read(StoryQuery? query, Func<(GameStoryIdentity Id, object Data)?> current)
    {
        if (query == null && previous == null) return null;
        var player = current();
        if (player == null || previous != null && player.Value.Id != previous)
        {
            Invalidate();
            return null;
        }
        if (query == null) return null;
        var (id, data) = player.Value;
        if (previous == null)
        {
            previous = id;
            SessionId = Guid.NewGuid();
        }
        var frame = new StoryFrame(StoryWire.Build, SessionId, checked(++sequence), id.Hero, id.Scene,
            id.Slot is >= 0 and <= 7 ? id.Slot : null, id.Port, null, null, null, null, null,
            Array.Empty<StoryStock>(), Array.Empty<StoryRole>(), Array.Empty<StoryClue>());
        var snapshot = GameStoryData.Read(data, query, frame);
        if (current()?.Id == id) return snapshot;
        Invalidate();
        return null;
    }
}
