using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace SailingEra;

internal sealed record StoryQuery(int[] Items, int[] Roles, int[] Clues);
internal sealed record StoryRequest(string Protocol, string Build, Guid Id, StoryQuery Query);
internal sealed record StoryReply(string Protocol, string Build, Guid Id, StoryFrame? Frame);
internal sealed record StoryObjective(int Id, int Index, int Amount, bool IsDone, bool IsActive);
internal sealed record StoryMission(int Id, int? Group, int? RemainingDays,
    StoryObjective[]? Objectives, StoryObjective[]? Extra);
internal sealed record StoryStock(int Id, int Count);
internal sealed record StoryRole(int Id, bool Held, int? Level, bool? InTeam);
internal sealed record StoryClue(int Id, bool Held, int Completed);

// null 代表未核對，空陣列代表已讀取空清單。只回傳查到的物品、角色與線索，查無讀值不可推定為 0。
internal sealed record StoryFrame(string Build, Guid SessionId, long Sequence, int Hero, int Scene, int? Slot,
    int Port, DateOnly? Date, int? TotalDays, int? TracingTask, StoryMission[]? Doing, int[]? Done,
    StoryStock[] Items, StoryRole[] Roles, StoryClue[] Clues,
    [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] StoryStock[]? Cargo=null,
    [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] int[]? Treasures=null,
    [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] int[]? Wrecks=null);

internal static class StoryWire
{
    internal const string Name = "SailingEra.Story";
    internal const string Legacy = Name + "/1";
    internal const string Protocol = Name + "/2";
    internal const string Build = "12609440";
    internal const int RequestLimit = 160 * 1024;
    internal const int ReplyLimit = 2 * 1024 * 1024;

    // 遊戲端為 .NET 6，明訂兩端的 DateOnly 格式。
    private sealed class Day : JsonConverter<DateOnly>
    {
        public override DateOnly Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options) =>
            reader.TokenType == JsonTokenType.String && DateOnly.TryParseExact(reader.GetString(),
                "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var value)
                ? value : throw new JsonException();
        public override void Write(Utf8JsonWriter writer, DateOnly value, JsonSerializerOptions options) =>
            writer.WriteStringValue(value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
    }

    private static readonly JsonSerializerOptions Options = new() { Converters = { new Day() } };
    internal static byte[] Encode<T>(T value) => JsonSerializer.SerializeToUtf8Bytes(value, Options);

    // 兩端共用這份唯讀協定，只接受標準序列化。包括巢狀物件的缺欄、重複欄及夾帶命令均拒絕。
    private static T Decode<T>(ReadOnlySpan<byte> bytes, int limit) where T : class
    {
        try
        {
            if (bytes.Length <= limit && JsonSerializer.Deserialize<T>(bytes, Options) is { } value &&
                bytes.SequenceEqual(Encode(value))) return value;
        }
        catch (JsonException ex) { throw new InvalidDataException("當局攻略資料格式錯誤。", ex); }
        throw new InvalidDataException("當局攻略資料長度或欄位不符。");
    }

    private static bool Valid(int[] ids) => ids != null && ids.Length <= 4096 &&
        ids.All(id => id > 0) && ids.Distinct().Count() == ids.Length;

    internal static StoryRequest ReadRequest(byte[] bytes)
    {
        var request = Decode<StoryRequest>(bytes, RequestLimit);
        if (request.Protocol is not (Protocol or Legacy) || request.Build != Build || request.Id == Guid.Empty ||
            request.Query is not { } query || !Valid(query.Items) || !Valid(query.Roles) || !Valid(query.Clues))
            throw new InvalidDataException("當局攻略查詢、版本或編號不符。");
        return request;
    }

    internal static StoryFrame? ReadReply(byte[] bytes, StoryRequest request)
    {
        var reply = Decode<StoryReply>(bytes, ReplyLimit);
        if (reply.Protocol is not (Protocol or Legacy) || reply.Protocol != request.Protocol || reply.Build != Build || reply.Id != request.Id)
            throw new InvalidDataException("遊戲版本或當局攻略查詢編號不符。");
        if (reply.Frame is not { } frame) return null;
        if (request.Protocol == Legacy && (frame.Cargo != null || frame.Treasures != null || frame.Wrecks != null))
            throw new InvalidDataException("當局攻略欄位與協定版本不符。");
        if (!ValidFrame(frame, request.Query)) throw new InvalidDataException("當局攻略進度或來源不符。");
        return frame;
    }

    internal static bool ValidFrame(StoryFrame frame, StoryQuery query)
    {
        static bool Matches<T>(T[] values, int[] ids, Func<T, int> key) where T : class
        {
            var remaining = ids.ToHashSet();
            return values != null && values.All(x => x != null && remaining.Remove(key(x)));
        }
        static bool Goals(StoryObjective[]? goals)
        {
            var ids = new HashSet<(int, int)>();
            return goals == null || goals.Length <= 512 && goals.All(g => g is { Id: > 0, Index: > 0, Amount: >= 0 } &&
                ids.Add((g.Id, g.Index)));
        }
        var tasks = new HashSet<int>();
        return frame.Build == Build && frame.SessionId != Guid.Empty && frame.Sequence > 0 &&
            frame.Hero > 0 && frame.Scene != 0 && frame.Slot is not (< 0 or > 7) && frame.Port >= 0 &&
            frame.TotalDays is not < 0 && frame.TracingTask is not < 0 &&
            (frame.Doing == null || frame.Doing.Length <= 4096 &&
                frame.Doing.All(t => t is { Id: > 0, Group: not <= 0, RemainingDays: not < 0 } && tasks.Add(t.Id) &&
                    Goals(t.Objectives) && Goals(t.Extra))) &&
            (frame.TracingTask is not > 0 || frame.Doing == null || tasks.Contains(frame.TracingTask.Value)) &&
            (frame.Done == null || frame.Done.Length <= 4096 && frame.Done.All(id => id > 0 &&
                id != frame.TracingTask && tasks.Add(id))) &&
            (frame.Cargo == null || Matches(frame.Cargo, query.Items, item => item.Id) && frame.Cargo.All(item => item.Count >= 0)) &&
            (frame.Treasures == null || Valid(frame.Treasures)) && (frame.Wrecks == null || Valid(frame.Wrecks)) &&
            Matches(frame.Items, query.Items, item => item.Id) && frame.Items.All(item => item.Count >= 0) &&
            Matches(frame.Roles, query.Roles, role => role.Id) && frame.Roles.All(role =>
                role.Level is not < 0 && (role.Held || role.Level == null && role.InTeam == null)) &&
            Matches(frame.Clues, query.Clues, clue => clue.Id);
    }
}
