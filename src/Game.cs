using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace SailingEra;

internal static class Game
{
    internal const string Supported = "12609440";
    internal static readonly string Local = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        @"AppData\LocalLow\bolingo\SailingEra\GameData");
    internal static readonly string Backups = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "SailingEraEditor", "Backups");
    internal static string Number(long value) => value.ToString("N0", CultureInfo.InvariantCulture);

    internal static bool Same(string a, string b) =>
        Path.TrimEndingDirectorySeparator(Path.GetFullPath(a)).Equals(
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(b)), StringComparison.OrdinalIgnoreCase);

    internal static string Resolve(string path)
    {
        string folder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        if (Path.GetFileName(folder).Equals("PlayerData", StringComparison.OrdinalIgnoreCase))
            folder = Path.GetDirectoryName(folder)!;
        if (Directory.Exists(Path.Combine(folder, "GameData", "PlayerData"))) folder = Path.Combine(folder, "GameData");
        if (File.Exists(Path.Combine(folder, "manifest.json")))
            throw new IOException("這是修改器備份。請在目標存檔中選擇「從備份還原」。");
        if (!Directory.Exists(Path.Combine(folder, "PlayerData")))
            throw new DirectoryNotFoundException("找不到 PlayerData。請選擇含存檔的 GameData 或 PlayerData 資料夾。");
        return folder;
    }

    // 先檢查指定的 Steam 安裝位置，再檢查使用者的 Steam 程式庫。
    internal static string? Build() => Build(out _);

    internal static string? Build(out string? dataPath)
    {
        dataPath = null;
        try
        {
            string standard = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Steam");
            var steam = Registry.GetValue(@"HKEY_CURRENT_USER\Software\Valve\Steam", "SteamPath", null) as string ?? standard;
            var libraries = new List<string> { standard, steam };
            string list = Path.Combine(steam, @"steamapps\libraryfolders.vdf");
            if (File.Exists(list))
                foreach (Match m in Regex.Matches(File.ReadAllText(list), "\"path\"\\s+\"([^\"]+)\""))
                    libraries.Add(m.Groups[1].Value.Replace(@"\\", @"\"));
            foreach (string library in libraries.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                string apps = Path.Combine(library, "steamapps");
                string folder = Path.Combine(apps, @"common\Sailing Era");
                string manifest = Path.Combine(apps, "appmanifest_2161440.acf");
                if (!File.Exists(manifest) || !File.Exists(Path.Combine(folder, "SailingEra.exe"))) continue;
                string info = File.ReadAllText(manifest);
                if (!Regex.IsMatch(info, "\"appid\"\\s+\"2161440\"") ||
                    !Regex.IsMatch(info, "\"installdir\"\\s+\"Sailing Era\"")) continue;
                string build = Regex.Match(info, "\"buildid\"\\s+\"(\\d+)\"").Groups[1].Value;
                if (build != Supported) return build;
                string data = Path.Combine(folder, "SailingEra_Data");
                if (!File.ReadAllLines(Path.Combine(data, "app.info")).SequenceEqual(new[] { "bolingo", "SailingEra" })) return null;
                using var manager = File.OpenRead(Path.Combine(data, "globalgamemanagers"));
                manager.Position = 4692;
                Span<byte> version = stackalloc byte[5];
                manager.ReadExactly(version);
                if (Encoding.ASCII.GetString(version) != "1.3.0") return null;
                dataPath = data;
                return build;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { }
        return null;
    }

    internal static bool IsRunning()
    {
        var games = Process.GetProcessesByName("SailingEra");
        foreach (Process process in games) process.Dispose();
        return games.Length > 0;
    }

    internal static string? ReadOnlyReason(string folder)
    {
        if (File.Exists(Path.Combine(folder, "manifest.json"))) return "備份資料夾不可編輯。";
        if (folder.Contains(@"\userdata\", StringComparison.OrdinalIgnoreCase)) return "Steam 雲端快取僅供檢視，請選擇本機 GameData。";
        return null;
    }

    internal static string Hero(int id) => RoleNames.Hero(id);
    internal static string Port(int id) => id switch
    {
        0 => "海上", 115 => "奧斯陸", 118 => "哥本哈根", 175 => "亞丁", 176 => "索科特拉",
        179 => "馬薩瓦", 191 => "勃固", 197 => "洛布里", 212 => "杭州", 215 => "堺港",
        252 => "漳州", _ => $"港口 #{id}"
    };

    internal static bool TryTarget(string text, out long coins)
    {
        coins = 0;
        string input = text.Trim();
        if (input.Length == 0 || input.Length > 32) return false;
        var normalized = new StringBuilder(input.Length);
        foreach (char c in input)
        {
            if (c is >= '０' and <= '９') normalized.Append((char)('0' + c - '０'));
            else if (c == '，') normalized.Append(',');
            else if (char.IsAsciiDigit(c) || c == ',') normalized.Append(c);
            else return false;
        }
        string digits = normalized.ToString();
        if (digits.Contains(','))
        {
            string[] groups = digits.Split(',');
            if (groups[0].Length is < 1 or > 3 || groups.Skip(1).Any(group => group.Length != 3))
                return false;
            digits = string.Concat(groups);
        }
        return long.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out coins) &&
            coins is >= 1 and <= SaveFile.Maximum;
    }
}

internal sealed class SlotRow
{
    public int Slot { get; }
    public SlotSnapshot? Snapshot { get; }
    public SaveFile? File { get; }
    public SlotIndex? Index { get; }
    public string? Error { get; }
    public string Name => File == null ? "無法辨識" : Game.Hero(File.Hero);
    public string Type => Index == null ? "唯讀" : Index.Automatic ? "自動" : "手動";
    public string Title => $"{Type}存檔 {Slot}";
    public string Location => File == null ? $"PlayerData\\{Slot}" : $"{Game.Port(File.Port)}   ·   {File.Date.Replace(" ", "")}";
    public string Identifier => $"{Slot:00}";

    internal SlotRow(SlotSnapshot staged)
    {
        Slot=staged.Slot;
        Snapshot=staged;
        File=new SaveFile(staged.Data,Slot);
        Index=SlotIndex.Read(staged.History,File);
    }

    internal SlotRow(string folder, int slot)
    {
        Slot = slot;
        try
        {
            Snapshot = SlotSnapshot.Open(folder, slot);
            File = new SaveFile(Snapshot.Data, slot);
            Index = SlotIndex.Read(Snapshot.History, File);
            if (File.Coins is < 1 or > SaveFile.Maximum) Error = "目前金額超出首版支援範圍。";
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            Error = ex.Message;
        }
    }

    internal static List<SlotRow> Scan(string folder)
    {
        var directory = Path.Combine(folder, "PlayerData");
        if (!Directory.Exists(directory)) return new();
        return Directory.EnumerateFiles(directory).Select(Path.GetFileName)
            .Where(n => n is { Length: 1 } && char.IsAsciiDigit(n[0]))
            .Select(n => n![0] - '0').OrderBy(i => i).Select(i => new SlotRow(folder, i)).ToList();
    }
}
