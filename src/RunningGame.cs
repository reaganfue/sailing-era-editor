using System;
using System.Diagnostics;
using System.ComponentModel;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace SailingEra;

// Steam 12609440 x64。Detect 只讀，單次修改與玩家啟用的持續控制分開核對。
internal sealed partial class RunningGame
{
    internal sealed record PortFigures(int Population, int Technology, int Trade, int Contribution,
        bool ContributionKnown = true)
    {
        internal int Get(PortStat stat) => stat switch
        {
            PortStat.Population => Population, PortStat.Technology => Technology,
            PortStat.Trade => Trade, PortStat.Contribution => Contribution,
            _ => throw new ArgumentOutOfRangeException(nameof(stat))
        };

        internal PortFigures Set(PortStat stat, int value) => stat switch
        {
            PortStat.Population => this with { Population = value },
            PortStat.Technology => this with { Technology = value },
            PortStat.Trade => this with { Trade = value },
            PortStat.Contribution => this with { Contribution = value },
            _ => throw new ArgumentOutOfRangeException(nameof(stat))
        };
    }
    internal sealed record Overview(int Hero, int Port, long Coins, long Supply, long Experience, DateOnly Date,
        PortFigures? Figures = null);
    internal sealed record Gauge(int Value, int Maximum)
    {
        internal bool NeedsFill => Value >= 0 && Value < Maximum;
    }
    internal sealed record ShipReading(int Type, bool Flagship, int Value, int Maximum, int Original, ShipReading? Next,
        Gauge? Morale = null, Gauge? Sail = null, Gauge? Rudder = null, Gauge? Crew = null, bool Fighting = false);
    internal sealed record Expedition(int Map, int Supply, bool InEvent, int Days = -1);
    internal sealed record Status(int Id, DateTime Started, string Title, string Detail, bool Bridge,
        Overview? Data = null, Guid Session = default, int Reserved = 0, int SupplySlots = 0,
        int ShipCount = 0, int Aged = 0, int Damaged = 0, bool Battle = false, ShipReading? Readings = null,
        long EarnedCoins = 0, long EarnedExperience = 0, Expedition? Land = null)
    {
        internal long SupplyLimit => (long)SupplySlots * VoyageResources.PerSlot;
        internal bool SupplyValid => Land == null && Data is { Supply: >= 0 } data && SupplySlots > 0 &&
            data.Supply <= SupplyLimit && Reserved == SlotsFor(data.Supply);
        internal bool HasCombatShips => Battle && ShipEffects != FleetEffect.None;

        // 海戰只接受已核對的參戰船。每項屬性獨立判定，缺水手上限不影響士氣或船體。
        internal FleetEffect ShipEffects
        {
            get
            {
                if (Data == null || Battle && (Land != null || Data.Port != 0)) return FleetEffect.None;
                var available = FleetEffect.None;
                for (var h = Readings; h != null; h = h.Next)
                {
                    if (h.Value <= 0 || h.Fighting != Battle) continue;
                    if (h.Maximum > 0 && h.Original > 0) available |= FleetEffect.Hull | FleetEffect.Aging;
                    if (h.Morale != null) available |= FleetEffect.Morale;
                    if (h.Crew != null) available |= FleetEffect.Crew;
                    if (h.Sail != null && h.Rudder != null) available |= FleetEffect.Rigging;
                }
                return available;
            }
        }
    }
    private sealed record Visit(nint Player, long Save, nint Scene, nint Team, nint Hold, nint Wallet,
        nint Coins, nint Supply, nint Experience, long TeamId, nint Ships, nint Sailing, int OceanMode, nint BattleTeam, nint LandData, int LandMap);
    private sealed record Frame(Visit Visit, Overview Data, int Reserved, bool InBattle,
        long EarnedCoins, long EarnedSupply, long EarnedExperience, int SupplySlots, Hull? Hulls, Expedition? Land,
        PortBinding? Port);
    private readonly object gate = new();
    private Frame? current;
    private Guid session;
    private (int Id, DateTime Started, nint Base)? checkedBuild;
    private bool compatible;

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern SafeProcessHandle OpenProcess(uint access, bool inherit, int id);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool ReadProcessMemory(SafeProcessHandle game, nint location,
        out long value, nuint size, out nuint bytesRead);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool WriteProcessMemory(SafeProcessHandle game, nint amount,
        in long value, nuint size, out nuint bytesWritten);

