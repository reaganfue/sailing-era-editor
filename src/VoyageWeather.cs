using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace SailingEra;

internal sealed record VoyageWeather(int Id,float Wind,float X,float Z,int Health,int Days,int AbnormalDays)
{
    // FBPlayerSeaArea.WindDirX / WindDirZ。沿用原生單精度位元，避免用三角函數重建時捨去微小分量。
    // 地圖 X 向東、Z 向北。角度從北順時針量至向量指向，與氣象學的風源方位分開。
    internal sealed record WindDirection(int Degrees,string Bearing,uint XBits,uint ZBits)
    {
        internal float X=>BitConverter.UInt32BitsToSingle(XBits);
        internal float Z=>BitConverter.UInt32BitsToSingle(ZBits);
        public override string ToString()=>$"{Bearing}　{Degrees}°";
    }

    internal static IReadOnlyList<WindDirection> Directions { get; }=Array.AsReadOnly<WindDirection>(
    [
        new(0,"正北",0xb33bbd2e,0x3f800000),
        new(45,"東北",0x3f3504f4,0x3f3504f4),
        new(75,"東偏北",0x3f7746eb,0x3e8483ef),
        new(135,"東南",0x3f3504f2,0xbf3504f5),
        new(225,"西南",0xbf3504f4,0xbf3504f2),
        new(315,"西北",0xbf3504f4,0x3f3504f4)
    ]);

    internal WindDirection? Direction=>Directions.FirstOrDefault(d=>d.X==X && d.Z==Z);
    internal string WindLock=>Id is not (1 or 2 or 4) || AbnormalDays!=0 ? "天氣或航行異常未核對，暫停調整風向。" :
        Wind!=1 || Direction==null ? "本槽風速或風向沒有相符的原生樣本，僅供查閱。" : "";
    internal const string WindScope="只改目前海域的風向向量，保留天氣、風速、艦隊位置和航向。出港或跨日時遊戲可能重算風向。";

    // 本機 Weather 表（Build 12609440），只開放持久資料中實際出現的三種。
    internal static string Name(int id)=>id switch
    {
        1=>"晴天",2=>"多雲",3=>"陰天",4=>"小雨",5=>"大雨",6=>"暴雨",7=>"雷暴",8=>"小雪",
        9=>"大雪",10=>"暴雪",11=>"小霧",12 or 13=>"大霧",14 or 15=>"冰雹",_=>$"未核對天氣 #{id}"
    };
    internal const string Scope="只調整目前海域的天氣。保留風速、風向、位置、水手健康、航行異常和日期。天氣可能在出港或跨日時重算。";
    internal string Summary=>$"海域天氣　{Name(Id)}　·　風速 {Wind:0.##}　·　本航次 {Days} 日　·　水手健康 {Health}";
}

internal sealed partial class SaveFile
{
    internal VoyageWeather ReadWeather()=>WeatherFields(out _,out _);

    private VoyageWeather WeatherFields(out int weather,out int direction)
    {
        int[] root=Table(Pointer(12),54);
        int sea=Pointer(root[21]), chart=Pointer(root[20]), header=Vtable(chart);
        int end=header+Short(header)==chart ? header : chart;
        var fields=Table(sea,8);
        Require(Size(sea)==52 && sea+52==end && fields.SequenceEqual(new[]{
                sea+4,0,sea+8,sea+20,sea+36,sea+40,sea+44,sea+48
            }) && SeaArea is >=1 and <=16,"海域天氣欄位排列不同，無法編輯。");
        weather=fields[4];
        direction=fields[6];
        float WindValue(int i)=>BitConverter.Int32BitsToSingle(Scalar(sea,fields[i]));
        float wind=WindValue(5),x=WindValue(6),z=WindValue(7);
        Require(float.IsFinite(wind) && wind>=0 && float.IsFinite(x) && float.IsFinite(z),"無法核對海域風力資料。");
        int hold=Pointer(root[18]);
        var team=Table(hold,11);
        int health=Scalar(hold,team[1]), days=OptionalInt(hold,team,2)??0;
        int count=0;
        foreach (int state in TableVector(team[7],128))
        {
            var details=Table(state,1,2);
            Require(Scalar(state,details[0])>0,"航行異常編號不明。");
            if (details.Length>1 && details[1]!=0 && Scalar(state,details[1])!=0) count++;
        }
        Require(days>=0 && health>=0,"本航次資料無法核對。");
        return new(Scalar(sea,weather),wind,x,z,health,days,count);
    }

