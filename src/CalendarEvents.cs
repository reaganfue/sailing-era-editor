using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace SailingEra;

internal sealed record CalendarActivity(int Id, bool IsTask, string State, int? Remaining);
internal sealed record CalendarTaskTitle(string Name, int? Duration);

internal sealed partial class SaveFile
{
    // 本機 Task.Title 與存檔 DicDynamicTask.Title 都是翻譯鍵。只用當前槽的動態定義覆蓋靜態任務。
    private static readonly Lazy<(Dictionary<int,CalendarTaskTitle> Tasks, Dictionary<string,string> Names)>
        CalendarTitles = new(LoadCalendarTitles);

    private static (Dictionary<int,CalendarTaskTitle>, Dictionary<string,string>) LoadCalendarTitles()
    {
        byte[] data;
        try { data = ShipImages.ReadTextAssets(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            return (new(), new());
        }
        // ReadTextAssets 已核對 Build 12609440、資源雜湊與長度。兩張表皆由第一欄向量索引。
        int Read(int p) => BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(p,4));
        int Follow(int p) => p + Read(p);
        int Field(int row, int index)
        {
            int offset = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(row - Read(row) + 4 + index * 2,2));
            return offset == 0 ? 0 : row + offset;
        }
        IEnumerable<int> Rows(int root)
        {
            int vector = Follow(Field(Follow(root),0));
            for (int j = 0; j < Read(vector); ++j) yield return Follow(vector + 4 + j * 4);
        }
        string Text(int p)
        {
            int start = Follow(p);
            return Encoding.UTF8.GetString(data,start + 4,Read(start));
        }
        var names = new Dictionary<string,string>(StringComparer.Ordinal);
        foreach (int row in Rows(27696832))
        {
            string key = Text(Field(row,0));
            if (key.StartsWith("Task_",StringComparison.Ordinal) || key.StartsWith("Guild_Task_",StringComparison.Ordinal))
                names.Add(key,Text(Field(row,1)));
        }
        var tasks = new Dictionary<int,CalendarTaskTitle>();
        foreach (int row in Rows(24947312))
        {
            int duration = Field(row,7);
            if (names.TryGetValue(Text(Field(row,2)),out string? title))
                tasks.Add(Read(Field(row,0)),new(title,duration == 0 ? null : Read(duration)));
        }
        return (tasks,names);
    }

    internal Dictionary<int,CalendarTaskTitle> ReadCalendarTaskTitles()
    {
        var (tasks,names) = CalendarTitles.Value;
        var titles = new Dictionary<int,CalendarTaskTitle>(tasks);
        int dynamicTasks = Table(Pointer(Table(Pointer(12),54)[11]),8,9)[3];
        if (dynamicTasks == 0) return titles;
        var seen = new HashSet<int>();
        foreach (int row in TableVector(dynamicTasks,4096))
        {
            var fields = Table(row,14);
            int id = Scalar(row,fields[0]);
            Require(id > 0 && seen.Add(id),"動態任務編號異常或重複。");
            int p = Pointer(fields[2]);
            int length = Int(p);
            Require(length is > 0 and <= 512 && At(p + 4,length + 1)[length] == 0,"動態任務名稱格式不符。");
            string key = Encoding.UTF8.GetString(At(p + 4,length));
            titles[id] = new(names.GetValueOrDefault(key) ?? "未核對",OptionalInt(row,fields,7));
        }
        return titles;
    }
}
