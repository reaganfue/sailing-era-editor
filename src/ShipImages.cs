using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Linq;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Texture2DDecoder;

namespace SailingEra;

// Build 12609440。ShipImages.tsv 只列模型、套件名稱與雜湊、圖層範圍和位置，不含遊戲圖片。
// 座標取自船型表 171 的 ui_ship 預製物件，依 equip/figurehead、cabin/s_01、b_01 等位置排序，
// 以各船 Sprite 的樞紐、每單位像素與 Transform 換算成左上原點的像素座標。
internal sealed record ShipImages(BitmapSource Picture, Point[] Places, int DeckCount)
{
    private static void Check(bool valid)
    {
        if (!valid) throw new InvalidDataException("船圖與已核對的遊戲資料不同。");
    }

    internal static ShipImages Load(int modelId)
    {
        string[] row = Lookup("ShipImages.tsv", modelId);
        var points = row.Skip(10).Select(s => s.Split(',')).Select(p => new Point(int.Parse(p[0]), int.Parse(p[1]))).ToArray();
        return new(Decode(row, 2), points, int.Parse(row[9]));
    }

    internal static BitmapSource Icon(int id) => Decode(Lookup("ShipIcons.tsv", id), 1);

    private static readonly Lazy<Dictionary<int,(int Deck,int Cabins)>> Layouts = new(() =>
    {
        using var input = new StreamReader(typeof(ShipImages).Assembly.GetManifestResourceStream("ShipImages.tsv")!);
        var layouts = new Dictionary<int,(int,int)>();
        while (input.ReadLine() is string line)
        {
            var fields = line.Split('\t');
            layouts.Add(int.Parse(fields[0]),(int.Parse(fields[9]),fields.Length-11));
        }
        return layouts;
    });

    internal static bool HasLayout(int model,int deck,int cabins) =>
        Layouts.Value.TryGetValue(model,out var layout) && layout==(deck,cabins);

    private static string[] Lookup(string resource, int id)
    {
        using var input = new StreamReader(typeof(ShipImages).Assembly.GetManifestResourceStream(resource)!);
        while (input.ReadLine() is string line)
        {
            var fields = line.Split('\t');
            if (int.Parse(fields[0]) == id) return fields;
        }
        throw new InvalidDataException("此型號沒有已核對的船圖。");
    }

    // 船型表只保存繁中說明的長度欄位址，讀取經雜湊核對的本機資源後僅保留所需文字。
    private static readonly Lazy<Dictionary<int,string>> Descriptions = new(LoadDescriptions);
    internal static string Description(int offset) =>
        offset == 0 ? "" : Descriptions.Value.GetValueOrDefault(offset, "");

    internal static byte[] ReadTextAssets() => Assets("48bcee26397d46de1d4d2fe9c749756f",
        "05CDAF03941CC66824C95D754381A9F6D64192200943C7B0C408D5E09FCD7EE4");