    private byte[] WeatherBytes(int id)
    {
        var state=WeatherFields(out int at,out _);
        Require(state.Id is 1 or 2 or 4 && id is 1 or 2 or 4, "天氣只開放已核對的晴天、多雲與小雨。");
        Require(state.AbnormalDays==0,"有未結束的航行異常，請先在遊戲中處理。");
        if (id==state.Id) return raw;
        var bytes=(byte[])raw.Clone();
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(at,4),id);
        return bytes;
    }

    internal byte[] WithWeather(int id)
    {
        var data=WeatherBytes(id);
        if (ReferenceEquals(data,raw)) return original;
        var candidate=Packed.Deflate(data);
        VerifyWeather(candidate,id);
        return candidate;
    }

    internal void VerifyWeather(byte[] candidate,int id)
    {
        var file=new SaveFile(candidate,Slot);
        Require(file.raw.AsSpan().SequenceEqual(WeatherBytes(id)) && file.ReadWeather()==(ReadWeather() with { Id=id }),
            "天氣回讀不符或夾帶其他變更。");
    }

    private byte[] WindBytes(int degrees,out VoyageWeather expected)
    {
        var state=WeatherFields(out _,out int at);
        string reason=state.WindLock;
        Require(reason.Length==0,reason);
        var target=VoyageWeather.Directions.SingleOrDefault(d=>d.Degrees==degrees)
            ?? throw new InvalidDataException("請選擇已核對的風向。");
        expected=state with { X=target.X,Z=target.Z };
        if (expected==state) return raw;
        var bytes=(byte[])raw.Clone();
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(at,4),target.XBits);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(at+4,4),target.ZBits);
        return bytes;
    }

    internal byte[] WithWindDirection(int degrees)
    {
        var data=WindBytes(degrees,out _);
        if (ReferenceEquals(data,raw)) return original;
        var candidate=Packed.Deflate(data);
        VerifyWindDirection(candidate,degrees);
        return candidate;
    }

    internal void VerifyWindDirection(byte[] candidate,int degrees)
    {
        var file=new SaveFile(candidate,Slot);
        var data=WindBytes(degrees,out var expected);
        Require(file.raw.AsSpan().SequenceEqual(data) && file.ReadWeather()==expected,
            "風向向量回讀不符或夾帶其他變更。");
    }
}

public partial class BridgeWindow
{
    private void AddWeather(SaveFile file)
    {
        try
        {
            var current=file.ReadWeather();
            var button=ActionButton("調整天氣",()=>Edit(row=>WeatherEditor(row,current)));
            var wind=ActionButton("調整風向",()=>Edit(row=>WindEditor(row,current)));
            wind.IsEnabled=current.WindLock.Length==0;
            button.IsEnabled=current.Id is 1 or 2 or 4 && current.AbnormalDays==0;
            string message=wind.IsEnabled ? $"風向　{current.Direction}　·　僅單次調整，不免疫異常。" :
                button.IsEnabled ? current.WindLock :
                $"天氣或航行狀態尚未核對，僅供查閱。非零剩餘日紀錄 {current.AbnormalDays} 筆。";
            Add(Card(Split(Stack(LabelText(current.Summary,14,Dark,true),Note(message)),Split(button,wind,gap:8)),14));
        }
        catch (InvalidDataException ex) { Add(Note($"天氣暫停編輯　·　{ex.Message}")); }
    }

    private SaveEditor WindEditor(SlotRow row,VoyageWeather current)
    {
        var menu=Menu("目標風向",VoyageWeather.Directions);
        menu.SelectedItem=current.Direction;
        SavePlan Prepare()
        {
            if (menu.SelectedItem is not VoyageWeather.WindDirection target)
                throw new InvalidDataException("請選擇目標風向。");
            return new($"海域 #{row.File!.SeaArea}　風向 {current.Direction} → {target}\n\n{VoyageWeather.WindScope}",
                ()=>row.File.WithWindDirection(target.Degrees),bytes=>row.File.VerifyWindDirection(bytes,target.Degrees));
        }
        return new(this,row,"調整海域風向","角度由地圖正北順時針量起，顯示存檔向量指向。",
            Card(Stack(LabelText(current.Summary,16,Dark,true),Line(LabelText($"目前風向　{current.Direction}")),
                Line(Split(LabelText("目標風向"),menu,25)),Note(VoyageWeather.WindScope))),Prepare,810,505);
    }

    private SaveEditor WeatherEditor(SlotRow row,VoyageWeather current)
    {
        int[] choices=[1,2,4];
        var menu=Menu("目標天氣",choices.Select(VoyageWeather.Name).ToArray());
        menu.SelectedIndex=Array.IndexOf(choices,current.Id);
        SavePlan Prepare()
        {
            if (menu.SelectedIndex<0) throw new InvalidDataException("請選擇目標天氣。");
            int id=choices[menu.SelectedIndex];
            return new($"海域 #{row.File!.SeaArea}　{VoyageWeather.Name(current.Id)} → {VoyageWeather.Name(id)}\n\n{VoyageWeather.Scope}",
                ()=>row.File.WithWeather(id),bytes=>row.File.VerifyWeather(bytes,id));
        }
        return new(this,row,"調整海域天氣","只開放此版本的存檔中已核對的天氣。",
            Card(Stack(LabelText(current.Summary,16,Dark,true),Line(Split(LabelText("目標天氣"),menu,25)),
                Line(Note($"風向向量　X {current.X:0.###}　Z {current.Z:0.###}")),Note(VoyageWeather.Scope))),Prepare,810,490);
    }
}
