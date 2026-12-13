using System;
using System.IO;
using System.Linq;

namespace SailingEra;

// 只有上一筆備份到目前這一槽恰為單次跳日，才可重選同一段未結算的日期。
internal sealed class CalendarJump
{
    private readonly SaveFile original;
    internal DateOnly Start { get; }
    internal DateOnly End { get; }

    private CalendarJump(SaveFile original,DateOnly start,DateOnly end)
    {
        this.original=original;
        Start=start;
        End=end;
    }

    internal static CalendarJump Latest(SlotSnapshot current)
    {
        string? path=current.BackupRecords().Select(record=>record.Path)
            .OrderByDescending(Directory.GetLastWriteTimeUtc).FirstOrDefault();
        if (path==null) throw new InvalidDataException("找不到此槽的跳日前備份。");
        var prior=current.PreviewRestore(path);
        var before=new SaveFile(prior.Data,current.Slot);
        var bytes=current.Data;
        var after=new SaveFile(bytes,current.Slot);
        var start=before.ReadCalendar().Day;
        var end=after.ReadCalendar().Day;
        if (start>=end || !current.History.AsSpan().SequenceEqual(prior.History))
            throw new InvalidDataException("最近的備份不符合單次跳日，無法修正。");
        before.VerifyCalendar(bytes,end);
        return new(before,start,end);
    }

    internal void Check(DateOnly target)
    {
        if (target<Start || target>=End)
            throw new InvalidDataException($"只能修正為 {Start:yyyy-MM-dd} 到 {End.AddDays(-1):yyyy-MM-dd} 之間的日期。");
    }

    internal byte[] Build(DateOnly target)
    {
        Check(target);
        return original.WithCalendar(target);
    }

    internal void Verify(byte[] candidate,DateOnly target)
    {
        Check(target);
        original.VerifyCalendar(candidate,target);
    }
}
