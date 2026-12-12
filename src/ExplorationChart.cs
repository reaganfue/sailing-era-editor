using System;
using System.Buffers.Binary;
using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace SailingEra;

// MiniMapMaskData 是兩個長度前綴的 RGBA 遮罩，並非陸上探險的格子或地區劇情的解鎖旗標。
internal sealed record ChartMask(byte[] Png, BitmapSource Image, int Lit)
{
    internal const int Side = 512;
    internal bool Full => Lit == Side*Side;
    internal string Caption => $"全亮像素 {Lit:N0} / {Side*Side:N0}";
}

internal sealed record SeaChart(int Field, ChartMask First, ChartMask Second);

internal sealed partial class SaveFile
{
    private static ChartMask ReadChartMask(byte[] png)
    {
        const int size = ChartMask.Side;
        // 限定原生遮罩的大小、色深和色彩格式。避免任意存檔讓解碼器配置過大的影像。
        Require(png.Length>=45 && png.AsSpan(0,8).SequenceEqual(new byte[]{137,80,78,71,13,10,26,10}) &&
            BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(8))==13 && png.AsSpan(12,4).SequenceEqual("IHDR"u8) &&
            BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(16))==size && BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(20))==size &&
            png.AsSpan(24,5).SequenceEqual(new byte[]{8,6,0,0,0}), "無法辨識海圖遮罩尺寸或格式。");
        int pos = 8;
        bool complete = false;
        while (pos<=png.Length-12)
        {
            int count = BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(pos));
            Require(count>=0 && count<=png.Length-pos-12, "海圖圖層被截斷。");
            var type = png.AsSpan(pos+4,4);
            complete = type.SequenceEqual("IEND"u8) && count==0 && pos+12==png.Length;
            Require(pos==8 || type.SequenceEqual("IDAT"u8) || type.SequenceEqual("pHYs"u8) && count==9 ||
                type.SequenceEqual("sRGB"u8) && count==1 || type.SequenceEqual("gAMA"u8) && count==4 || complete,
                "海圖遮罩含未辨識的區段。");
            uint crc = uint.MaxValue;
            foreach (byte b in png.AsSpan(pos+4,4+count))
            {
                crc ^= b;
                for (int j=0;j<8;j++) crc = (crc>>1) ^ ((crc&1)==0 ? 0u : 0xEDB88320u);
            }
            Require(~crc == BinaryPrimitives.ReadUInt32BigEndian(png.AsSpan(pos+8+count)), "海圖遮罩校驗失敗。");
            pos += count+12;
        }
        Require(complete, "海圖遮罩結尾不符。");
        try
        {
            using var stream = new MemoryStream(png,false);
            var frame = new PngBitmapDecoder(stream, BitmapCreateOptions.PreservePixelFormat |
                BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.OnLoad).Frames[0];
            Require(frame.Format==PixelFormats.Bgra32, "不支援此海圖色彩格式。");
            var pixels = new byte[size*size*4];
            frame.CopyPixels(pixels,size*4,0);
            int lit = 0;
            for (int n=0;n<pixels.Length;n+=4)
            {
                byte v = pixels[n];
                Require(pixels[n+1]==v && pixels[n+2]==v && pixels[n+3]==v, "海圖遮罩的通道不一致。");
                if (v==255) lit++;
            }
            frame.Freeze();
            return new(png,frame,lit);
        }
        catch (Exception e) when (e is IOException or NotSupportedException or ArgumentException or FormatException
            or InvalidOperationException or System.Runtime.InteropServices.COMException)
        {
            throw new InvalidDataException("海圖遮罩無法解碼。",e);
        }
    }

    internal SeaChart ReadSeaChart()
    {
        var root = Table(Pointer(12),54);
        int table = Pointer(root[20]);
        var fields = Table(table,2,4);
        int size = Size(table);
        Require((fields.Length==2 ? size==12 : size==16 && (fields[2]==0 || fields[2]==table+6) && fields[3]==table+7) &&
            fields[0]==table+size-8 && fields[1]==table+size-4, "海域欄位配置不符。");
        int areas = Pointer(fields[1]), vector = Pointer(fields[0]);
        Require(areas==table+size && Int(areas)==17, "海域清單不符。");
        int lower = areas+4+4*Int(areas);
        foreach (int row in TableVector(fields[1],17))
        {
            Table(row,2);
            lower = Math.Max(lower,row+Size(row));
        }
        int length = Int(vector);
        Require(length is > 0 and <= 3*1024*1024 && length<=raw.Length-vector-4, "海圖遮罩長度不符。");
        int pos = vector+4, end = pos+length;
        ExplorationBounds(root,20,lower,vector,end);
        ChartMask Next()
        {
            Require(pos<=end-4, "缺少海圖圖層。");
            int n = Int(pos);
            pos+=4;
            Require(n>0 && n<=end-pos, "海圖圖層長度不符。");
            var mask = ReadChartMask(raw.AsSpan(pos,n).ToArray());
            pos+=n;
            return mask;
        }
        var first = Next();
        var second = Next();
        Require(pos==end, "海圖含未知的額外資料。");
        return new(fields[0],first,second);
    }

    private static readonly Lazy<byte[]> LitChartMask = new(() =>
    {
        const int size = ChartMask.Side;
        var pixels = new byte[size*size*4];
        Array.Fill(pixels,(byte)255);
        var image = BitmapSource.Create(size,size,96,96,PixelFormats.Bgra32,null,pixels,size*4);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(image));
        using var stream = new MemoryStream();
        encoder.Save(stream);
        return stream.ToArray();
    });

    private void WriteSeaChart(InventoryWriter writer, bool first, bool second)
    {
        Require(first || second, "請選擇要揭開的海圖圖層。");
        var chart = ReadSeaChart();
        first &= !chart.First.Full;
        second &= !chart.Second.Full;
        if (!first && !second) return;
        var a = first ? LitChartMask.Value : chart.First.Png;
        var b = second ? LitChartMask.Value : chart.Second.Png;
        writer.Point(chart.Field,writer.Position);
        writer.Write(8+a.Length+b.Length);
        writer.Write(a.Length);
        writer.Write(a);
        writer.Write(b.Length);
        writer.Write(b);
    }
}
