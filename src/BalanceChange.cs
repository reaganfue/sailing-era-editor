using System;

namespace SailingEra;

internal enum BalanceKind { Coins = 1, Experience = 2, Supply = 4 }

// 只設定一項最終餘額。其他兩項、累計收入、日期及船隊配置必須保持不變。
internal sealed record BalanceChange(RunningGame.Status Before, BalanceKind Kind, long Target)
{
    internal string Name => Kind switch
    {
        BalanceKind.Coins => "金幣",
        BalanceKind.Supply => "水糧",
        BalanceKind.Experience => "艦隊歷練",
        _ => throw new ArgumentOutOfRangeException(nameof(Kind))
    };

    internal long Original => Kind switch
    {
        BalanceKind.Coins => Before.Data!.Coins,
        BalanceKind.Supply => Before.Data!.Supply,
        BalanceKind.Experience => Before.Data!.Experience,
        _ => throw new ArgumentOutOfRangeException(nameof(Kind))
    };

    internal int ResultSlots => Kind == BalanceKind.Supply ? Before.SupplySlots : Before.Reserved;

    private bool SameVisit(RunningGame.Status now) =>
        Before.Session != Guid.Empty && now.Session == Before.Session && now.Id == Before.Id &&
        now.Started == Before.Started && !now.Bridge && !Before.Bridge && now.Data != null &&
        Before.Data is { Port: > 0 } data && now.Data.Port == data.Port && now.Data.Hero == data.Hero &&
        now.Data.Date == data.Date && now.SupplySlots == Before.SupplySlots;

    // 金額是絕對目標，玩家輸入期間的收入或消費不改變目標。仍要核對原當局與其他欄位。
    internal BalanceChange WithLatestCoins(RunningGame.Status now) =>
        Kind == BalanceKind.Coins && SameVisit(now) && now.Reserved == Before.Reserved &&
        now.Data == (Before.Data! with { Coins = now.Data!.Coins }) ? this with { Before = now } : this;

    internal string? Check(RunningGame.Status now)
    {
        if (!SameVisit(now)) return "當局或場景已變更，請重新核對。";
        if (!Enum.IsDefined(Kind)) return "不支援這項資源。";
        if (now.Data != Before.Data || now.Reserved != Before.Reserved) return "當局數值已變動，請按「重設」重新核對。";
        if (Kind == BalanceKind.Supply)
        {
            if (!Before.SupplyValid) return "無法核對補給容量或占用格數，暫停補充。";
            if (Target != Before.SupplyLimit) return "水糧只能補至目前艦隊上限。";
            return Target == Original ? "水糧已滿。" : null;
        }
        if (Target is < 1 or > SaveFile.Maximum)
            return $"請輸入 1 至 {Game.Number(SaveFile.Maximum)} 的整數。";
        return Target == Original ? "與目前餘額相同，無須修改。" : null;
    }

    internal bool Matches(RunningGame.Status now) => SameVisit(now) && now.Reserved == ResultSlots && now.Data == (Kind switch
    {
        BalanceKind.Coins => Before.Data! with { Coins = Target },
        BalanceKind.Supply => Before.Data! with { Supply = Target },
        BalanceKind.Experience => Before.Data! with { Experience = Target },
        _ => null
    });
}