    private static Dictionary<int,string> LoadDescriptions()
    {
        try
        {
            var data = ReadTextAssets();
            var descriptions = new Dictionary<int,string>();
            foreach (int at in FleetCatalog.Types.Values.Select(t => t.DescriptionOffset).Where(p => p > 0).Distinct())
            {
                Check(at <= data.Length - 4);
                int length = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(at,4));
                Check(length > 0 && length <= data.Length - at - 4);
                descriptions.Add(at, Encoding.UTF8.GetString(data, at+4, length).Replace("\\n","\n"));
            }
            return descriptions;
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException)
        {
            // 未安裝或版本相異時，船型提示仍可顯示編輯器內建的規格。
            return new();
        }
    }

    private static byte[] Assets(string name, string hash)
    {
        if (Game.Build(out string? data) != Game.Supported || data == null)
            throw new InvalidDataException("找不到對應版本的本機船圖。");
        string file = Path.Combine(data, "StreamingAssets", "aa", "StandaloneWindows64", name + ".bundle");
        using var bundle = File.OpenRead(file);
        Check(bundle.Length is > 1024 and <= 10_684_567);
        byte[] bytes = new byte[bundle.Length];
        bundle.ReadExactly(bytes);
        Check(Convert.ToHexString(SHA256.HashData(bytes)) == hash);
        using var meta = File.OpenRead(Path.Combine(data, "il2cpp_data", "Metadata", "global-metadata.dat"));
        meta.Position = 252248;
        Span<byte> prefix = stackalloc byte[241];
        meta.ReadExactly(prefix);
        Check(Convert.ToHexString(SHA256.HashData(prefix)) == "3989FFC3C0862CA6435D22C9251A771CA6D21EC070B8BA46E023B03C3ECDFA87");
        for (int i = 0; i < 1024; i++) bytes[i] ^= prefix[i % prefix.Length];
        return ReadBundle(bytes);
    }

    private static BitmapSource Decode(string[] row, int layers)
    {
        int N(int index) => int.Parse(row[index]);
        byte[] assets = Assets(row[1],row[2]);
        int width = N(3), height = N(4);
        var drawing = new DrawingVisual();
        using (var dc = drawing.RenderOpen())
        {
            // Unity 紋理從底部開始，船體與外層使用相同的樞紐。
            dc.PushTransform(new MatrixTransform(1, 0, 0, -1, 0, height));
            for (int i = 5; i < 5 + 2 * layers; i += 2)
            {
                var texture = assets.AsSpan(N(i), N(i + 1));
                Check(texture.StartsWith("Hx"u8) && BinaryPrimitives.ReadUInt16BigEndian(texture[12..]) == width &&
                    BinaryPrimitives.ReadUInt16BigEndian(texture[14..]) == height);
                byte[] blocks = TextureDecoder.UnpackUnityCrunch(texture);
                var pixels = new byte[width * height * 4];
                Check(blocks != null && blocks.Length == width * height &&
                    TextureDecoder.DecodeDXT5(blocks, width, height, pixels));
                dc.DrawImage(BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, pixels, width * 4),
                    new Rect(0, 0, width, height));
            }
            dc.Pop();
        }
        var image = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        image.Render(drawing);
        image.Freeze();
        return image;
    }

    private static int Big(byte[] data, int at) => BinaryPrimitives.ReadInt32BigEndian(data.AsSpan(at, 4));

    private static byte[] ReadBundle(byte[] bytes)
    {
        Check(bytes.AsSpan().StartsWith("UnityFS\0"u8) && Big(bytes, 8) == 7 && Big(bytes, 46) == 579);
        int packed = Big(bytes, 38), size = Big(bytes, 42);
        Check(packed is > 0 and < 4096 && size is > 20 and < 4096 && packed <= bytes.Length - 64);
        var info = new byte[size];
        Expand(bytes.AsSpan(64, packed), info);
        int count = Big(info, 16);
        Check(count > 0 && count <= (info.Length - 20) / 10);
        var data = new byte[Enumerable.Range(0, count).Sum(i => Big(info, 20 + 10 * i))];
        int src = (64 + packed + 15) & ~15, dst = 0;
        for (int i = 20; i < 20 + 10 * count; i += 10)
        {
            int length = Big(info, i), stored = Big(info, i + 4), kind = info[i + 9] & 63;
            var block = bytes.AsSpan(src, stored);
            Check(kind is 2 or 3 || (kind == 0 && length == stored));
            if (kind == 0) block.CopyTo(data.AsSpan(dst, length));
            else Expand(block, data.AsSpan(dst, length));
            src += stored;
            dst += length;
        }
        return data;
    }

    // UnityFS 的 LZ4 區塊，重複段的來源與目的可以重疊。
    private static void Expand(ReadOnlySpan<byte> input, Span<byte> output)
    {
        static int Length(ReadOnlySpan<byte> input, ref int offset, int value)
        {
            if (value == 15)
            {
                int added;
                do { added = input[offset++]; value += added; } while (added == 255);
            }
            return value;
        }
        int src = 0, dst = 0;
        while (src < input.Length)
        {
            int token = input[src++], n = Length(input, ref src, token >> 4);
            input.Slice(src, n).CopyTo(output[dst..]);
            src += n;
            dst += n;
            if (src == input.Length) break;
            int back = BinaryPrimitives.ReadUInt16LittleEndian(input[src..]);
            src += 2;
            int count = Length(input, ref src, token & 15) + 4;
            Check(back > 0 && back <= dst && count <= output.Length - dst);
            for (int i = 0; i < count; i++, dst++) output[dst] = output[dst - back];
        }
        Check(dst == output.Length);
    }
}
