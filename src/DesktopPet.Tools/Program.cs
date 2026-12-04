using System.Text;
using DesktopPet.Core;
using DesktopPet.Core.Definitions;
using DesktopPet.Core.Graphics;
using DesktopPet.Core.Simulation;

namespace DesktopPet.Tools;

/// <summary>
/// petkit — 寵物內容工具。
///   petkit list                         列出所有寵物與動畫
///   petkit validate [id...]              檢查 pet.json（有錯誤時結束碼為 1）
///   petkit render &lt;id|all&gt; [--anim a,b]  輸出每段動畫的 GIF 與逐格 PNG
///   petkit sheet &lt;id|all&gt;               輸出一張總覽圖（每段動畫一列）
///   petkit lineup                        全部寵物排排站
///   petkit sim [--pets a,b] [--seconds 20]  在模擬桌面上跑真正的 AI 與物理，輸出 GIF
///   petkit new &lt;id&gt; --from &lt;id&gt;          以既有寵物為基礎建立新寵物
///   petkit watch &lt;id&gt;                    檔案變更時自動重新輸出預覽
/// 共通參數：--pets &lt;資料夾&gt;（預設自動尋找 repo 的 pets/）、--out &lt;資料夾&gt;（預設 preview/）
/// </summary>
public static class Program
{
    public static int Main(string[] args)
    {
        Console.OutputEncoding = Encoding.UTF8;
        try
        {
            var a = new Args(args);
            return a.Command switch
            {
                "list" => List(a),
                "validate" => Validate(a),
                "render" => Render(a),
                "sheet" => Sheet(a),
                "lineup" => Lineup(a),
                "sim" => Sim(a),
                "new" => New(a),
                "watch" => Watch(a),
                "icon" => IconCmd(a),
                _ => Help(),
            };
        }
        catch (ToolException ex)
        {
            Console.Error.WriteLine("錯誤：" + ex.Message);
            return 2;
        }
    }

    private static int Help()
    {
        Console.WriteLine("""
            petkit — DesktopPet 寵物內容工具

              list                          列出寵物與動畫
              validate [id...]              檢查定義檔（錯誤時結束碼 1）
              render <id|all> [--anim a,b]  每段動畫輸出 GIF + 逐格 PNG
              sheet <id|all>                每隻寵物一張動畫總覽圖
              lineup [--anim idle]          全部寵物排排站
              sim [--pets a,b|all] [--seconds 20] [--icons 8] [--cursor]
                                            在模擬桌面上跑真實 AI，輸出 GIF 與快照
              new <id> --from <id> [--name 名稱]  建立新寵物
              watch <id>                    存檔時自動重新 render
              icon <id> --file app.ico      用寵物產生 Windows 圖示（16～256px）

            共通參數：
              --pets <dir>    寵物資料夾（預設自動尋找 repo 的 pets/）
              --out <dir>     輸出資料夾（預設 preview/）
              --scale <n>     放大倍率（預設 4）
              --seed <n>      亂數種子
            """);
        return 0;
    }

    // ───────── 共用 ─────────

    private static PetLibrary Load(Args a, bool print = true)
    {
        var dir = a.Get("pets") ?? FindPetsDir() ?? throw new ToolException("找不到 pets 資料夾，請用 --pets 指定");
        var lib = PetLibrary.Load(dir);
        if (print)
            foreach (var d in lib.Diagnostics)
                (d.Severity == Severity.Error ? Console.Error : Console.Out).WriteLine(d);
        return lib;
    }

    public static string? FindPetsDir()
    {
        foreach (var start in new[] { Directory.GetCurrentDirectory(), AppContext.BaseDirectory })
        {
            var dir = new DirectoryInfo(start);
            while (dir != null)
            {
                var p = Path.Combine(dir.FullName, "pets");
                if (Directory.Exists(Path.Combine(p, "_slime"))) return p;
                dir = dir.Parent;
            }
        }
        return null;
    }

    private static string OutDir(Args a) => a.Get("out") ?? Path.Combine(FindRepoRoot() ?? Directory.GetCurrentDirectory(), "preview");

