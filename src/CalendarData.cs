using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace SailingEra;

internal sealed record CalendarDate(DateOnly Day, int Total, int Events, bool TimedTask)
{
    internal CalendarDate Advance(DateOnly target)
    {
        int days = target.DayNumber - Day.DayNumber;
        if (days == 0) return this;
        if (days < 0) throw new InvalidDataException("倒退日期可能重複結算，僅能試算。");
        if (TimedTask) throw new InvalidDataException("進行中的委託或任務有期限資料，無法確認跳日後的結算。");
        if (Total > int.MaxValue - days) throw new InvalidDataException("累計日數超過存檔欄位範圍。");
        return this with { Day = target, Total = Total + days };
    }
}

internal sealed partial class SaveFile
{
    // FBWorldTime 與存檔索引的實際儲存時間分開。各進度起算日不同，僅能沿用本槽的日差。
    internal CalendarDate ReadCalendar() => ReadCalendar(out _);

    internal (DateOnly Day,int Total) WorldClock()
    {
        var root = Table(Pointer(12), 54);
        int clock = Pointer(root[25]);
        var time = Table(clock, 4);
        Require(Size(clock) == 20 && Pointer(root[24]) == clock + 20 &&
            time.SequenceEqual(new[] { clock + 4, clock + 8, clock + 12, clock + 16 }),
            "日期與累計日的欄位或區段未通過核對。");
        int year = Int(time[0]), month = Int(time[1]), day = Int(time[2]), total = Int(time[3]);
        Require(day <= DateTime.DaysInMonth(year, month) && total >= 0, "遊戲日期或累計日數異常。");
        return (new DateOnly(year,month,day),total);
    }

    internal List<CalendarActivity> ReadTaskCalendar(out bool timed)
    {
        var root=Table(Pointer(12),54);
        var rows = new List<CalendarActivity>();
        int taskTable = Pointer(root[11]);
        var tasks = Table(taskTable, 8, 9);
        var definitions = TaskLimits(tasks[3],14,7);
        // FBGuild.ListDoingTask 只包括已接受的委託。未接清單與已完成紀錄不作跳日判斷。
        var guild = TaskLimits(Table(Pointer(root[37]),5)[3],22,14);
        int? tracked = OptionalInt(taskTable, tasks, 0);
        timed = false;
        foreach (int row in TableVector(tasks[2], 4096))
        {
            var task = Table(row, 5);
            int id = Scalar(row, task[0]);
            Require(id > 0, "任務資料尚未核對，日期僅供查閱。");
            int? group = OptionalInt(row, task, 1), remaining = OptionalInt(row, task, 2);
            int? limit = definitions.TryGetValue(id,out int? expiry) ? expiry : TimedTasks.Contains(id) ? 180 : null;
            if (guild.Remove(id,out var guildLimit) && guildLimit>0) limit=guildLimit;
            if (remaining.HasValue || limit>0) timed = true;
            string state = id == tracked ? "追蹤中" : "進行中";
            rows.Add(new(id, true, group == null ? state : $"{state} · 目標組 {group}", remaining,limit));
        }
        foreach (var (id,limit) in guild)
        {
            if (limit>0) timed=true;
            rows.Add(new(id,true,"行會已接委託",null,limit));
        }
        return rows;
    }

    internal CalendarDate ReadCalendar(out CalendarActivity[] activities)
    {
        var (date,total)=WorldClock();
        var rows=ReadTaskCalendar(out bool timed);
        var root=Table(Pointer(12),54);
        var events = Table(Pointer(root[23]), 2);
        int count = 0;
        foreach (int row in TableVector(events[1], 65536))
        {
            var entry = Table(row, 2);
            int id = Scalar(row, entry[0]);
            Require(id > 0 && entry[1] != 0, "事件資料尚未核對，日期僅供查閱。");
            int groups = 0, flags = 0, set = 0;
            foreach (int condition in TableVector(entry[1], 512))
            {
                int vector = Pointer(Table(condition, 1)[0]);
                int n = Int(vector);
                Require(n is >= 0 and <= 4096, "事件條件數量異常，日期僅供查閱。");
                foreach (byte value in At(vector + 4, n))
                {
                    Require(value <= 1, "有未辨識的事件條件，日期僅供查閱。");
                    set += value;
                }
                groups++;
                flags += n;
            }
            rows.Add(new(id, false, $"進行中 · {groups} 組條件 · 標記 {set}/{flags}", null));
            count++;
        }
        activities = rows.ToArray();
        return new(date, total, count, timed);
    }

    private byte[] BuildCalendar(DateOnly target)
    {
        var before = ReadCalendar();
        var after = before.Advance(target);
        if (after == before) return raw;
        int clock = Pointer(Table(Pointer(12), 54)[25]);
        byte[] copy = (byte[])raw.Clone();
        BinaryPrimitives.WriteInt32LittleEndian(copy.AsSpan(clock + 4), target.Year);
        BinaryPrimitives.WriteInt32LittleEndian(copy.AsSpan(clock + 8), target.Month);
        BinaryPrimitives.WriteInt32LittleEndian(copy.AsSpan(clock + 12), target.Day);
        BinaryPrimitives.WriteInt32LittleEndian(copy.AsSpan(clock + 16), after.Total);
        return copy;
    }

    internal byte[] WithCalendar(DateOnly target)
    {
        byte[] copy = BuildCalendar(target);
        if (ReferenceEquals(copy, raw)) return original;
        byte[] candidate = Packed.Deflate(copy);
        VerifyCalendar(candidate, target);
        return candidate;
    }

    internal void VerifyCalendar(byte[] candidate, DateOnly target)
    {
        var read = new SaveFile(candidate, Slot);
        Require(read.raw.AsSpan().SequenceEqual(BuildCalendar(target)) &&
            read.ReadCalendar() == ReadCalendar().Advance(target),
            "日期或累計日重讀不符，或其他存檔資料有變動。");
    }
}
