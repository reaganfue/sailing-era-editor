using System.Collections.Generic;
using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;

namespace SailingEra;

public partial class BridgeWindow
{
    // 只接受同版 Item.icon 指定的原版 PNG。套件內的地址不當作網路或任意檔案路徑。
    private static Stream? OpenTreasureIcon(string key)
    {
        if (Game.Build(out var data)!=Game.Supported || data==null) return null;
        foreach (var root in new[]{Path.GetDirectoryName(data)!,Path.Combine(data,"StreamingAssets")})
        {
            var path=Path.Combine(root,key);
            if (File.Exists(path)) return File.OpenRead(path);
        }
        return null;
    }

    private static Image? TreasureIcon(string key,Func<string,Stream?> fetch)
    {
        const string folder="Assets/AssetsPackage/Img/Role/equip/";
        if (!key.StartsWith(folder,StringComparison.Ordinal) ||
            !key.EndsWith(".png",StringComparison.Ordinal) ||
            !key[folder.Length..^4].All(c=>char.IsAsciiLetterOrDigit(c) || c=='_')) return null;
        try
        {
            using var file=fetch(key);
            if (file==null) return null;
            var decoder=new PngBitmapDecoder(file,BitmapCreateOptions.None,BitmapCacheOption.OnLoad);
            var source=decoder.Frames[0];
            source.Freeze();
            return new Image {Source=source,Width=84,Height=84,ToolTip=key,HorizontalAlignment=HorizontalAlignment.Left};
        }
        catch (Exception ex) when (ex is IOException or FormatException or UnauthorizedAccessException or
            NotSupportedException or ArgumentException or System.Runtime.InteropServices.COMException)
        {
            return null;
        }
    }

    private static string TreasureGroup(AtlasEntry entry)=>entry.Only switch
    {
        1=>"獨特寶物（物品唯一）",
        0=>"一般寶物（物品非唯一）",
        _=>"唯一性未核對"
    };

    private static FrameworkElement TreasureOriginCard(TreasureSource row,Action<AtlasKey,bool> open)
    {
        var panel=Stack(Split(LabelText(row.Title,16,Dark,true),Badge(row.Kind)),
            Note($"{row.Kind} #{row.Id}　·　{row.Rule}",Teal),Line(Note(row.Detail,Dark)),
            Note("此來源的本次拾取狀態未核對。事件可重複或物資隨機生成，都不能推定寶箱的刷新週期。"));
        var key=new AtlasKey(AtlasKind.Treasure,row.TreasureId);
        if (row.TreasureId>0 && DiscoveryCatalog.Current.Atlas.Entries.ContainsKey(key))
            panel.Children.Add(ActionButton($"查對應寶物 #{row.TreasureId}",()=>open(key,false)));
        return Card(panel);
    }

    private static FrameworkElement? TreasureIllustration(WorldAtlas atlas, AtlasEntry entry, int level,
        Func<string,Stream?>? fetch=null)
    {
        if (level!=2 || entry.Key.Kind!=AtlasKind.Treasure) return null;

        // Treasure.itemId 指向所找到的物品。線索、發現物和開箱內容物各有獨立來源。
        var item=atlas.Entries.GetValueOrDefault(new(AtlasKind.Item,entry.ItemId));
        string source=item!=null ? $"遊戲物品 #{item.Id}　{item.Name}" :
            entry.ItemId>0 ? $"引用物品 #{entry.ItemId}　資料未核對。" : "對應的遊戲物品未核對。";
        var image=item==null?null:TreasureIcon(item.IconKey,fetch??OpenTreasureIcon);
        var info=Stack(
            Line(LabelText("寶物介紹",15,Teal,true)),
            Note(TreasureGroup(entry)+"　·　寶箱刷新週期未核對",Teal),
            Note(source),
            Note(item is {Detail.Length:>0} ? "文字提示　"+item.Detail : "繁中說明未核對。",Dark),
            Note(item?.IconKey is {Length:>0} icon && icon!="0"?
                $"原版圖示鍵　{Path.GetFileName(icon)}"+(image==null?"　·　本機原圖未取得。":""):
                "原版圖示鍵未核對，本機原圖未取得。"));
        if (image!=null) info.Children.Insert(1,image);
        foreach (var row in atlas.TreasureSources.Where(s=>s.TreasureId==entry.Id))
            info.Children.Add(Note($"{row.Kind} #{row.Id}　·　{row.Rule}　{row.Detail}"));
        return info;
    }
}
