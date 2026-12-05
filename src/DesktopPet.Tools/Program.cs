using System.Text;
using System.Text.Json.Nodes;
using DesktopPet.Core;
using DesktopPet.Core.Definitions;
using DesktopPet.Core.Editing;
using DesktopPet.Core.Features.Jobs;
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
///   petkit new &lt;id&gt; --from &lt;id&gt;          以既有寵物為基礎建立新寵物（--color 一鍵配色）
///   petkit set &lt;id&gt; 路徑=值 ...            修改欄位（和寵物工作室用同一套邏輯）
///   petkit deco [id] [+裝飾] [-裝飾] ...      混搭其他品種的花紋、配件、特效，換眼睛與嘴巴
///   petkit draw &lt;id&gt; &lt;種類&gt; 列/列 ...       自己畫眼睛、嘴巴、花紋、配件、特效（和工作室的像素編輯器同一套邏輯）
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
                "set" => Set(a),
                "deco" => Deco(a),
                "draw" => Draw(a),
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
                  [--windows 0-3] [--home] [--move-windows] [--typing] [--area right] [--throw]
                                            在模擬桌面上跑真實 AI，輸出 GIF 與快照
                                            --windows 放假的資料夾視窗、--home 第一隻住在視窗裡、
                                            --move-windows 模擬使用者拖動視窗、
                                            --typing 模擬在輸入框打字（寵物要讓路）、
                                            --area 活動範圍 left|right|0.6:1|500:900、
                                            --throw 把寵物丟向別的寵物（撞飛／掉在頭上彈開）
                  [--job 0:working,8:needs-you,20:seen,26:done] [--job-window]
                                            --job 手上工作的狀態變化（秒數:狀態），看寵物工作、叫你的樣子；
                                            --job-window 工作在視窗裡（要有 --windows）：工作中站到那個視窗上
              new <id> --from <id> [--name 名稱] [--color #rrggbb] [--into <dir>]
                                            建立新寵物；--color 依主色自動配色
              set <id> 路徑=值 [路徑=值...] [--force]
                                            修改欄位（例：body.peak=0.6 movement.mode=slide
                                            palette.3=#ff9ad5 color=#ff9ad5；路徑= 留空 = 恢復繼承）
              deco [id]                     列出可以混搭的裝飾（有 id 時標出這隻已經有的）
              deco <id> +裝飾 -裝飾 裝飾.參數=值 eyes=樣式 mouth=樣式 inner=裝飾|none [--force]
                                            加上 / 拿掉其他品種的花紋、配件、特效（像素圖與顏色自動複製），
                                            例：deco berry +spark.acc.bolt -bobo.inner eyes=bean mouth=cat
                                                spark.acc.bolt.height=2 magma.ambient.ember.every=3
              draw <id>                     列出這隻寵物身上可以改畫的東西（編號）
              draw <id> <種類> 列/列/列 [列/列...] [選項]
                                            自己畫：種類 eyes mouth pattern inner acc fx；
                                            每個參數是一格，列之間用 / 分隔，. = 透明。例：
                                              draw berry acc ..H../.HhH./..K../..K.. --label 小花
                                              draw berry eyes .W./EEE/EEE          （半閉、閉上自動產生）
                                              draw berry fx ..Y../.YyY./..Y.. ..y.. --motion rise --every 3
                                            --edit <編號> 改畫原本的（不給列 = 只改選項）、--remove <編號> 拿掉
                                            --pivot x,y 對齊點（預設：mouth 上緣中間、acc 下緣中間、其他中心）
                                            --colors a=#rrggbb,b=#rrggbb 列裡的 a、b 換成新增的顏色
                                            選項：--label  --x --y（花紋 -1～1、0～1）
                                                  --x --height --anchor top|face|center|bottom --no-tilt（配件）
                                                  --motion rise|fall|twinkle|burst --every 秒 --count 個（特效）
                                                  --motion rise|twinkle --count 個（身體裡的東西）
                                                  --no-blink（眼睛：自己給 睜開 半閉 閉上 三格）
              watch <id>                    存檔時自動重新 render
              icon <id> --file app.ico      用寵物產生 Windows 圖示（16～256px）

            共通參數：
              --pets <dir>    寵物資料夾（預設自動尋找 repo 的 pets/）
              --extra <dir>   再多載入的寵物資料夾（可用 ; 分隔多個）
              --user          也載入使用者自己做的寵物（%APPDATA%\DesktopPet\pets，寵物工作室存的地方）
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
        var lib = PetLibrary.Load(LibraryDirs(a, dir));
        if (print)
            foreach (var d in lib.Diagnostics)
                (d.Severity == Severity.Error ? Console.Error : Console.Out).WriteLine(d);
        return lib;
    }

    /// <summary>使用者用寵物工作室做的寵物放在這裡。</summary>
    public static string UserPetsDir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "DesktopPet", "pets");

    private static IEnumerable<string> LibraryDirs(Args a, string petsDir)
    {
        yield return petsDir;
        if (a.Has("user")) yield return UserPetsDir;
        foreach (var e in (a.Get("extra") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            yield return e;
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
                Console.WriteLine($"           移動：{p.Movement.Mode}  行為：{string.Join(", ", p.Brain.Where(b => b.Weight > 0 && !BehaviorRegistry.IsConfigOnly(b.Name)).Select(b => $"{b.Name}({b.Weight})"))}");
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
            Windows = a.GetInt("windows", 0),
            Home = a.Has("home"),
            MoveWindows = a.Has("move-windows"),
            Typing = a.Has("typing"),
            Area = ParseArea(a.Get("area"), a.GetInt("width", 960)),
            Throw = a.Has("throw"),
            Job = ParseJob(a.Get("job")),
            JobWindow = a.Has("job-window"),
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

    /// <summary>--job 0:working,8:needs-you,20:seen,26:done,32:none（秒數:狀態；seen = 使用者看過了）</summary>
    private static List<(double, JobState?, bool)>? ParseJob(string? text)
    {
        if (text == null) return null;
        var list = new List<(double, JobState?, bool)>();
        JobState? state = null;
        foreach (var part in text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            int c = part.IndexOf(':');
            if (c <= 0 || !double.TryParse(part[..c], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var t))
                throw new ToolException($"看不懂 --job「{part}」：要寫 秒數:狀態，例如 0:working,8:needs-you,20:seen,26:done");
            var name = part[(c + 1)..];
            if (name == "seen") { list.Add((t, state, true)); continue; }
            state = name == "none" ? null
                : SignalPayloads.ParseState(name) ?? throw new ToolException($"看不懂的狀態「{name}」：working、needs-you、done、failed、seen、none");
            list.Add((t, state, false));
        }
        return list;
    }

    /// <summary>--area left|right|0.6:1（畫面寬度的比例）|500:900（像素）</summary>
    private static Range2? ParseArea(string? text, int width)
    {
        if (text == null) return null;
        switch (text)
        {
            case "left": return new Range2(0, width * 0.35);
            case "right": return new Range2(width * 0.65, width);
        }
        var parts = text.Split(':', '-', ',');
        if (parts.Length == 2
            && double.TryParse(parts[0], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var lo)
            && double.TryParse(parts[1], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var hi))
            return lo <= 1 && hi <= 1 ? new Range2(lo * width, hi * width) : new Range2(lo, hi);
        throw new ToolException($"看不懂 --area「{text}」：用 left、right、0.6:1（畫面寬度的比例）或 500:900（像素）");
    }

    private static int New(Args a)
    {
        var id = a.Positional.FirstOrDefault() ?? throw new ToolException("請指定新寵物的 id，例如 petkit new berry --from bobo");
        if (!PetIds.IsValid(id)) throw new ToolException(PetIds.Rule);
        var from = a.Get("from") ?? "_slime";
        var petsDir = a.Get("pets") ?? FindPetsDir() ?? throw new ToolException("找不到 pets 資料夾");
        var lib = PetLibrary.Load(LibraryDirs(a, petsDir));
        if (!lib.All.TryGetValue(from, out var baseDef)) throw new ToolException($"找不到「{from}」");
        var into = a.Get("into") ?? petsDir;
        var dir = Path.Combine(into, id);
        if (Directory.Exists(dir)) throw new ToolException($"{dir} 已存在");
        bool inRepo = Path.GetFullPath(into).TrimEnd('/', '\\') == Path.GetFullPath(petsDir).TrimEnd('/', '\\');
        var draft = PetDraft.CreateFrom(lib, from, id, into, a.Get("name") ?? id, inRepo ? "../pet.schema.json" : null);
        if (a.Get("color") is { } hex)
        {
            if (!Argb.TryParse(hex, out var c)) throw new ToolException($"看不懂的顏色「{hex}」，請用 #rrggbb");
            draft.SetColors(PaletteGenerator.FromBase(c));
        }
        else
        {
            // 把最常改的色票先寫出來，方便直接改
            var palette = new JsonObject();
            foreach (var k in new[] { 'K', 'k', '1', '2', '3', '4', '5' })
                if (baseDef.Palette.Has(k)) palette[k.ToString()] = Argb.ToHex(baseDef.Palette[k]);
            draft.Own["palette"] = palette;
            draft.Rebuild();
        }
        if (draft.HasErrors) throw new ToolException(string.Join("\n", draft.Diagnostics));
        draft.Save();
        // 開頭加一行說明（載入時註解會被忽略）
        var text = $"// 以「{from}」{NewHeaderTail}\n" + File.ReadAllText(draft.FilePath);
        File.WriteAllText(draft.FilePath, text);
        Console.WriteLine($"已建立 {draft.FilePath}");
        Console.WriteLine($"下一步：petkit render {id}{(inRepo ? "" : $" --extra {into}")} 然後看 preview/{id}/ 的圖");
        return 0;
    }

    /// <summary>用和寵物工作室相同的邏輯改欄位：和父定義一樣的值自動省略、改完先檢查再存檔。</summary>
    private static int Set(Args a)
    {
        var id = a.Positional.FirstOrDefault() ?? throw new ToolException("請指定寵物 id，例如 petkit set berry body.peak=0.6");
        var lib = Load(a, print: false);
        if (lib.OwnJson(id) == null) throw new ToolException($"找不到寵物「{id}」");
        var draft = PetDraft.Open(lib, id);
        CheckComments(a, draft);
        foreach (var arg in a.Positional.Skip(1))
        {
            int eq = arg.IndexOf('=');
            if (eq <= 0) throw new ToolException($"「{arg}」要寫成 路徑=值");
            string path = arg[..eq].Trim(), value = arg[(eq + 1)..].Trim();
            if (path == "color")
            {
                if (!Argb.TryParse(value, out var c)) throw new ToolException($"看不懂的顏色「{value}」");
                draft.SetColors(PaletteGenerator.FromBase(c));
                Console.WriteLine($"  palette = 依 {Argb.ToHex(c)} 自動配色");
                continue;
            }
            else if (value.Length == 0) draft.Reset(path);
            else
            {
                JsonNode? node;
                try { node = JsonNode.Parse(value); }
                catch (System.Text.Json.JsonException) { node = JsonValue.Create(value); } // 不是 JSON 就當字串
                draft.Set(path, node);
            }
            Console.WriteLine($"  {path} = {draft.Get(path.Split('[')[0])?.ToJsonString() ?? "（繼承）"}");
        }
        var problems = draft.SmokeTest(60);
        foreach (var d in problems) (d.Severity == Severity.Error ? Console.Error : Console.Out).WriteLine(d);
        if (problems.Any(d => d.Severity == Severity.Error))
        {
            Console.Error.WriteLine("✘ 有錯誤，沒有存檔");
            return 1;
        }
        draft.Save();
        Console.WriteLine($"✔ 已存檔 {draft.FilePath}");
        return 0;
    }

    /// <summary>混搭裝飾：和寵物工作室「裝飾」分頁同一套邏輯（DesktopPet.Core/Editing/Decorations.cs）。</summary>
    private static int Deco(Args a)
    {
        var lib = Load(a, print: false);
        var catalog = Decorations.Catalog(lib);
        var id = a.Positional.FirstOrDefault();
        if (id == null || id == "list")
        {
            PrintDecorations(catalog, null);
            return 0;
        }
        if (lib.OwnJson(id) == null) throw new ToolException($"找不到寵物「{id}」");
        var draft = PetDraft.Open(lib, id);
        var changes = a.Positional.Skip(1).ToList();
        if (changes.Count == 0)
        {
            PrintDecorations(catalog, draft);
            return 0;
        }
        CheckComments(a, draft);

        Decoration Find(string decoId)
            => catalog.FirstOrDefault(d => d.Id == decoId)
               ?? throw new ToolException($"沒有裝飾「{decoId}」。用 petkit deco 看看有哪些");

        foreach (var arg in changes)
        {
            if (arg.StartsWith('+'))
            {
                var deco = Find(arg[1..]);
                if (deco.Kind == DecorationKind.Inner) Decorations.SetInner(draft, deco);
                else deco.Add(draft);
                Console.WriteLine($"  + {deco.Title}");
                continue;
            }
            if (arg.StartsWith('-'))
            {
                var deco = Find(arg[1..]);
                deco.Remove(draft);
                Console.WriteLine($"  - {deco.Title}");
                continue;
            }
            int eq = arg.IndexOf('=');
            if (eq <= 0) throw new ToolException($"看不懂「{arg}」：要寫 +裝飾、-裝飾 或 名稱=值");
            string key = arg[..eq].Trim(), value = arg[(eq + 1)..].Trim();
            switch (key)
            {
                case "eyes":
                    if (FaceStyles.Eyes.All(e => e.Id != value))
                        throw new ToolException($"沒有眼睛樣式「{value}」，可用：{string.Join(", ", FaceStyles.Eyes.Select(e => $"{e.Id}（{e.Label}）"))}");
                    FaceStyles.SetEyes(draft, value);
                    Console.WriteLine($"  眼睛 = {FaceStyles.CurrentEyes(draft)?.Label}");
                    break;
                case "mouth":
                    if (FaceStyles.Mouths.All(m => m.Id != value))
                        throw new ToolException($"沒有嘴巴樣式「{value}」，可用：{string.Join(", ", FaceStyles.Mouths.Select(m => $"{m.Id}（{m.Label}）"))}");
                    FaceStyles.SetMouth(draft, value);
                    Console.WriteLine($"  嘴巴 = {FaceStyles.CurrentMouth(draft)?.Label}");
                    break;
                case "inner":
                    Decorations.SetInner(draft, value == "none" ? null : Find(value));
                    Console.WriteLine($"  身體裡 = {Decorations.CurrentInner(draft, catalog)?.Title ?? "（沒有）"}");
                    break;
                default:
                {
                    var deco = catalog.Where(d => key.StartsWith(d.Id + ".", StringComparison.Ordinal)).MaxBy(d => d.Id.Length)
                               ?? throw new ToolException($"看不懂「{key}」：要寫 裝飾id.參數=值，例如 spark.acc.bolt.height=2");
                    var param = key[(deco.Id.Length + 1)..];
                    if (deco.Params.All(p => p.Id != param))
                        throw new ToolException($"「{deco.Title}」沒有參數「{param}」，可用：{string.Join(", ", deco.Params.Select(p => $"{p.Id}（{p.Label}）"))}");
                    if (!deco.IsOn(draft)) throw new ToolException($"{id} 身上沒有「{deco.Title}」，先用 +{deco.Id} 加上");
                    if (!double.TryParse(value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var v))
                        throw new ToolException($"「{value}」不是數字");
                    deco.Set(draft, param, v);
                    Console.WriteLine($"  {deco.Title} {param} = {deco.Get(draft, param)}");
                    break;
                }
            }
        }
        var problems = draft.SmokeTest(60);
        foreach (var d in problems) (d.Severity == Severity.Error ? Console.Error : Console.Out).WriteLine(d);
        if (problems.Any(d => d.Severity == Severity.Error))
        {
            Console.Error.WriteLine("✘ 有錯誤，沒有存檔");
            return 1;
        }
        draft.Save();
        Console.WriteLine($"✔ 已存檔 {draft.FilePath}");
        return 0;
    }

    /// <summary>自己畫裝飾：和寵物工作室的像素編輯器同一套邏輯（DesktopPet.Core/Editing/Drawings.cs）。</summary>
    private static int Draw(Args a)
    {
        var id = a.Positional.FirstOrDefault() ?? throw new ToolException("請指定寵物 id，例如 petkit draw berry acc ..H../.HhH./..K..");
        var lib = Load(a, print: false);
        if (lib.OwnJson(id) == null) throw new ToolException($"找不到寵物「{id}」");
        var draft = PetDraft.Open(lib, id);
        var targets = Drawing.Existing(draft);
        DrawingTarget Target(string what)
        {
            if (int.TryParse(what, out var n) && n >= 1 && n <= targets.Count) return targets[n - 1];
            return targets.FirstOrDefault(t => t.Key == what || t.Label == what || t.Label.EndsWith("：" + what))
                   ?? throw new ToolException($"沒有「{what}」，用 petkit draw {id} 看編號");
        }

        if (a.Get("remove") is { } rm)
        {
            var t = Target(rm);
            var dr0 = Drawing.Open(draft, t);
            if (!dr0.CanRemove(draft)) throw new ToolException($"「{t.Label}」是繼承來的，不能拿掉");
            CheckComments(a, draft);
            dr0.Remove(draft);
            Console.WriteLine($"  - {t.Label}");
            return SaveChecked(draft);
        }
        var kindArg = a.Positional.Skip(1).FirstOrDefault();
        if (kindArg == null && !a.Has("edit"))
        {
            Console.WriteLine($"{id} 身上可以改畫的東西（petkit draw {id} --edit <編號> 列/列…）：");
            for (int i = 0; i < targets.Count; i++) Console.WriteLine($"  {i + 1,2}. {targets[i].Label}");
            Console.WriteLine("畫新的：petkit draw <id> eyes|mouth|pattern|inner|acc|fx 列/列/列 …");
            return 0;
        }

        Drawing dr;
        List<string> frames;
        if (a.Get("edit") is { } edit)
        {
            dr = Drawing.Open(draft, Target(edit));
            frames = a.Positional.Skip(1).ToList();
        }
        else
        {
            var kind = kindArg switch
            {
                "eyes" or "eye" => DrawKind.Eyes,
                "mouth" => DrawKind.Mouth,
                "pattern" => DrawKind.Pattern,
                "inner" => DrawKind.Inner,
                "acc" or "accessory" => DrawKind.Accessory,
                "fx" or "effect" => DrawKind.Effect,
                _ => throw new ToolException($"看不懂種類「{kindArg}」：eyes mouth pattern inner acc fx"),
            };
            dr = Drawing.New(draft, kind);
            frames = a.Positional.Skip(2).ToList();
            if (frames.Count == 0) throw new ToolException("請給至少一格，例如 ..H../.HhH./..K..（列之間用 / 分隔）");
        }

        // 新顏色：列裡的佔位字元換成調色盤裡可用的字元
        var colors = new Dictionary<char, char>();
        foreach (var pair in (a.Get("colors") ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            int eq = pair.IndexOf('=');
            if (eq != 1 || !Argb.TryParse(pair[2..], out var c)) throw new ToolException($"--colors 要寫成 a=#rrggbb，看不懂「{pair}」");
            colors[pair[0]] = dr.AddColor(draft, c);
        }

        if (frames.Count > 0)
        {
            if (dr.Kind == DrawKind.Eyes)
            {
                if (frames.Count != 1 && frames.Count != 3) throw new ToolException("眼睛給一格（睜開）或三格（睜開 半閉 閉上）");
                dr.AutoBlink = frames.Count == 1 && !a.Has("no-blink");
            }
            else if (!dr.CanAddFrames && frames.Count != 1) throw new ToolException($"{dr.Title}只能有一格");
            else if (frames.Count > dr.MaxFrames) throw new ToolException($"{dr.Title}最多 {dr.MaxFrames} 格");
            while (dr.CanAddFrames && dr.Frames.Count < frames.Count) dr.AddFrame(dr.Frames.Count - 1, copy: false);
            while (dr.CanAddFrames && dr.Frames.Count > frames.Count) dr.RemoveFrame(dr.Frames.Count - 1);
            (int X, int Y)? pivot = null;
            if (a.Get("pivot") is { } pv)
            {
                var parts = pv.Split(',');
                if (parts.Length != 2 || !int.TryParse(parts[0], out var px) || !int.TryParse(parts[1], out var py))
                    throw new ToolException("--pivot 要寫成 x,y");
                pivot = (px, py);
            }
            for (int i = 0; i < frames.Count; i++)
            {
                var rows = frames[i].Split('/');
                int w = rows.Max(r => r.Length), h = rows.Length;
                // 給的這一格自己的對齊點（嘴巴：上緣中間；配件：下緣中間；其他：中心）
                var (px, py) = pivot ?? (dr.Kind == DrawKind.Mouth ? (w / 2, 0) : Drawing.Reference(dr.Kind, w, h));
                var stamp = new JsonObject
                {
                    ["rows"] = new JsonArray(rows.Select(r => (JsonNode?)JsonValue.Create(new string(r.Select(ch => colors.TryGetValue(ch, out var k) ? k : ch).ToArray()))).ToArray()),
                    ["pivot"] = new JsonArray((double)px, (double)py),
                };
                var (rx, ry) = Drawing.Reference(dr.Kind, dr.CanvasWidth, dr.CanvasHeight);
                dr.Frames[i].Art = PixelArt.Place(stamp, dr.CanvasWidth, dr.CanvasHeight, rx, ry);
                foreach (var ch in dr.Frames[i].Art.UsedKeys)
                    if (dr.ColorOf(draft, ch) == null) throw new ToolException($"調色盤裡沒有「{ch}」（新顏色用 --colors {ch}=#rrggbb）");
            }
        }

        if (a.Get("label") is { } label) dr.Label = label;
        if (a.Has("x")) dr.X = a.GetDouble("x", dr.X);
        if (a.Has("y")) dr.Y = a.GetDouble("y", dr.Y);
        if (a.Has("height")) dr.Y = a.GetDouble("height", dr.Y);
        if (a.Get("anchor") is { } anchor)
        {
            if (Drawing.Anchors.All(x => x.Id != anchor)) throw new ToolException("--anchor 可用：" + string.Join(" ", Drawing.Anchors.Select(x => $"{x.Id}（{x.Label}）")));
            dr.Anchor = anchor;
        }
        if (a.Has("no-tilt")) dr.AutoTilt = false;
        if (a.Get("motion") is { } motion)
        {
            var ok = dr.Kind == DrawKind.Inner ? Drawing.InnerMotions.Select(m => m.Id) : Drawing.EffectMotions.Select(m => m.Id);
            if (!ok.Contains(motion)) throw new ToolException("--motion 可用：" + string.Join(" ", ok));
            dr.Motion = motion;
        }
        if (a.Has("every")) dr.Every = a.GetDouble("every", dr.Every);
        if (a.Has("count")) dr.Count = a.GetInt("count", dr.Count);

        CheckComments(a, draft);
        dr.Apply(draft);
        Console.WriteLine($"  {(dr.IsNew ? "+" : "✎")} {dr.Title}{(dr.HasLabel ? "「" + dr.Label + "」" : "")}");
        int rc = SaveChecked(draft);
        if (rc == 0) Console.WriteLine($"下一步：petkit sheet {id} 然後看 preview/{id}/sheet.png");
        return rc;
    }

    /// <summary>
    /// 存檔會重新排版、移除 // 註解：檔案裡有自己寫的註解時要加 --force。
    /// petkit new 自動加在第一行的說明不算（拿掉也沒關係）。
    /// </summary>
    private static void CheckComments(Args a, PetDraft draft)
    {
        if (a.Has("force") || !File.Exists(draft.FilePath)) return;
        var lines = File.ReadAllLines(draft.FilePath).Where(l => !IsNewHeader(l));
        if (lines.Any(l => l.Contains("//")))
            throw new ToolException($"{draft.FilePath} 裡有 // 註解，存檔時會移除註解。確定的話加上 --force");
    }

    private const string NewHeaderTail = "為基礎。只要寫想改的欄位，其餘自動繼承。欄位說明：docs/PET_FORMAT.md";

    private static bool IsNewHeader(string line)
    {
        var t = line.Trim();
        return t.StartsWith("// 以「", StringComparison.Ordinal) && t.EndsWith(NewHeaderTail, StringComparison.Ordinal);
    }

    private static int SaveChecked(PetDraft draft)
    {
        var problems = draft.SmokeTest(60);
        foreach (var d in problems) (d.Severity == Severity.Error ? Console.Error : Console.Out).WriteLine(d);
        if (problems.Any(d => d.Severity == Severity.Error))
        {
            Console.Error.WriteLine("✘ 有錯誤，沒有存檔");
            return 1;
        }
        draft.Save();
        Console.WriteLine($"✔ 已存檔 {draft.FilePath}");
        return 0;
    }

    private static void PrintDecorations(IReadOnlyList<Decoration> catalog, PetDraft? draft)
    {
        var titles = new Dictionary<DecorationKind, string>
        {
            [DecorationKind.Pattern] = "花紋",
            [DecorationKind.Inner] = "身體裡的東西（只能選一種：inner=裝飾 或 inner=none）",
            [DecorationKind.Accessory] = "配件",
            [DecorationKind.Ambient] = "特效（平常會自己冒出來）",
        };
        foreach (var (kind, title) in titles)
        {
            Console.WriteLine(title);
            foreach (var d in catalog.Where(x => x.Kind == kind))
            {
                string mark = draft == null ? "  " : d.IsOn(draft) ? "✔ " : "· ";
                string ps = d.Params.Count == 0 ? "" : "  參數：" + string.Join(" ", d.Params.Select(p =>
                    draft != null && d.Get(draft, p.Id) is { } v ? $"{p.Id}={v.ToString(System.Globalization.CultureInfo.InvariantCulture)}" : p.Id));
                Console.WriteLine($"  {mark}{d.Id,-24} {d.Title}{ps}");
            }
        }
        Console.WriteLine("眼睛（eyes=）：" + string.Join("  ", FaceStyles.Eyes.Select(e =>
            (draft != null && FaceStyles.CurrentEyes(draft) == e ? "✔" : "") + $"{e.Id} {e.Label}")));
        Console.WriteLine("嘴巴（mouth=）：" + string.Join("  ", FaceStyles.Mouths.Select(m =>
            (draft != null && FaceStyles.CurrentMouth(draft) == m ? "✔" : "") + $"{m.Id} {m.Label}")));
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
    private static readonly HashSet<string> Flags = new(StringComparer.OrdinalIgnoreCase) { "force", "user", "cursor", "trace", "gif", "home", "move-windows", "typing", "throw", "no-tilt", "no-blink" };

    public Args(string[] args)
    {
        Raw = args;
        if (args.Length > 0) Command = args[0];
        for (int i = 1; i < args.Length; i++)
        {
            if (args[i].StartsWith("--"))
            {
                var key = args[i][2..];
                // 開關型選項不吃後面的參數（不然 set --force a=1 會把 a=1 當成 --force 的值）
                string? val = !Flags.Contains(key) && i + 1 < args.Length && !args[i + 1].StartsWith("--") ? args[++i] : null;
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
