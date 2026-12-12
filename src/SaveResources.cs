namespace SailingEra;

internal sealed partial class SaveFile
{
    internal long? FleetExperience => CurrencyAmount(2);
    internal long? Supplies => CurrencyAmount(4);

    // 建構時已驗證貨幣向量與各列的排列。以 ID 取目前數量，勿使用第 2 欄累計收入。
    private long? CurrencyAmount(int id)
    {
        var root = Table(Pointer(12), 54);
        var wallet = Table(Pointer(root[4]), 1);
        foreach (int entry in TableVector(wallet[0], 3))
        {
            var row = Table(entry, 3);
            if (Scalar(entry, row[0]) == id)
                return row[1] == 0 ? null : Long(row[1]);
        }
        return null;
    }
}