    private static bool Matches(string path, string hash)
    {
        using var file = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(file)) == hash;
    }

    internal Status Detect(bool readValues)
    {
        lock (gate)
        {
            var status = Inspect(readValues);
            if (status.Session == Guid.Empty) { current = null; session = Guid.Empty; }
            return status;
        }
    }

    private Status Inspect(bool readValues)
    {
        try
        {
            var games = Process.GetProcessesByName("SailingEra");
            try
            {
                if (games.Length == 0)
                    return new(0, default, "等待遊戲", "請從 Steam 啟動《風帆紀元》，讀入進度後會自動顯示當局。", false);
                if (games.Length > 1)
                    return new(0, default, "多個遊戲", "偵測到多個遊戲程序，請只開啟一個《風帆紀元》。", false);
                var game = games[0];
                var started = game.StartTime.ToUniversalTime();
                var root = Path.GetDirectoryName(game.MainModule?.FileName);
                if (root == null) throw new IOException();
                var assembly = game.Modules.Cast<ProcessModule>().FirstOrDefault(m =>
                    string.Equals(m.FileName, Path.Combine(root, "GameAssembly.dll"),StringComparison.OrdinalIgnoreCase));
                if (assembly == null)
                    return new(game.Id, started, "啟動中", "等待遊戲載入。", false);
                var key = (game.Id, started, assembly.BaseAddress);
                if (key != checkedBuild)
                {
                    if (checkedBuild != null) current = null;
                    compatible = Matches(assembly.FileName, "3509793B6B9EC542A5AE36B277D7EDC56A2EB4C8ABD43B0B5CE55ED1F2ABEBA2") &&
                        Matches(Path.Combine(root, @"SailingEra_Data\il2cpp_data\Metadata\global-metadata.dat"),
                            "F25D129FE68F65AAC5D3BFE35F47F695EEAD4E73993133D1F3931879D8BD198A") &&
                        Matches(Path.Combine(root, @"SailingEra_Data\app.info"),
                            "BEFB8A90EE2129DC2EC36B8E637F9548B5EBD7F1E95CE41C4892CC71A8D827A2");
                    checkedBuild = key;
                }
                if (!compatible)
                    return new(game.Id, started, "版本不符", "遊戲檔案與支援的 Steam 版本不符，已停止讀取。", false);
                if (!readValues)
                    return new(game.Id, started, "遊戲已開啟", "開啟「即時修改」可自動讀取當局。", false);
                bool bridge = Directory.GetFiles(@"\\.\pipe\", RealtimeRequest.Name).Length > 0;
                using var handle = OpenProcess(0x0010, false, game.Id); // PROCESS_VM_READ
                if (handle.IsInvalid || game.HasExited)
                    return new(game.Id, started, "無法讀取", "請確認遊戲與修改器使用同一個 Windows 帳戶。", bridge);
                try
                {
                    var first = Snapshot(handle, assembly.BaseAddress);
                    if (first != null && first == Snapshot(handle, assembly.BaseAddress) && !game.HasExited)
                    {
                        if (bridge || first.Visit.Team == 0 || first.InBattle && first.Data.Port > 0)
                            return new(game.Id, started, "當局唯讀", "正在切場、使用模組或無法核對主角艦隊。", bridge, first.Data);
                        if (current?.Visit != first.Visit || current.Data.Hero != first.Data.Hero ||
                            current.Data.Port != first.Data.Port || current.Port != first.Port ||
                            !SameShips(current.Hulls,first.Hulls)) session = Guid.NewGuid();
                        current = first;
                        int count = 0, aged = 0, damaged = 0;
                        for (var hull = first.Hulls; hull != null; hull = hull.Next)
                        {
                            count++;
                            if (hull.Maximum < hull.Original) aged++;
                            if (hull.Value < hull.Maximum) damaged++;
                        }
                        return new(game.Id, started, "原版當局", first.Data.Port > 0
                            ? "資源只改當局。航行水糧在港內待命，出港自動補滿。" : first.Land != null
                            ? "探險補給與船上水糧分開計算。事件期間暫停回補。" : "海上只控制目前的主角艦隊。切場會重新核對，切頁不中斷。",
                            false, first.Data, session, first.Reserved, first.SupplySlots, count, aged, damaged, first.InBattle,
                            Readings(first.Hulls), first.EarnedCoins, first.EarnedExperience, first.Land);
                    }
                }
                catch (InvalidDataException) { /* 讀檔或切場期間的物件可能已失效，下一次重新核對。 */ }
                return new(game.Id, started, "已偵測遊戲", "等待遊戲載入進度或完成切場。", bridge);
            }
            finally { foreach (var game in games) game.Dispose(); }
        }
        catch (Exception ex) when (ex is Win32Exception or IOException or UnauthorizedAccessException or InvalidOperationException or NotSupportedException)
        {
            return new(0, default, "無法辨識", "請確認遊戲已啟動，且與修改器使用同一個 Windows 帳戶。", false);
        }
    }

    private int lastPortIndex;

    internal sealed record Receipt(bool Verified, string Message, Status? After = null);

    internal Receipt Apply(BalanceChange change, CancellationToken stop)
    {
        lock (gate)
        {
            const string conflict = "當局或餘額已變動，未修改。請重新核對。";
            const string unknown = "未確認寫入結果。請先核對遊戲中的餘額，勿重複操作。";
            if (change.Check(change.Before) is string invalid) return new(false, invalid);
            if (stop.IsCancellationRequested || session != change.Before.Session) return new(false, conflict);

            // 提交重新核對遊戲檔，重新讀取當局。輸入資料不提供位置或程序控制代碼。
            checkedBuild = null;
            var observed = Detect(true);
            change = change.WithLatestCoins(observed);
            if (change.Kind == BalanceKind.Coins && change.Matches(observed))
                return new(true, $"金幣已是 {Game.Number(change.Target)}，無須重寫。", observed);
            if (change.Check(observed) is string reason) return new(false, reason, observed);
            if (current is not { } before || checkedBuild is not { } build) return new(false, conflict);
            bool sent = false;
            try
            {
                using var game = Process.GetProcessById(build.Id);
                if (game.StartTime.ToUniversalTime() != build.Started || game.ProcessName != "SailingEra")
                    return new(false, conflict);
                using var handle = OpenProcess(0x0010 | 0x0020 | 0x0008, false, game.Id);
                if (handle.IsInvalid) return new(false, "沒有當局寫入權限，未修改。");
                if (game.HasExited || Snapshot(handle, build.Base) != before ||
                    Directory.GetFiles(@"\\.\pipe\", RealtimeRequest.Name).Length != 0)
                    return new(false, conflict);

                var row = change.Kind switch
                {
                    BalanceKind.Coins => before.Visit.Coins,
                    BalanceKind.Experience => before.Visit.Experience,
                    BalanceKind.Supply => before.Visit.Supply,
                    _ => 0
                };
                // 只允許 PlayerCurrencyData.Amount，保留相鄰的 EarningAmount。
                if (row == 0 || !ReadProcessMemory(handle, row + 0x10, out long id, 4, out var n) ||
                    n != 4 || (int)id != (int)change.Kind ||
                    !ReadProcessMemory(handle, row + 0x18, out long value, 8, out n) || n != 8 ||
                    value != change.Original || stop.IsCancellationRequested) return new(false, conflict);
                long target = change.Target;
                sent = true;
                if (change.Kind == BalanceKind.Supply
                    ? !SetSupply(handle, build.Base, before, target, stop)
                    : !WriteProcessMemory(handle, row + 0x18, in target, 8, out var size) || size != 8)
                    return new(false, unknown);
                var after = Detect(true);
                if (!change.Matches(after) || current != (before with { Data = after.Data!, Reserved = change.ResultSlots }))
                    return new(false, unknown, after);
                return new(true, $"{change.Name}　{Game.Number(change.Original)} → {Game.Number(target)}　已回讀。請在遊戲確認，另存後才保留。", after);
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or Win32Exception or
                IOException or InvalidDataException or UnauthorizedAccessException or NotSupportedException)
            {
                return new(false, sent ? unknown : conflict);
            }
        }
    }

    private Frame? Snapshot(SafeProcessHandle game, nint image)
    {
        long Read(nint address, nuint size = 8)
        {
            if (address < 0x10000 || !ReadProcessMemory(game, address, out long value, size, out var read) || read != size)
                throw new InvalidDataException();
            return size == 1 ? (byte)value : value;
        }
        int Int(nint address) => (int)Read(address, 4);
        nint Ref(nint address)
        {
            long ptr = Read(address);
            if (ptr < 0x10000 || (ptr & 7) != 0) throw new InvalidDataException();
            return (nint)ptr;
        }

        // GameManager.PlayerState 與 Singleton<PlayerDataManager> 的靜態欄位。
        var state = Ref(Ref(image + 0x3073F70) + 0xB8);
        if (Int(state + 0x10) != 3) return null;
        var singleton = Ref(Ref(image + 0x3056650) + 0xB8);
        if (Read(singleton, 1) != 1) return null;
        var manager = Ref(singleton + 8);
        var player = Ref(manager + 0x18);
        long save = Read(player + 0x10);
        // 停靠旗標可能為假但人仍在港內，使用場景與 StayInPortId 雙重確認。
        var world = Ref(Ref(Ref(image + 0x30724F8) + 0xB8));
        var scene = Ref(world + 0x18);
        int kind = Int(scene + 0x20);
        if (Read(world + 0x28, 1) != 0 || Read(scene + 0x40, 1) != 1 || kind is not (3 or 5 or 6)) return null;
        Expedition? land = null;
        nint landData = 0;
        if (kind == 6)
        {
            // LandScene、LandMapRoot 與當次 LandData 必須指向同一張地圖。
            var landStatic = Ref(Ref(image + 0x305D580) + 0xB8);
            if (Read(landStatic, 1) != 1) return null;
            var explorer = Ref(landStatic + 8);
            if (Read(explorer + 0x40, 1) != 1) return null;
            landData = Ref(explorer + 0x10);
            int map = Int(scene + 0x48), stock = Int(landData + 0x2C);
            if (map <= 0 || stock < 0 || Int(Ref(explorer + 0x18) + 0x48) != map ||
                Int(landData + 0x18) != map || Int(Ref(landData + 0xC0) + 0x10) != map ||
                Read(landData + 0x30, 1) != 0 || Read(landData + 0xB4, 1) != 0) return null;
            land = new(map, stock, Read(landData + 0x38, 1) != 0, Int(landData + 0xC8));
        }
        int portId = kind == 3 ? Int(Ref(player + 0x20) + 0x2C) : 0;
        var calendar = Ref(player + 0xA8);
        int year = Int(calendar + 0x20), month = Int(calendar + 0x24), day = Int(calendar + 0x28);
        if (year is < 1 or > 9999 || month is < 1 or > 12 || day < 1 || day > DateTime.DaysInMonth(year, month))
            return null;
        var heroes = Ref(Ref(player + 0x58) + 0x28);
        if (Int(heroes + 0x18) < 1) return null;
        int hero = Int(Ref(Ref(heroes + 0x10) + 0x20) + 0x1C);
        if ((kind == 3 && portId <= 0) || hero <= 0) return null;

        // PlayerCurrencyDB.Currenys。依 ID 取值，不假設清單順序。
        var wallet = Ref(Ref(player + 0x28) + 0x20);
        if (Int(wallet + 0x18) != 3) return null;
        var items = Ref(wallet + 0x10);
        long? coins = null, supply = null, experience = null;
        nint coinRow = 0, supplyRow = 0, expRow = 0;
        for (int i = 0; i < 3; ++i)
        {
            var row = Ref(items + 0x20 + i*8);
            switch (Int(row + 0x10))
            {
                case 1: coinRow = row; coins = Read(row + 0x18); break;
                case 2: expRow = row; experience = Read(row + 0x18); break;
                case 4: supplyRow = row; supply = Read(row + 0x18); break;
                default: return null;
            }
        }
        if (experience == null || coins == null || supply == null || Int(state + 0x10) != 3 || Ref(manager + 0x18) != player)
            return null;
        PortFigures? figures = null;
        PortBinding? binding = null;
        if (portId > 0)
        {
            try { figures = PortStats(); }
            catch (InvalidDataException) { figures = null; }
        }
        // 主角艦隊的 CargoBag.LockedCapacity 是已占用的補給格數。切場期間只保留查閱。
        nint team = 0, hold = 0, ships = 0, sailing = 0;
        long teamId = 0;
        int reserved = 0, supplySlots = 0;
        Hull? hulls = null;
        int oceanMode = 0;
        nint battleTeam = 0;
        bool inBattle = true;
        try
        {
            team = Ref(Ref(player + 0x48) + 0x20);
            teamId = Read(team + 0x18);
            ships = Ref(team + 0x30);
            hold = Ref(team + 0x40);
            reserved = Int(hold + 0x28);
            var opponents = Ref(Ref(player + 0x68) + 0x38);
            inBattle = Int(opponents + 0x18) != 0;
            if (kind == 6 && inBattle) return null;
            if (kind == 5)
            {
                var phase = Ref(scene + 0x30);
                int mode = Int(phase + 0x18);
                if (Ref(phase + 0x10) != scene || mode is not (1 or 2 or 3)) return null;
                oceanMode = mode;
                inBattle |= mode != 1;
                sailing = Ref(scene + 0xF0);
            }
            try { supplySlots = Capacity(); } catch (InvalidDataException) { supplySlots = 0; }
            try { hulls = Ships(); } catch (InvalidDataException) { hulls = null; }
        }
        catch (InvalidDataException) { team = 0; }
        return new(new(player, save, scene, team, hold, wallet, coinRow, supplyRow, expRow, teamId, ships, sailing, oceanMode, battleTeam, landData, land?.Map ?? 0),
            new(hero, portId, coins.Value, supply.Value, experience.Value, new DateOnly(year, month, day), figures),
            reserved, inBattle, Read(coinRow + 0x20), Read(supplyRow + 0x20), Read(expRow + 0x20), supplySlots, hulls, land, binding);

        int Capacity()
        {
            var props = Ref(hold + 0x10);
            var pairs = Ref(props + 0x18);
            int length = Int(props + 0x20);
            if (length is < 1 or > 256 || length > Int(pairs + 0x18)) return 0;
            for (int i = 0; i < length; ++i)
            {
                var pair = pairs + 0x20 + i * 24;
                if (Int(pair) < 0 || Int(pair + 8) != 1) continue;
                var prop = Ref(pair + 16);
                if (Int(prop + 0x10) != 1 || Int(prop + 0x14) != 1) return 0;
                long total = Int(prop + 0x18);
                // PointProperty 的固定值效果。未知公式與百分比不能推估。
                if (Read(prop + 0x20) != 0)
                {
                    var effects = Ref(prop + 0x20);
                    int count = Int(effects + 0x20);
                    if (count is < 0 or > 4096) return 0;
                    if (count > 0)
                    {
                        var entries = Ref(effects + 0x18);
                        if (count > Int(entries + 0x18)) return 0;
                        for (int j = 0; j < count; ++j)
                        {
                            var entry = entries + 0x20 + j * 24;
                            if (Int(entry) < 0) continue;
                            var effect = Ref(entry + 16);
                            if (Int(effect + 0x18) != 1) return 0;
                            total += Int(effect + 0x1C);
                        }
                    }
                }
                return SupplySpace(total, BitConverter.Int32BitsToSingle(Int(hold + 0x2C)), Int(Ref(hold + 0x20) + 0x18));
            }
            return 0;
        }

        // 只有海戰及接舷階段可用戰場資料。僅跟隨玩家隊伍的旗艦及成員，不遍歷其他陣營。
        Dictionary<long, (nint Ship, nint Entity)> CombatShips()
        {
            var result = new Dictionary<long, (nint, nint)>();
            if (oceanMode is not (2 or 3)) return result;
            var focus = Ref(scene + 0xD0);
            if (Ref(focus + 0x18) != team || Read(focus + 0x24, 1) != 1 ||
                Int(focus + 0x40) != 2 || Read(focus + 0x74, 1) != 0) return result;
            var members = Ref(focus + 0x38);
            int count = Int(members + 0x18);
            if (count is < 0 or > 64) return result;
            var items = Ref(members + 0x10);
            if (count > Int(items + 0x18)) return result;
            for (int i = -1; i < count; i++)
            {
                var context = (nint)Read(i < 0 ? focus + 0x30 : items + 0x20 + i * 8);
                if (context == 0 || Read(context + 0x2C, 1) != 0) continue;
                var entity = Ref(context + 0x38);
                if (Int(entity + 0x50) != 0 || Ref(entity + 0x58) != focus || Ref(entity + 0x68) != team) continue;
                var instance = Ref(entity + 0x40);
                if (Read(instance + 0x30, 1) != 1) continue;
                long id = Read(instance + 0x18);
                if (id == 0 || result.TryGetValue(id, out var prior) && prior != (instance, entity))
                    throw new InvalidDataException();
                result[id] = (instance, entity);
            }
            battleTeam = focus;
            return result;
        }

        Hull? Ships()
        {
            Dictionary<long, (nint Ship, nint Entity)> combat;
            try { combat = CombatShips(); }
            catch (InvalidDataException) { combat = new(); }
            int length = Int(ships + 0x18);
            var entries = Ref(ships + 0x10);
            if (length is < 1 or > 64 || length > Int(entries + 0x18)) return null;
            Hull? head = null;
            int flags = 0;
            for (int i = length-1; i >= 0; --i)
            {
                var ship = Ref(entries + 0x20 + i * 8);
                long guid = Read(ship + 0x18);
                nint participant = 0;
                if (combat.TryGetValue(guid, out var actor) && Read(ship + 0x30, 1) == 1 &&
                    Int(ship + 0x20) == Int(actor.Ship + 0x20) && Read(ship + 0x31, 1) == Read(actor.Ship + 0x31, 1))
                {
                    ship = actor.Ship;
                    participant = actor.Entity;
                }
                var hp = Ref(ship + 0x108);
                if (Int(hp + 0x10) != 1 || Int(hp + 0x14) != 2) return null;
                bool flagship = Read(ship + 0x31, 1) == 1;
                if (flagship) flags++;
                for (var other = head; other != null; other = other.Next)
                    if (other.Guid == guid || other.Property == hp) return null;
                head = new(ship, guid, Int(ship + 0x20), flagship, hp, Int(hp + 0x18), Int(hp + 0x1C), Int(hp + 0x20), head,
                    MeterAt(ship + 0x158,18), MeterAt(ship + 0x120,4), MeterAt(ship + 0x118,3),
                    guid != 0 && Read(ship + 0x30, 1) == 1 ? MeterAt(ship + 0xD0,8) : null, participant);
            }
            return flags == 1 ? head : null;

            Meter? MeterAt(nint field, int expectedId)
            {
                try
                {
                    var p = Ref(field);
                    if (Int(p + 0x10) != expectedId || Int(p + 0x14) != 2) return null;
                    int value = Int(p + 0x18), maximum = Int(p + 0x1C);
                    return value < 0 || maximum <= 0 ? null : new Meter(p, new(value, maximum));
                }
                catch (InvalidDataException) { return null; }
            }
        }

        PortFigures? PortStats()
        {
            // WorldPortHoldDB.PortDatas 是集合。只快取索引，每次都核對當前港口 ID。
            var ports = Ref(Ref(player + 0x78) + 0x30);
            var slots = Ref(ports + 0x18);
            int count = Int(ports + 0x24);
            if (count is < 1 or > 1024 || count > Int(slots + 0x18)) return null;
            for (int i = 0; i < count; i++)
            {
                int index = (lastPortIndex + i) % count;
                var slot = slots + 0x20 + index * 16;
                if (Int(slot) < 0) continue;
                var city = Ref(slot + 8);
                if (Int(city + 0x18) != portId) continue;
                lastPortIndex = index;
                var properties = Ref(city + 0x10);
                var entries = Ref(properties + 0x18);
                int length = Int(properties + 0x20);
                if (length is < 4 or > 256 || length > Int(entries + 0x18)) return null;
                PortCell? population = null, technology = null, trade = null, contribution = null;
                var values = new PortFigures(0,0,0,0);
                for (int j = 0; j < length; j++)
                {
                    var pair = entries + 0x20 + j * 24;
                    if (Int(pair) < 0) continue;
                    int id = Int(pair + 8);
                    if (id is not (1 or 2 or 3 or 20)) continue;
                    var property = Ref(pair + 16);
                    if (Int(property + 0x10) != id || Int(property + 0x14) != (id == 20 ? 1 : 2)) return null;
                    // 發展值含當前修正。貢獻有額外效果時不能把基礎值當成最終值。
                    nint effect = 0;
                    int bonus = 0;
                    if (id != 20)
                    {
                        effect = Ref(property + 0x38);
                        bonus = Int(effect + 0x14);
                    }
                    else if (Read(property + 0x20) != 0)
                    {
                        effect = Ref(property + 0x20);
                        int used = Int(effect + 0x20), free = Int(effect + 0x2C);
                        if (used < 0 || free < 0 || free != used)
                            values = values with { ContributionKnown = false };
                    }
                    long value = (long)Int(property + 0x18) + bonus;
                    if (value is < 0 or > int.MaxValue) return null;
                    var cell = new PortCell(property,effect,bonus);
                    switch (id)
                    {
                        case 1 when population == null: population = cell; break;
                        case 2 when technology == null: technology = cell; break;
                        case 3 when trade == null: trade = cell; break;
                        case 20 when contribution == null: contribution = cell; break;
                        default: return null;
                    }
                    values = values.Set((PortStat)id,(int)value);
                }
                if (population == null || technology == null || trade == null || contribution == null) return null;
                binding = new(city,entries,population,technology,trade,contribution);
                return values;
            }
            return null;
        }
    }
}
