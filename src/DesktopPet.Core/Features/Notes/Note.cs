using System.Text.Json;
using System.Text.Json.Serialization;
using DesktopPet.Core.Features.Flows;

namespace DesktopPet.Core.Features.Notes;

/// <summary>提醒怎麼重複。</summary>
public enum NoteRepeat
{
    /// <summary>不重複：時間到叫一次。</summary>
    None,
    /// <summary>每天。</summary>
    Daily,
    /// <summary>平日（星期一到星期五）。</summary>
    Weekdays,
    /// <summary>每週同一天。</summary>
    Weekly,
    /// <summary>每月同一天（沒有那一天的月份用最後一天）。</summary>
    Monthly,
}

/// <summary>
/// 一張便利貼：一段文字，可以加上提醒時間（可以重複），可以貼到桌面上。
/// 存在 %APPDATA%\DesktopPet\notes.json（<see cref="NoteStore"/>）；什麼時候叫你在 <see cref="NoteSchedule"/>。
/// </summary>
public sealed class Note
{
    public string Id { get; set; } = NewId();
    public string Text { get; set; } = "";
    public DateTime Created { get; set; }
    public DateTime Updated { get; set; }

    /// <summary>完成了（只有不重複的便利貼會完成；重複的一直留著，到了就叫）。</summary>
    public bool Done { get; set; }
    public DateTime? DoneAt { get; set; }

    /// <summary>提醒時間（null = 沒有提醒，只是記下來）。重複的便利貼 = 下一次的時間。</summary>
    public DateTime? Due { get; set; }
    public NoteRepeat Repeat { get; set; }
    /// <summary>不重複的便利貼：這個時間已經叫過了（改了時間會重新算）。</summary>
    public bool Fired { get; set; }
    /// <summary>「等一下再提醒」：到這個時間再叫一次（null = 沒有）。</summary>
    public DateTime? Snooze { get; set; }

    /// <summary>由哪一種寵物叫你（品種 id；null = 有空的寵物）。</summary>
    public string? Pet { get; set; }
    /// <summary>貼在桌面上的位置、大小（null = 沒有貼到桌面，只在控制面板裡）。</summary>
    public NoteSticky? Sticky { get; set; }
    /// <summary>便利貼的顏色（<see cref="NoteColors"/> 的名字）。</summary>
    public string? Color { get; set; }

    public static string NewId() => Guid.NewGuid().ToString("N")[..12];

    /// <summary>第一行（太長的截掉），給標題、清單用。</summary>
    public string FirstLine(int max = 60)
    {
        var line = Text.Replace("\r", "").Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.Length > 0) ?? "";
        return line.Length > max ? line[..max] + "…" : line;
    }
}

/// <summary>貼在桌面上的便利貼（螢幕座標，實際像素）。</summary>
public sealed class NoteSticky
{
    public int X { get; set; }
    public int Y { get; set; }
    public int Width { get; set; }
    public int Height { get; set; }
    /// <summary>放在所有視窗前面（不然和寵物一樣待在桌面這一層，你在用的視窗都在它前面）。</summary>
    public bool OnTop { get; set; }
}

/// <summary>便利貼的顏色（名字 → 底色、文字顏色）。</summary>
public static class NoteColors
{
    public static readonly IReadOnlyList<(string Name, string Label, string Back, string Ink)> All = new[]
    {
        ("yellow", "黃", "#FFF3A8", "#3D3510"),
        ("pink", "粉紅", "#FFD3E0", "#45202C"),
        ("green", "綠", "#CDEFC4", "#1F3A1A"),
        ("blue", "藍", "#CFE4FF", "#16304D"),
        ("purple", "紫", "#E3D6FF", "#2E2147"),
    };

    public static (string Name, string Label, string Back, string Ink) Of(string? name)
        => All.FirstOrDefault(c => c.Name == name) is { Name: not null } c ? c : All[0];
}

/// <summary>讀寫 notes.json。</summary>
public static class NoteStore
{
    private sealed class NoteFile
    {
        public int Version { get; set; } = 1;
        public List<Note> Notes { get; set; } = new();
    }

    /// <summary>便利貼最多幾個字（很長的內容請用檔案）。</summary>
    public const int MaxText = 4000;

    /// <summary>讀檔；檔案不存在 = 空的。格式錯誤會丟出例外（呼叫的人要先備份，不要蓋掉）。</summary>
    public static List<Note> Load(string path) => File.Exists(path) ? Parse(File.ReadAllText(path)) : new();

    public static List<Note> Parse(string json)
    {
        var file = JsonSerializer.Deserialize<NoteFile>(json, FlowStore.Json) ?? new NoteFile();
        var seen = new HashSet<string>();
        var list = new List<Note>();
        foreach (var n in file.Notes)
        {
            if (n == null) continue;
            if (string.IsNullOrWhiteSpace(n.Id) || !seen.Add(n.Id)) n.Id = Note.NewId();
            n.Text ??= "";
            if (n.Text.Length > MaxText) n.Text = n.Text[..MaxText];
            if (!Enum.IsDefined(n.Repeat)) n.Repeat = NoteRepeat.None;
            if (n.Due == null) n.Repeat = NoteRepeat.None;
            if (n.Sticky is { } s)
            {
                s.Width = Math.Clamp(s.Width, 120, 1200);
                s.Height = Math.Clamp(s.Height, 80, 1200);
            }
            list.Add(n);
        }
        return list;
    }

    public static string Serialize(IEnumerable<Note> notes)
        => JsonSerializer.Serialize(new NoteFile { Notes = notes.ToList() }, FlowStore.Json);

    public static void Save(string path, IEnumerable<Note> notes) => FlowStore.WriteAtomic(path, Serialize(notes));
}
