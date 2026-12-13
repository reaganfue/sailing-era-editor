using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Linq;

namespace SailingEra;

internal sealed record MarketFunds(int Port, int Money, int NegativeTimes)
{
    // Build 12609440 的 15 份基準檔共有 2,295 筆，2,262 筆為此值，另有高於此值的正常紀錄。
    internal const int Typical = 1_000_000;
    internal string? Protection => Money < 0 ? "交易所餘額為負，保留原值" :
        NegativeTimes != 0 ? $"負餘額次數 {NegativeTimes}，保留原值" :
        Money == 0 ? "零餘額尚未核對，保留原值" : Money >= Typical ? "已達或超過樣本常見值，保留原值" : null;
    internal string Description => $"交易所原始資金 {Game.Number(Money)}　·　" +
        (Protection ?? $"可回補至樣本常見值 {Game.Number(Typical)}");
}

internal sealed partial class SaveFile
{
    // FBMarketDataT 的 Money 為交易所資金，與 MoneyFinal、角色金幣、商品數量和議價次數分開。
    private IEnumerable<(MarketFunds Funds, int Offset)> MarketFundFields()
    {
        foreach (var (row,fields,port,_) in MarketTables())
        {
            bool super = fields.Length==10;
            int first = row+(super ? 8 : 4);
            bool hasCounter = fields[2]!=0;
            int bargain = first+(hasCounter ? 12 : 8);
            Require((!super || fields[9]==row+7 && raw[fields[9]]==1) &&
                fields[0]==first && fields[1]==first+4 &&
                (!hasCounter || super && fields[2]==first+8 && Int(fields[2])>0) &&
                fields[3]==bargain && fields[4]==bargain+4 &&
                Int(fields[3])==1 && Int(fields[4])==1 &&
                fields[5]==bargain+8 && fields[6]==bargain+12 && fields[7]==bargain+16 &&
                fields[8]==bargain+20 && row+Size(row)==bargain+24,
                $"商港 #{port} 交易所資金或相鄰欄位未核對。");
            yield return (new(port,Int(fields[1]),hasCounter ? Int(fields[2]) : 0), fields[1]);
        }
    }

    internal MarketFunds[] ReadMarketFunds() => MarketFundFields().Select(t=>t.Funds).ToArray();

    private byte[] BuildMarketFunds(MarketFunds target)
    {
        var match=MarketFundFields().SingleOrDefault(t=>t.Funds==target);
        Require(match.Offset>0 && target.Protection==null,"交易所資金已有變動或此港無法安全回補。");
        var copy=(byte[])raw.Clone();
        BinaryPrimitives.WriteInt32LittleEndian(copy.AsSpan(match.Offset),MarketFunds.Typical);
        return copy;
    }

    internal byte[] WithMarketFunds(MarketFunds target)
    {
        var candidate=Packed.Deflate(BuildMarketFunds(target));
        VerifyMarketFunds(candidate,target);
        return candidate;
    }

    internal void VerifyMarketFunds(byte[] candidate,MarketFunds target)
    {
        var read=new SaveFile(candidate,Slot);
        var expected=ReadMarketFunds().Select(f=>f==target ? f with { Money=MarketFunds.Typical } : f);
        Require(read.raw.AsSpan().SequenceEqual(BuildMarketFunds(target)) &&
            read.ReadMarketFunds().SequenceEqual(expected) && read.Coins==Coins && read.Earned==Earned,
            "交易所資金、主角金幣或其他存檔資料與預覽不符。");
    }
}
