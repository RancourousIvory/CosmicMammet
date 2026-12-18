// dotnet run -- generate   rebuild CosmicMammet/Data/cosmic-data.json from the installed game, then check it
// dotnet run -- check      compare the committed file with the installed game without changing it
// Optional second argument: the game's sqpack folder.
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using CosmicMammet.Core;
using Lumina;

var mode = args.Length > 0 ? args[0] : "check";
var sqpack = args.Length > 1 ? args[1] : @"C:\Program Files (x86)\SquareEnix\FINAL FANTASY XIV - A Realm Reborn\game\sqpack";
var file = Path.GetFullPath(Path.Combine(Here(), "..", "..", "CosmicMammet", "Data", "cosmic-data.json"));
var gd = new GameData(sqpack, new LuminaOptions { DefaultExcelLanguage = Lumina.Data.Language.English });
var version = File.ReadAllText(Path.Combine(sqpack, "..", "ffxivgame.ver")).Trim();

if (mode == "generate")
{
    Directory.CreateDirectory(Path.GetDirectoryName(file)!);
    File.WriteAllText(file, Write(Builder.Build(gd, version)));
    Console.WriteLine($"Wrote cosmic-data.json for game version {version}.");
}
else if (mode != "check")
{
    Console.WriteLine("Use 'generate' or 'check'.");
    return 2;
}

using var stream = File.OpenRead(file);
var tables = CosmicData.Parse(stream).Tables;
if (tables.GameVersion != version)
    Console.WriteLine($"Note: the file is from game version {tables.GameVersion}, the installed game is {version}.");
return Coverage.Run(gd, tables) == 0 ? 0 : 1;

// One array entry per line, so a patch shows up as a readable diff.
static string Write(CosmicTables t)
{
    var sb = new StringBuilder("{\n");
    var props = typeof(CosmicTables).GetProperties();
    for (var i = 0; i < props.Length; i++)
    {
        sb.Append($"\"{JsonNamingPolicy.CamelCase.ConvertName(props[i].Name)}\": ");
        var v = props[i].GetValue(t);
        if (v is Array a)
            sb.Append("[\n").Append(string.Join(",\n", a.Cast<object>().Select(x => JsonSerializer.Serialize(x, x.GetType(), CosmicData.Json)))).Append("\n]");
        else
            sb.Append(JsonSerializer.Serialize(v, CosmicData.Json));
        sb.Append(i < props.Length - 1 ? ",\n" : "\n");
    }
    return sb.Append("}\n").ToString();
}

static string Here([CallerFilePath] string path = "") => Path.GetDirectoryName(path)!;
