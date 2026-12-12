using SailingEra;
using System.Reflection;
using System.Text;
using System.Text.Json;

Console.OutputEncoding = Encoding.UTF8;
if (args.Length > 2 || args.FirstOrDefault() is "-h" or "--help")
{
    Console.WriteLine("RoleInspector [GameData 或 PlayerData 目錄] [新報告.html]。不指定目錄時讀取本機存檔。");
    return args.Length > 2 ? 2 : 0;
}

try
{
    string source = args.Length > 0 ? args[0] : Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), @"AppData\LocalLow\bolingo\SailingEra\GameData");
    if (Directory.Exists(Path.Combine(source, "PlayerData"))) source = Path.Combine(source, "PlayerData");
    if (!Directory.Exists(source)) throw new DirectoryNotFoundException("找不到存檔目錄。");
    var files = new List<Sample>();
    for (int slot = 0; slot <= 9; slot++)
    foreach (string suffix in new[] { "", ".old" })
    {
        var name = slot + suffix;
        var path = Path.Combine(source, name);
        if (!File.Exists(path)) continue;
        try
        {
            using var stream = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (stream.Length is <= 0 or > 33554432) throw new InvalidDataException("存檔大小異常。");
            var input = new byte[stream.Length];
            stream.ReadExactly(input);
            var save = new SaveFile(input, slot);
            var roles = save.ReadRoles();
            int? portHits = null;
            try
            {
                var ports = save.ReadPortValues().ToArray();
                portHits = ports.Count(p => p.Technology == 9999) + ports.Count(p => p.Trade == 9999);
            }
            catch (InvalidDataException ex) { Console.Error.WriteLine($"第 {name} 槽未核對港口，{ex.Message}"); }
            files.Add(new Sample(name, save.Date, roles, portHits));
            var skills = roles.SelectMany(r => r.Skills).ToArray();
            var stats = roles.SelectMany(r => r.Stats.Where(a => a.Id <= 5)).ToArray();
            Console.WriteLine($"{name,-5}  角色 {roles.Length,2}  五維最高 {stats.Max(a => a.Value),5}  " +
                $"技能最高 {skills.Max(a => a.Value),4}  技能 99 共 {skills.Count(a => a.Value == 99),2} 筆  " +
                $"港口 9999 共 {portHits?.ToString() ?? "未核對"} 筆");
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException)
        {
            throw new InvalidDataException($"第 {name} 槽無法完成核對，{ex.Message}", ex);
        }
    }

    if (files.Count == 0) throw new InvalidDataException("找不到 0 到 9 號存檔或其 .old 舊檔。");
    var output = Path.GetFullPath(args.Length > 1 ? args[1] : $"風帆紀元角色與技能-{DateTime.Now:yyyyMMdd-HHmmss}.html");
    if (!output.EndsWith(".html", StringComparison.OrdinalIgnoreCase))
        throw new IOException("報告請指定新的 .html 檔案。");
    using var template = new StreamReader(Assembly.GetExecutingAssembly().GetManifestResourceStream("RoleInspector.Report.html")!);
    var json = JsonSerializer.Serialize(files, new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase });
    var html = template.ReadToEnd().Replace("__ROLE_DATA__", json);
    using (var writer = new StreamWriter(new FileStream(output, FileMode.CreateNew, FileAccess.Write), new UTF8Encoding(false)))
        writer.Write(html);
    Console.WriteLine($"已產生唯讀報告 {output}");
    return 0;
}
catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException or ArgumentException)
{
    Console.Error.WriteLine($"無法產生報告，{ex.Message}");
    return 1;
}

internal sealed record Sample(string File, string Date, RoleInfo[] Roles, int? PortHits);
