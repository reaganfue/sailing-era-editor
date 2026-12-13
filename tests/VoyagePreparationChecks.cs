using System;
using System.IO;
using System.Linq;

namespace SailingEra;

internal static class VoyagePreparationChecks
{
    internal static void Run(string root)
    {
        static void Check(bool ok, string reason)
        {
            if (!ok) throw new InvalidDataException("出航整備驗收失敗，" + reason);
        }
        static void Reject(Action action)
        {
            try { action(); }
            catch (InvalidDataException) { return; }
            throw new InvalidDataException("出航整備未拒絕異常資料。");
        }
        int samples = 0, ships = 0, excess = 0, filled = 0;
        for (int slot = 0; slot <= 7; slot++)
        {
            string path = Path.Combine(root, "PlayerData", slot.ToString());
            foreach (var sample in new[] { path, path + ".old" }.Where(File.Exists))
            {
                byte[] original = File.ReadAllBytes(sample);
                var file = new SaveFile(original, slot);
                var before = file.ReadFleet();
                var resources = file.ReadVoyageResources();
                Check(ReferenceEquals(file.WithPreparation(Preparation.None), original), "未勾選時改動壓縮檔");
                foreach (var (option, id) in new[] { (Preparation.Hull, 1), (Preparation.Rudder, 3),
                    (Preparation.Sail, 4), (Preparation.Morale, 18) })
                {
                    byte[] single = file.WithPreparation(option);
                    var read = new SaveFile(single, slot);
                    var after = read.ReadFleet();
                    Check(after.Length == before.Length && read.ReadVoyageResources() == resources, "單項更動船數或物資");
                    for (int i = 0; i < before.Length; i++)
                    {
                        var stat = before[i].Stats[id];
                        var expected = stat with { Current = Math.Max(stat.Current!.Value, stat.Base) };
                        Check(before[i].Guid == after[i].Guid && before[i].Stats.All(p =>
                            after[i].Stats[p.Key] == (p.Key == id ? expected : p.Value)), "單項更動到其他屬性");
                    }
                }
                var edited = file.WithPreparation(Preparation.All);
                file.VerifyPreparation(edited, Preparation.All);
                var combined = new SaveFile(edited, slot);
                Check(ReferenceEquals(edited, combined.WithPreparation(Preparation.All)), "重複整備仍會寫入");
                // 與三項舊功能各自執行的結果比對，涵蓋保留遊戲加成造成的超額水糧。
                var repaired = new SaveFile(file.WithFleetRepair(), slot);
                var crew = before.ToDictionary(s => s.Guid, s => s.Crew);
                var rested = new SaveFile(repaired.WithFleetCrew(crew, true), slot);
                long supply = Math.Max(resources.Supply, resources.Capacity);
                rested.VerifyVoyageResources(edited, resources.Experience, supply, resources.SupplySlots);
                if (resources.Supply > resources.Capacity) excess++;
                if (supply > resources.Supply) filled++;
                if (samples == 0)
                {
                    Reject(() => file.WithPreparation((Preparation)32));
                    Reject(() => file.VerifyPreparation(combined.WithCoins(combined.Coins == 1 ? 2 : 1), Preparation.All));
                }
                ships += before.Length;
                samples++;
            }
        }
        Check(samples == 15 && excess > 0 && filled > 0, "缺少隔離樣本或水糧邊界樣本");
        Console.WriteLine($"通過出航整備 {samples} 份、{ships} 艘，補給補滿 {filled} 份、保留超額 {excess} 份。");
    }
}
