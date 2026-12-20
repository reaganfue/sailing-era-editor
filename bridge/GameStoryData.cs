using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;

namespace SailingEra;

// 只取 12609440 的公開讀值。IL2CPP 集合不一定實作 CLR IEnumerable，未知型別或缺欄保留未核對。
internal static class GameStoryData
{
    private const BindingFlags Public = BindingFlags.Public | BindingFlags.Instance;

    private static object? Get(object? source, string name)
    {
        try { return source?.GetType().GetProperty(name, Public)?.GetValue(source); }
        catch (Exception ex) when (ex is TargetInvocationException or AmbiguousMatchException) { return null; }
    }

    private static int? Number(object? source, string name, int minimum = 0) =>
        Get(source, name) is int value && value >= minimum ? value : null;

    private static object[]? Rows(object? source, int limit, bool values = true)
    {
        if (source == null || Number(source, "Count") is not int count || count > limit) return null;
        try
        {
            var iterator = source.GetType().GetMethod("GetEnumerator", Type.EmptyTypes)?.Invoke(source, null);
            if (iterator == null) return null;
            var type = iterator.GetType();
            var next = type.GetMethod("MoveNext", Type.EmptyTypes);
            var current = type.GetProperty("Current", Public);
            var rows = new object[count];
            try
            {
                if (next == null || current == null) return null;
                for (int i = 0; i < count; ++i)
                {
                    if (next.Invoke(iterator, null) is not true || current.GetValue(iterator) is not { } row)
                        return null;
                    rows[i] = values ? Get(row, "Value") ?? row : row;
                }
                return next.Invoke(iterator, null) is false && Number(source, "Count") == count ? rows : null;
            }
            finally { type.GetMethod("Dispose", Type.EmptyTypes)?.Invoke(iterator, null); }
        }
        catch (Exception ex) when (ex is TargetInvocationException or AmbiguousMatchException) { return null; }
    }

    // 唯讀列舉發現清單。避開缺鍵時會建立內容的單筆查詢。
    private static int[]? Discoveries(object? source)
    {
        var rows = Rows(source, 4096, false);
        if (rows == null || rows.Any(x => x is not int id || id <= 0)) return null;
        var ids = rows.Cast<int>().ToArray();
        return ids.Distinct().Count() == ids.Length ? ids : null;
    }

    private static StoryObjective[]? Goals(object? collection)
    {
        var rows = Rows(collection, 512);
        if (rows == null) return null;
        var goals = new List<StoryObjective>();
        var keys = new HashSet<(int, int)>();
        foreach (var row in rows)
        {
            if (Number(row, "Id", 1) is not int id || Number(row, "Index", 1) is not int index ||
                Number(row, "Amount") is not int amount || Get(row, "IsDone") is not bool done ||
                Get(row, "IsActive") is not bool active || !keys.Add((id, index))) return null;
            goals.Add(new(id, index, amount, done, active));
        }
        return goals.ToArray();
    }

    private static T[] Select<T>(object? source, string method, int[] ids, Func<int, object?, T?> project)
        where T : class
    {
        if (source == null || ids.Length == 0) return Array.Empty<T>();
        var read = source.GetType().GetMethod(method, new[] { typeof(int) });
        if (read == null || read.IsStatic) return Array.Empty<T>();
        var results = new List<T>();
        foreach (int id in ids)
        {
            try
            {
                if (project(id, read.Invoke(source, new object[] { id })) is { } result) results.Add(result);
            }
            catch (TargetInvocationException) { /* 只略過無法確認的這個 ID。 */ }
        }
        return results.ToArray();
    }

    private static StoryStock[]? Cargo(object? hold, int[] ids)
    {
        const string method = "GetTotalCargoAmount";
        try
        {
            var read = hold?.GetType().GetMethod(method, new[] { typeof(int) });
            if (read == null || read.IsStatic || read.ReturnType != typeof(int)) return null;
            return Select<StoryStock>(hold, method, ids, (id, value) => value is int n && n >= 0 ? new(id, n) : null);
        }
        catch (AmbiguousMatchException) { return null; }
    }

    internal static StoryFrame Read(object data, StoryQuery query, StoryFrame identity)
    {
        var tasks = Get(data, "PlayerTask");
        var doing = Rows(Get(tasks, "DoingTasks"), 4096)?.Select(row => new StoryMission(
            Number(row, "TaskId", 1) ?? 0, Number(row, "CurObjectiveGroup", 1), Number(row, "RemianDays"),
            Goals(Get(row, "TaskObjectives")), Goals(Get(row, "ExtraTaskObjectives")))).ToArray();
        var done = Rows(Get(tasks, "DoneTasks"), 4096)?.Select(row => Number(row, "TaskId", 1) ?? 0).ToArray();
        if (doing != null && (doing.Any(t => t.Id == 0) || doing.DistinctBy(t => t.Id).Count() != doing.Length))
            doing = null;
        if (done != null && (done.Contains(0) || done.Distinct().Count() != done.Length)) done = null;

        var time = Get(data, "WorldTimeDataDB");
        DateOnly? date = Number(time, "GameYear", 1) is int year && year <= 9999 &&
            Number(time, "GameMonth", 1) is int month && month <= 12 &&
            Number(time, "GameDay", 1) is int day && day <= DateTime.DaysInMonth(year, month)
            ? new DateOnly(year, month, day) : null;
        var items = Select<StoryStock>(Get(data, "PlayerBag"), "GetItemAmount", query.Items,
            (id, value) => value is int n && n >= 0 ? new(id, n) : null);
        // 船隊總量已含特級貨品，不能再加入特級小計。
        var cargo = Cargo(Get(data, "PlayerShipHold"), query.Items);
        var roles = Select<StoryRole>(Get(data, "PlayerRole"), "FindHoldRole", query.Roles,
            (id, row) => row == null ? new(id, false, null, null) : Number(row, "RoleId") == id
                ? new(id, true, Number(row, "Level"), Get(row, "IsInTeam") as bool?) : null);
        var clues = Get(data, "ClueData");
        var completed = clues?.GetType().GetMethod("FindCompletedClue", new[] { typeof(int) });
        var known = Select<StoryClue>(clues, "FindClue", query.Clues,
            (id, row) => completed?.Invoke(clues, new object[] { id }) is int value
                ? new(id, row != null, value) : null);
        return identity with
        {
            Date = date, TotalDays = Number(time, "TotalGameDay"), TracingTask = Number(tasks, "TracingTask"),
            Doing = doing, Done = done, Items = items, Roles = roles, Clues = known,
            Cargo = cargo,
            Treasures = Discoveries(Get(Get(data, "TreasureData"), "DiscoveryTreasures")),
            Wrecks = Discoveries(Get(Get(data, "WreckData"), "DiscoveryWreck"))
        };
    }
}