    private static string? FindRepoRoot()
    {
        var p = FindPetsDir();
        return p == null ? null : Path.GetDirectoryName(p);
    }

    private static List<PetDefinition> Select(PetLibrary lib, string? which)
    {
        if (which == null || which == "all") return lib.Playable.ToList();
        var list = new List<PetDefinition>();
        foreach (var id in which.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            list.Add(lib.All.TryGetValue(id, out var d) ? d : throw new ToolException($"找不到寵物「{id}」"));
        return list;
    }

    private static uint Bg(Args a, uint fallback)
    {
        var s = a.Get("bg");
        if (s == null) return fallback;
        if (s == "none") return 0;
        return Argb.TryParse(s, out var c) ? c : fallback;
    }

    // ───────── 指令 ─────────

    private static int List(Args a)
    {
        var lib = Load(a, print: false);
        foreach (var p in lib.All.Values.OrderBy(p => p.Id, StringComparer.Ordinal))
        {
            Console.WriteLine($"{p.Id,-10} {p.Name}{(p.Abstract ? "（範本）" : "")}  {p.Description}");
            if (!p.Abstract)
            {
                Console.WriteLine($"           移動：{p.Movement.Mode}  行為：{string.Join(", ", p.Brain.Where(b => b.Weight > 0).Select(b => $"{b.Name}({b.Weight})"))}");
                Console.WriteLine($"           動畫：{string.Join(", ", p.Animations.Keys.OrderBy(k => k, StringComparer.Ordinal))}");
            }
        }
        if (lib.HasErrors) Console.Error.WriteLine("（有錯誤，請執行 petkit validate 查看）");
        return 0;
    }

    private static int Validate(Args a)
    {
        var lib = Load(a, print: false);
        var ids = a.Positional.Count > 0 ? a.Positional.ToHashSet() : null;
        int errors = 0, warnings = 0;
        foreach (var d in lib.Diagnostics)
        {
            if (ids != null && !ids.Contains(d.PetId)) continue;
            (d.Severity == Severity.Error ? Console.Error : Console.Out).WriteLine(d);
            if (d.Severity == Severity.Error) errors++; else warnings++;
        }
        // 再實際模擬一段時間，確認不會當掉
        foreach (var def in lib.Playable.Where(p => ids == null || ids.Contains(p.Id)))
        {
            try { Simulator.SmokeTest(def, seconds: 60); }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"錯誤 [{def.Id}] 模擬時發生例外：{ex.Message}");
                errors++;
            }
        }
        Console.WriteLine(errors == 0 ? $"✔ 通過（{warnings} 個警告）" : $"✘ {errors} 個錯誤、{warnings} 個警告");
        return errors == 0 ? 0 : 1;
    }

    private static int Render(Args a)
    {
        var lib = Load(a);
        var pets = Select(lib, a.Positional.FirstOrDefault());
        int scale = a.GetInt("scale", 4);
        double fps = a.GetDouble("fps", 30);
        uint bg = Bg(a, 0xFFE8EEF4);
        var only = a.Get("anim")?.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToHashSet();
        var outDir = OutDir(a);
        foreach (var def in pets)
        {
            foreach (var clip in def.Animations.Values)
            {
                if (only != null && !only.Contains(clip.Name)) continue;
                var frames = Previewer.RenderClip(def, clip.Name, fps, a.GetInt("seed", 1));
                var dir = Path.Combine(outDir, def.Id);
                var big = frames.Select(f => Previewer.Compose(f, scale, bg)).ToList();
                int delay = (int)Math.Round(100 / fps);
                GifWriter.Save(big, new[] { delay }, Path.Combine(dir, clip.Name + ".gif"));
                PngWriter.Save(Previewer.Strip(frames, scale, bg, step: Math.Max(1, (int)Math.Round(fps / 15))), Path.Combine(dir, clip.Name + ".png"));
                Console.WriteLine($"{def.Id}/{clip.Name}: {frames.Count} 格");
            }
        }
        Console.WriteLine("輸出到 " + outDir);
        return 0;
    }

    private static int Sheet(Args a)
    {
        var lib = Load(a);
        var pets = Select(lib, a.Positional.FirstOrDefault());
        int scale = a.GetInt("scale", 3);
        uint bg = Bg(a, 0xFFE8EEF4);
        foreach (var def in pets)
        {
            var sheet = Previewer.Sheet(def, scale, bg, a.GetDouble("fps", 12), a.GetInt("max", 14));
            var path = Path.Combine(OutDir(a), def.Id, "sheet.png");
            PngWriter.Save(sheet, path);
            Console.WriteLine(path);
        }
        return 0;
    }

    private static int Lineup(Args a)
    {
        var lib = Load(a);
        var pets = Select(lib, a.Get("only"));
        var img = Previewer.Lineup(pets, a.Get("anim") ?? "idle", a.GetInt("scale", 4), Bg(a, 0xFFE8EEF4), a.GetDouble("time", 0.3));
        var path = a.Get("file") ?? Path.Combine(OutDir(a), "lineup.png");
        PngWriter.Save(img, path);
        Console.WriteLine(path);
        if (a.Has("gif"))
        {
            var frames = Previewer.LineupAnimated(pets, a.Get("anim") ?? "idle", a.GetInt("scale", 3), Bg(a, 0xFFE8EEF4), a.GetDouble("seconds", 3));
            var gif = Path.ChangeExtension(path, ".gif");
            GifWriter.Save(frames, new[] { 5 }, gif);
            Console.WriteLine(gif);
        }
        return 0;
    }

    private static int IconCmd(Args a)
    {
        var lib = Load(a, print: false);
        var id = a.Positional.FirstOrDefault() ?? "bobo";
        var def = lib.Get(id) ?? throw new ToolException($"找不到寵物「{id}」");
        var art = Previewer.IconArt(def);
        var sizes = new[] { 16, 20, 24, 32, 40, 48, 64, 256 };
        var images = sizes.Select(s => PngWriter.Encode(art.FitSquare(s))).ToList();
        var path = a.Get("file") ?? Path.Combine(OutDir(a), id + ".ico");
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        using (var fs = File.Create(path))
        using (var w = new BinaryWriter(fs))
        {
            w.Write((short)0); w.Write((short)1); w.Write((short)sizes.Length);
            int offset = 6 + 16 * sizes.Length;
            for (int i = 0; i < sizes.Length; i++)
            {
                w.Write((byte)(sizes[i] >= 256 ? 0 : sizes[i]));
                w.Write((byte)(sizes[i] >= 256 ? 0 : sizes[i]));
                w.Write((byte)0); w.Write((byte)0);
                w.Write((short)1); w.Write((short)32);
                w.Write(images[i].Length);
                w.Write(offset);
                offset += images[i].Length;
            }
            foreach (var img in images) w.Write(img);
        }
        Console.WriteLine(path);
        return 0;
    }

    private static int Sim(Args a)
    {
        var lib = Load(a);
        var pets = Select(lib, a.Get("pets-list") ?? a.Get("pet") ?? a.Positional.FirstOrDefault());
        var opt = new Simulator.Options
        {
            Width = a.GetInt("width", 960),
            Height = a.GetInt("height", 540),
            Seconds = a.GetDouble("seconds", 20),
            Scale = a.GetInt("scale", 2),
            Icons = a.GetInt("icons", 10),
            Seed = a.GetInt("seed", 7),
            Cursor = a.Has("cursor"),
            Fps = a.GetDouble("fps", 15),
            Trace = a.Has("trace"),
        };
        var result = Simulator.Run(pets, opt);
        var dir = OutDir(a);
        var gif = a.Get("file") ?? Path.Combine(dir, "sim.gif");
        GifWriter.Save(result.Frames, new[] { (int)Math.Round(100 / opt.Fps) }, gif);
        var stripPath = Path.ChangeExtension(gif, ".png");
        PngWriter.Save(result.Snapshots, stripPath);
        Console.WriteLine(gif);
        Console.WriteLine(stripPath);
        foreach (var line in result.Log) Console.WriteLine(line);
        return 0;
    }

    private static int New(Args a)
    {
        var id = a.Positional.FirstOrDefault() ?? throw new ToolException("請指定新寵物的 id，例如 petkit new berry --from bobo");
        var from = a.Get("from") ?? "_slime";
        var petsDir = a.Get("pets") ?? FindPetsDir() ?? throw new ToolException("找不到 pets 資料夾");
        var lib = PetLibrary.Load(petsDir);
        if (!lib.All.TryGetValue(from, out var baseDef)) throw new ToolException($"找不到「{from}」");
        var dir = Path.Combine(petsDir, id);
        if (Directory.Exists(dir)) throw new ToolException($"{dir} 已存在");
        Directory.CreateDirectory(dir);
        var palette = string.Join(",\n", new[] { 'K', 'k', '1', '2', '3', '4', '5' }
            .Where(c => baseDef.Palette.Has(c))
            .Select(c => $"    \"{c}\": \"{Argb.ToHex(baseDef.Palette[c])}\""));
        var json = $$"""
            {
              "$schema": "../pet.schema.json",
              // 以「{{from}}」為基礎。只要寫想改的欄位，其餘自動繼承。
              "extends": "{{from}}",
              "name": "{{a.Get("name") ?? id}}",
              "description": "",
              // 換顏色最快的方法：改這幾個色票（K/k = 輪廓，1~4 = 由暗到亮，5 = 高光）
              "palette": {
            {{palette}}
              }
            }
            """;
        File.WriteAllText(Path.Combine(dir, "pet.json"), json.Replace("\r\n", "\n") + "\n");
        Console.WriteLine($"已建立 {Path.Combine(dir, "pet.json")}");
        Console.WriteLine($"下一步：petkit render {id} 然後看 preview/{id}/ 的圖");
        return 0;
    }

    private static int Watch(Args a)
    {
        var id = a.Positional.FirstOrDefault() ?? throw new ToolException("請指定寵物 id");
        var petsDir = a.Get("pets") ?? FindPetsDir() ?? throw new ToolException("找不到 pets 資料夾");
        using var w = new FileSystemWatcher(petsDir) { IncludeSubdirectories = true, EnableRaisingEvents = true, Filter = "*.json" };
        var changed = new AutoResetEvent(true);
        w.Changed += (_, _) => changed.Set();
        w.Created += (_, _) => changed.Set();
        Console.WriteLine($"監看 {petsDir}，按 Ctrl+C 結束");
        while (true)
        {
            changed.WaitOne();
            Thread.Sleep(250);
            changed.Reset();
            try
            {
                Render(new Args(new[] { "render", id }.Concat(a.Raw.Skip(2)).ToArray()));
                Sheet(new Args(new[] { "sheet", id }.Concat(a.Raw.Skip(2)).ToArray()));
            }
            catch (Exception ex) { Console.Error.WriteLine(ex.Message); }
        }
    }
}

