using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace SailingEra;

[Flags]
internal enum FleetEffect
{
    None = 0, Supply = 1, Aging = 2, Hull = 4, Morale = 8, Rigging = 16, Coins = 32, Experience = 64,
    Crew = 128, LandSupply = 256, LandTime = 512
}

internal sealed partial class RunningGame
{
    private const FleetEffect ShipControls = FleetEffect.Aging | FleetEffect.Hull | FleetEffect.Rigging |
        FleetEffect.Morale | FleetEffect.Crew;
    private const FleetEffect LandOnly = FleetEffect.LandSupply | FleetEffect.LandTime;
    private const FleetEffect LandControls = LandOnly | FleetEffect.Morale | FleetEffect.Crew;

    private sealed record Meter(nint Property, Gauge Gauge);
    private sealed record Hull(nint Ship, long Guid, int Type, bool Flagship, nint Property, int Value, int Maximum,
        int Original, Hull? Next, Meter? Morale, Meter? Sail, Meter? Rudder, Meter? Crew, nint Participant);

    private static ShipReading? Readings(Hull? h) => h == null ? null :
        new(h.Type, h.Flagship, h.Value, h.Maximum, h.Original, Readings(h.Next),
            h.Morale?.Gauge, h.Sail?.Gauge, h.Rudder?.Gauge, h.Crew?.Gauge, h.Participant != 0);

    private static bool SameShips(Hull? a, Hull? b)
    {
        while (a != null && b != null)
        {
            if (a.Ship != b.Ship || a.Guid != b.Guid || a.Property != b.Property || a.Type != b.Type ||
                a.Participant != b.Participant || a.Crew?.Property != b.Crew?.Property ||
                a.Flagship != b.Flagship || a.Morale?.Property != b.Morale?.Property ||
                a.Sail?.Property != b.Sail?.Property || a.Rudder?.Property != b.Rudder?.Property) return false;
            a = a.Next;
            b = b.Next;
        }
        return a == null && b == null;
    }

    internal static int SupplySpace(long total, float ratio, int used)
    {
        if (total is <= 0 or > 4096 || !float.IsFinite(ratio) || ratio is < 0 or > 1 || used < 0) return 0;
        int goods = (int)Math.Round(total * ratio, MidpointRounding.ToEven);
        return goods < used ? 0 : (int)total - goods;
    }

    private static int SlotsFor(long amount) => (int)((amount + VoyageResources.PerSlot - 1) / VoyageResources.PerSlot);

    // 先保留增加的補給格。第二步未送出時，只能退回仍屬於同一艦隊且原量未變的預留。
    private bool SetSupply(SafeProcessHandle handle, nint image, Frame before, long target, CancellationToken stop)
    {
        if (before.Data.Supply < 0 || target <= before.Data.Supply || target > (long)before.SupplySlots * VoyageResources.PerSlot ||
            before.Reserved != SlotsFor(before.Data.Supply) || stop.IsCancellationRequested) return false;
        long slots = SlotsFor(target);
        var hold = before.Visit.Hold;
        var expected = before with { Reserved = (int)slots };
        bool extra = slots != before.Reserved;
        if (extra && (!WriteProcessMemory(handle, hold + 0x28, in slots, 4, out var length) || length != 4)) return false;
        bool done = false;
        try
        {
            if (Snapshot(handle, image) != expected || stop.IsCancellationRequested) return false;
            done = WriteProcessMemory(handle, before.Visit.Supply + 0x18, in target, 8, out var written) && written == 8;
            return done;
        }
        finally
        {
            if (extra && !done && SameReservation(Snapshot(handle, image), expected))
            {
                long previous = before.Reserved;
                if (!WriteProcessMemory(handle, hold + 0x28, in previous, 4, out var n) || n != 4 ||
                    !SameReservation(Snapshot(handle, image), before)) throw new InvalidDataException("補給格復原未確認。");
            }
        }
    }

    // 同一份預留不受跨日、其他餘額或船體受損影響。換人、換船隊、補給變動時不可回寫舊格數。
    private static bool SameReservation(Frame? actual, Frame expected) =>
        actual != null && actual.Visit == expected.Visit && actual.Data.Hero == expected.Data.Hero &&
        actual.Data.Port == expected.Data.Port && actual.Reserved == expected.Reserved &&
        actual.Data.Supply == expected.Data.Supply;

