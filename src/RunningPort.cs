using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Threading;

namespace SailingEra;

internal sealed partial class RunningGame
{
    private sealed record PortCell(nint Property, nint Effect, int Bonus);
    private sealed record PortBinding(nint City, nint Entries, PortCell Population, PortCell Technology,
        PortCell Trade, PortCell Contribution)
    {
        internal PortCell Get(PortStat stat) => stat switch
        {
            PortStat.Population => Population, PortStat.Technology => Technology,
            PortStat.Trade => Trade, PortStat.Contribution => Contribution,
            _ => throw new ArgumentOutOfRangeException(nameof(stat))
        };
    }

    internal static int? PortBaseValue(int target, int bonus)
    {
        long value = (long)target - bonus;
        return value is >= 0 and <= int.MaxValue ? (int)value : null;
    }

    internal Receipt ApplyPort(PortChange change, CancellationToken stop)
    {
        lock (gate)
        {
            const string conflict = "未修改。當局或港口資料已改變，請重新核對。";
            const string unknown = "港口修改結果未確認，可能僅部分生效。請先核對遊戲，勿重複操作。";
            if (change.Check(change.Before) is string invalid) return new(false,invalid);
            if (stop.IsCancellationRequested || session != change.Before.Session) return new(false,conflict);
            checkedBuild = null;
            var observed = Detect(true);
            if (change.Check(observed) is string issue) return new(false,issue,observed);
            if (current is not { Port: { } port } before || checkedBuild is not { } build)
                return new(false,conflict);
            foreach (var stat in Enum.GetValues<PortStat>())
            {
                int target = change.Target.Get(stat);
                if (target == change.Original.Get(stat)) continue;
                int bonus = port.Get(stat).Bonus;
                if (PortBaseValue(target,bonus) == null || PortBaseValue(change.Original.Get(stat),bonus) == null)
                    return new(false,$"{PortChange.Name(stat)}受當前修正影響，無法安全設定此目標，未修改。",observed);
            }
            bool sent = false;
            try
            {
                using var game = Process.GetProcessById(build.Id);
                if (game.StartTime.ToUniversalTime() != build.Started || game.ProcessName != "SailingEra")
                    return new(false,conflict);
                using var handle = OpenProcess(0x0010 | 0x0020 | 0x0008, false, game.Id);
                if (handle.IsInvalid) return new(false,"沒有當局寫入權限，未修改。");
                PortFigures? ReadPort()
                {
                    if (game.HasExited || Directory.GetFiles(@"\\.\pipe\",RealtimeRequest.Name).Length != 0) return null;
                    var actual = Snapshot(handle,build.Base);
                    if (actual?.Data.Figures is not { } figures ||
                        actual != (before with { Data = before.Data with { Figures = figures } })) return null;
                    return figures;
                }

                bool Write(PortStat stat, int displayed)
                {
                    var cell = port.Get(stat);
                    if (PortBaseValue(displayed,cell.Bonus) is not int raw) return false;
                    long amount = raw;
                    sent = true;
                    return WriteProcessMemory(handle,cell.Property + 0x18,in amount,4,out var size) && size == 4;
                }

                var outcome = change.Execute(ReadPort,Write,stop);
                var after = Detect(true);
                if (outcome == PortChange.Outcome.Conflict)
                    return new(false,sent ? "寫入未生效，回讀仍為原值。請先核對遊戲。" : conflict,after);
                if (outcome == PortChange.Outcome.Restored && change.Check(after) == null)
                    return new(false,"修改中斷，已回讀確認本次變更已復原。",after);
                if (outcome != PortChange.Outcome.Applied || !change.Matches(after) ||
                    current != (before with { Data = before.Data with { Figures = change.Target } }))
                    return new(false,unknown,after);
                return new(true,$"{WorldPorts.Name(before.Data.Port)}　{change.Preview}　已回讀。請在遊戲確認後另存。",after);
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or Win32Exception or
                IOException or InvalidDataException or UnauthorizedAccessException or NotSupportedException)
            {
                return new(false,sent ? unknown : conflict);
            }
        }
    }
}