public sealed class ToolException(string message) : Exception(message);

public sealed class Args
{
    public string Command { get; } = "help";
    public List<string> Positional { get; } = new();
    public string[] Raw { get; }
    private readonly Dictionary<string, string?> _opts = new(StringComparer.OrdinalIgnoreCase);

    public Args(string[] args)
    {
        Raw = args;
        if (args.Length > 0) Command = args[0];
        for (int i = 1; i < args.Length; i++)
        {
            if (args[i].StartsWith("--"))
            {
                var key = args[i][2..];
                string? val = i + 1 < args.Length && !args[i + 1].StartsWith("--") ? args[++i] : null;
                _opts[key] = val;
            }
            else Positional.Add(args[i]);
        }
        // --pets 同時可能是資料夾或清單：sim 指令用 --pets a,b 指定寵物
        if (Command == "sim" && _opts.TryGetValue("pets", out var pv) && pv != null && !Directory.Exists(pv))
        {
            _opts.Remove("pets");
            _opts["pets-list"] = pv;
        }
    }

    public bool Has(string k) => _opts.ContainsKey(k);
    public string? Get(string k) => _opts.TryGetValue(k, out var v) ? v : null;
    public int GetInt(string k, int d) => int.TryParse(Get(k), out var v) ? v : d;
    public double GetDouble(string k, double d) => double.TryParse(Get(k), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var v) ? v : d;
}