    // 比較兩次讀值之間的累計收入差。即使同一輪同時付款及收入，也不抹掉收入。
    internal sealed record BalanceFloor(long Value, long Earned)
    {
        internal BalanceFloor? Observe(long value, long earned)
        {
            if (value < 0 || Value < 0 || Earned < 0 || earned < Earned || earned - Earned > long.MaxValue - Value)
                return null;
            return new(Math.Max(value, Value + (earned - Earned)), earned);
        }
    }

    internal sealed record Watch(Guid Session, FleetEffect Effects, int SupplySlots,
        BalanceFloor? Coins, BalanceFloor? Experience, int? LandFloor = null)
    {
        internal static Watch Start(Status game, FleetEffect effects, Watch? previous = null)
        {
            if (previous?.Session != game.Session) previous = null;
            return new(game.Session, effects, game.SupplySlots,
                effects.HasFlag(FleetEffect.Coins) ? previous?.Coins ?? new(game.Data!.Coins, game.EarnedCoins) : null,
                effects.HasFlag(FleetEffect.Experience) ? previous?.Experience ?? new(game.Data!.Experience, game.EarnedExperience) : null,
                effects.HasFlag(FleetEffect.LandSupply) && game.Land is { } land
                    ? Math.Max(land.Supply, previous?.LandFloor ?? 0) : null);
        }

        // 只從當前場景建立新控制。單一項目暫不可用時，其他項目仍可繼續。
        internal static Watch? Bind(Status? game, FleetEffect requested, Watch? previous)
        {
            if (game?.Data == null || game.Bridge || game.Session == Guid.Empty || requested == FleetEffect.None)
                return null;
            requested &= game.Land != null ? LandControls : ~LandOnly;
            if (game.Land is { Days: < 0 }) requested &= ~FleetEffect.LandTime;
            requested &= ~ShipControls | game.ShipEffects;
            if (game.Data.Port != 0 || game.Battle || !game.SupplyValid) requested &= ~FleetEffect.Supply;
            if (game.Data.Coins < 0 || game.EarnedCoins < 0) requested &= ~FleetEffect.Coins;
            if (game.Data.Experience < 0 || game.EarnedExperience < 0) requested &= ~FleetEffect.Experience;
            if (requested == FleetEffect.None) return null;
            var next = Start(game, requested, previous);
            return next.Accepts(game) ? next : null;
        }

        internal int? LandTarget(Status game) =>
            Effects.HasFlag(FleetEffect.LandSupply) && Accepts(game) &&
            game.Land is { InEvent: false } land && land.Supply < LandFloor ? LandFloor : null;

        internal long? SupplyTarget(Status game) =>
            Effects.HasFlag(FleetEffect.Supply) && Accepts(game) && game.Data!.Supply < game.SupplyLimit
                ? game.SupplyLimit : null;

        internal bool Accepts(Status game) => Session != Guid.Empty && Session == game.Session && !game.Bridge &&
            game.Data != null && Effects != FleetEffect.None &&
            (game.Land == null ? (Effects & LandOnly) == 0 :
                (Effects & ~LandControls) == 0 &&
                (!Effects.HasFlag(FleetEffect.LandTime) || game.Land.Days >= 0) &&
                (!Effects.HasFlag(FleetEffect.LandSupply) || LandFloor >= 0) &&
                game.Land.Supply >= 0 && game.Data.Port == 0 && !game.Battle) &&
            (Effects & ShipControls & ~game.ShipEffects) == 0 &&
            (!Effects.HasFlag(FleetEffect.Supply) || game.Data.Port == 0 && game.SupplyValid &&
                !game.Battle && SupplySlots == game.SupplySlots) &&
            (Coins == null || Coins.Observe(game.Data.Coins, game.EarnedCoins) != null) &&
            (Experience == null || Experience.Observe(game.Data.Experience, game.EarnedExperience) != null);
    }

