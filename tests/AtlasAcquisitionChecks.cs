using System;
using static SailingEra.AtlasKind;

namespace SailingEra;

internal static class AtlasAcquisitionChecks
{
    private static void Expect(WorldCatalog catalog,AtlasKey key,string expected)
    {
        var actual=catalog.Acquisition(key);
        if (actual!=expected)
            throw new InvalidOperationException($"R30.a {key} 預期「{expected}」，實際「{actual}」。");
    }

    private static WorldCatalog Read(WorldVariableChecks.Sample sample)=>new(sample.FileCopy(),RoleNames.Hero);

    internal static void Run(string root)
    {
        const string acquired="已取得", missing="未取得", unknown="未核對";
        var fourth=new WorldVariableChecks.Sample(root,4);
        var fourthCatalog=Read(fourth);
        var seventh=new WorldVariableChecks.Sample(root,7);
        var seventhCatalog=Read(seventh);
        Expect(fourthCatalog,new(Treasure,90403),missing);
        Expect(fourthCatalog,new(Wreck,5300701),missing);
        Expect(fourthCatalog,new(Discovery,64103),acquired);
        Expect(fourthCatalog,new(Discovery,62049),missing);
        Expect(fourthCatalog,new(Clue,10003),acquired);
        Expect(fourthCatalog,new(Clue,64103),acquired);
        Expect(fourthCatalog,new(Item,40014),missing);
        Expect(seventhCatalog,new(Item,36005),acquired);
        Expect(seventhCatalog,new(Map,60101),acquired);
        Expect(fourthCatalog,new(Map,60101),missing);
        Expect(seventhCatalog,new(Map,10181),unknown);
        Expect(fourthCatalog,new(Treasure,987654321),unknown);

        int treasure=fourth.Table(31), wreck=fourth.Table(33);
        int dug=fourth.Field(treasure,0), salvaged=fourth.Field(wreck,0);
        fourth.Set(dug,fourth.Child(treasure,3)-dug);
        fourth.Set(salvaged,fourth.Child(wreck,2)-salvaged);
        var completed=Read(fourth);
        Expect(completed,new(Treasure,90403),acquired);
        Expect(completed,new(Treasure,90101),missing);
        Expect(completed,new(Wreck,5300701),acquired);
        Expect(completed,new(Wreck,40101),missing);

        var file=seventh.FileCopy();
        var consumed=new SaveFile(file.WithInventoryStock(36005,0),7);
        if (consumed.ReadInventoryStock(36005).Quantity!=0)
            throw new InvalidOperationException("R30.a 歷史樣本仍有背包存量。");
        Expect(new(consumed,RoleNames.Hero),new(Item,36005),acquired);
        int mark=seventh.Row(seventh.Table(13),0,10171);
        seventh.Set(seventh.Field(mark,0),60102);
        Expect(Read(seventh),new(Map,60102),missing);

        fourth.Set(dug,fourth.Child(fourth.Table(6),1)-dug);
        fourth.Set(fourth.Child(fourth.Table(8),1),-1);
        fourth.Set(fourth.Field(fourth.Table(9),0),0);
        var rejected=Read(fourth);
        Expect(rejected,new(Treasure,90403),unknown);
        Expect(rejected,new(Wreck,5300701),acquired);
        Expect(rejected,new(Clue,10003),unknown);
        Expect(rejected,new(Discovery,64103),unknown);
        fourthCatalog.Progress.BagError="測試背包拒讀";
        Expect(fourthCatalog,new(Item,40014),unknown);
        Expect(fourthCatalog,new(Item,36005),acquired);

        var frame=new StoryFrame(Game.Supported,Guid.NewGuid(),1,153,5,null,0,null,null,null,[],[],
            [new(36005,0),new(60101,1)],[],[new(10003,false,10003),new(64103,false,0)],
            Treasures:[90403],Wrecks:[5300701]);
        var live=new WorldCatalog(frame);
        Expect(live,new(Item,36005),unknown);
        Expect(live,new(Map,60101),acquired);
        Expect(live,new(Clue,10003),acquired);
        Expect(live,new(Clue,64103),missing);
        Expect(live,new(Treasure,90403),unknown);
        Expect(live,new(Wreck,5300701),unknown);
        Expect(live,new(Discovery,64103),unknown);
        Console.WriteLine("R30.a 六類取得狀態通過持有、歷史、完成名單、拒讀及當局證據對照。");
    }
}