    internal static (int Value, int Maximum) RestoreHull(int value, int maximum, int original, FleetEffect effects)
    {
        // 沉沒、特殊高值及不完整資料均不介入，原始值永不覆寫。
        if (value <= 0 || value > maximum || original <= 0) return (value, maximum);
        if (effects.HasFlag(FleetEffect.Aging)) maximum = Math.Max(maximum, original);
        return (effects.HasFlag(FleetEffect.Hull) ? maximum : value, maximum);
    }

    internal sealed record Observation(Status Game, Watch? Watch, string? Issue = null);

    internal Observation Poll(Watch watch, CancellationToken stop)
    {
        lock (gate)
        {
            var game = Detect(true);
            if (stop.IsCancellationRequested || !watch.Accepts(game) || current is not { } frame || checkedBuild is not { } build)
                return new(game, null);
            if (watch.Effects.HasFlag(FleetEffect.LandTime) && !HoldLandTime(game, frame, build.Base, stop))
                return new(game, null, "探險計時未能核對，已暫停控制。請關閉「鎖定探險時間」並核對遊戲。");
            var supplyTarget = watch.SupplyTarget(game);
            var landTarget = watch.LandTarget(game);
            watch = watch with
            {
                LandFloor = watch.LandFloor is int floor && game.Land != null ? Math.Max(floor, game.Land.Supply) : null,
                Coins = watch.Coins?.Observe(frame.Data.Coins, frame.EarnedCoins),
                Experience = watch.Experience?.Observe(frame.Data.Experience, frame.EarnedExperience)
            };
            bool refundCoins = watch.Coins?.Value > frame.Data.Coins;
            bool refundExp = watch.Experience?.Value > frame.Data.Experience;
            var effects = frame.Land?.InEvent == true ? FleetEffect.None : watch.Effects & ShipControls;
            bool morale = effects.HasFlag(FleetEffect.Morale);
            bool crew = effects.HasFlag(FleetEffect.Crew);
            bool rigging = effects.HasFlag(FleetEffect.Rigging);
            bool NeedsRepair(Hull h) => h.Value > 0 && (h.Participant != 0) == game.Battle &&
                (morale && h.Morale?.Gauge.NeedsFill == true ||
                 crew && h.Crew?.Gauge.NeedsFill == true ||
                 rigging && h.Sail != null && h.Rudder != null && (h.Sail.Gauge.NeedsFill || h.Rudder.Gauge.NeedsFill) ||
                 RestoreHull(h.Value, h.Maximum, h.Original, effects) != (h.Value, h.Maximum));
            bool repair = false;
            for (var h = frame.Hulls; effects != FleetEffect.None && !repair && h != null; h = h.Next)
                repair = NeedsRepair(h);
            if (landTarget == null && supplyTarget == null && !repair && !refundCoins && !refundExp) return new(game, watch);

            Observation Failed() => new(Detect(true), null, "無法確認全部變更。已停止控制，請核對當局餘額及船況。");
            try
            {
                using var process = Process.GetProcessById(build.Id);
                if (process.StartTime.ToUniversalTime() != build.Started || process.ProcessName != "SailingEra") return Failed();
                using var handle = OpenProcess(0x0010 | 0x0020 | 0x0008, false, process.Id);
                if (handle.IsInvalid || process.HasExited || stop.IsCancellationRequested ||
                    Directory.GetFiles(@"\\.\pipe\", RealtimeRequest.Name).Length != 0)
                    return Failed();
                // 核對期間剛好換場或艙位重算，尚未送出任何變更，下一輪依新資料再判斷。
                if (Snapshot(handle, build.Base) != frame) return new(Detect(true), null);
                // 戰鬥中可能在逐項回補之間再次受傷。每筆立即回讀，其他數值變動就放棄本輪剩餘操作。
                bool continuous = (repair || landTarget != null) &&
                    !refundCoins && !refundExp && supplyTarget == null;
                bool changed = false;
                bool Unchanged()
                {
                    changed = Snapshot(handle, build.Base) != frame;
                    return !changed;
                }
                bool Store(nint address, long amount, nuint size) =>
                    !stop.IsCancellationRequested &&
                    WriteProcessMemory(handle, address, in amount, size, out var written) && written == size &&
                    (!continuous || ReadProcessMemory(handle, address, out var actual, size, out var read) && read == size &&
                        (size == 4 ? (int)actual : actual) == amount);
                Observation Interrupted() => continuous && changed ? new(Detect(true), null) : Failed();

                if (landTarget is int stock)
                {
                    if (frame.Land == null || frame.Visit.LandData == 0 ||
                        !Store(frame.Visit.LandData + 0x2C, stock, 4)) return Failed();
                    frame = frame with { Land = frame.Land with { Supply = stock } };
                }
                if (refundCoins)
                {
                    long target = watch.Coins!.Value;
                    if (stop.IsCancellationRequested ||
                        !WriteProcessMemory(handle, frame.Visit.Coins + 0x18, in target, 8, out var n) || n != 8) return Failed();
                    frame = frame with { Data = frame.Data with { Coins = target } };
                }
                if (refundExp)
                {
                    long target = watch.Experience!.Value;
                    if (Snapshot(handle, build.Base) != frame || stop.IsCancellationRequested ||
                        !WriteProcessMemory(handle, frame.Visit.Experience + 0x18, in target, 8, out var n) || n != 8) return Failed();
                    frame = frame with { Data = frame.Data with { Experience = target } };
                }
                if (supplyTarget is long targetSupply)
                {
                    if (Snapshot(handle, build.Base) != frame) return Failed();
                    if (!SetSupply(handle, build.Base, frame, targetSupply, stop)) return Failed();
                    frame = frame with { Reserved = SlotsFor(targetSupply), Data = frame.Data with { Supply = targetSupply } };
                }
                if (repair)
                {
                    for (var h = frame.Hulls; h != null; h = h.Next)
                    {
                        if (!NeedsRepair(h)) continue;
                        if (morale && h.Morale != null && !FillMeter(h, h.Morale) ||
                            crew && h.Crew != null && !FillMeter(h, h.Crew) ||
                            rigging && h.Sail != null && h.Rudder != null && (!FillMeter(h, h.Sail) || !FillMeter(h, h.Rudder)))
                            return Interrupted();
                        var (value, maximum) = RestoreHull(h.Value, h.Maximum, h.Original, effects);
                        if (value == h.Value && maximum == h.Maximum) continue;
                        if (!Unchanged()) return Interrupted();
                        // 兩個控制獨立。僅在兩欄都需修改時才一起寫入，永遠保留 OriginData。
                        bool both = value != h.Value && maximum != h.Maximum;
                        int offset = value == h.Value ? 0x1C : 0x18;
                        nuint size = both ? 8u : 4u;
                        long amount = both ? ((long)maximum << 32) | (uint)value : value == h.Value ? maximum : value;
                        if (!Store(h.Property + offset, amount, size)) return Failed();
                        frame = frame with { Hulls = Replace(frame.Hulls!, h, item => item with { Value = value, Maximum = maximum }) };
                    }
                }
                bool FillMeter(Hull h, Meter meter)
                {
                    if (!meter.Gauge.NeedsFill) return true;
                    long amount = meter.Gauge.Maximum;
                    if (!Unchanged() || !Store(meter.Property + 0x18, amount, 4)) return false;
                    var full = meter with { Gauge = meter.Gauge with { Value = meter.Gauge.Maximum } };
                    frame = frame with { Hulls = Replace(frame.Hulls!, h, item =>
                        meter == h.Morale ? item with { Morale = full } :
                        meter == h.Crew ? item with { Crew = full } :
                        meter == h.Sail ? item with { Sail = full } : item with { Rudder = full }) };
                    return true;
                }
                var after = Detect(true);
                if (continuous && current != frame) return new(after, null);
                return current == frame && watch.Accepts(after) ? new(after, watch) :
                    new(after, null, "回讀時艦隊狀態有變，已停止控制。請核對遊戲。");
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or Win32Exception or
                IOException or InvalidDataException or UnauthorizedAccessException or NotSupportedException)
            {
                return Failed();
            }
        }

        static Hull Replace(Hull first, Hull target, Func<Hull,Hull> update) =>
            first.Property == target.Property ? update(first) : first with { Next = Replace(first.Next!, target, update) };
    }
}
