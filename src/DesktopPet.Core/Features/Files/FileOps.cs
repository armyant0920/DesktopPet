using System.Text.Json;
using System.Text.Json.Serialization;

namespace DesktopPet.Core.Features.Files;

/// <summary>紀錄裡的一個檔案：從哪裡到哪裡。</summary>
public sealed class FileOpEntry
{
    public string From { get; set; } = "";
    public string To { get; set; } = "";
    /// <summary>改名的第一段改成的暫時名稱（第二段完成後清掉；當掉時復原靠它找回來）。</summary>
    public string? Temp { get; set; }
    public bool Done { get; set; }
    public string? Error { get; set; }
}

/// <summary>
/// 整理檔案的紀錄：每次改名、移走重複檔案都寫一份（<c>%LOCALAPPDATA%\DesktopPet\file-logs\</c>），
/// 可以從整理檔案視窗挑一份復原。
/// </summary>
public sealed class FileOpLog
{
    public const string RenameKind = "rename", MoveKind = "move";

    public string Kind { get; set; } = RenameKind;
    public string Root { get; set; } = "";
    public DateTime Time { get; set; } = DateTime.Now;
    public List<FileOpEntry> Entries { get; set; } = new();
    public bool Undone { get; set; }
    public DateTime? UndoneAt { get; set; }

    /// <summary>存在哪裡（讀出來或存過之後才有）。</summary>
    [JsonIgnore] public string? FilePath { get; set; }

    public int DoneCount => Entries.Count(e => e.Done);

    /// <summary>給人看的一行。</summary>
    public string Describe()
    {
        var what = Kind == MoveKind ? "移走重複的檔案" : "重新命名";
        var folder = Path.GetFileName(Root.TrimEnd('\\', '/'));
        if (folder.Length == 0) folder = Root;
        return $"{Time:yyyy/MM/dd HH:mm}　{what} {DoneCount} 個（{folder}）{(Undone ? "　已復原" : "")}";
    }

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    public void Save(string dir)
    {
        Directory.CreateDirectory(dir);
        FilePath ??= Path.Combine(dir, $"{Time:yyyyMMdd-HHmmss}-{Kind}-{Guid.NewGuid().ToString("N")[..6]}.json");
        var tmp = FilePath + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(this, Json));
        File.Move(tmp, FilePath, overwrite: true);
    }

    public static FileOpLog? Load(string path)
    {
        try
        {
            var log = JsonSerializer.Deserialize<FileOpLog>(File.ReadAllText(path));
            if (log != null) log.FilePath = path;
            return log;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { return null; }
    }

    /// <summary>資料夾裡的紀錄，新的在前面。</summary>
    public static List<FileOpLog> List(string dir, int max = 50)
    {
        if (!Directory.Exists(dir)) return new();
        return Directory.EnumerateFiles(dir, "*.json")
            .OrderByDescending(p => Path.GetFileName(p), StringComparer.Ordinal)
            .Take(max)
            .Select(Load)
            .Where(l => l != null)
            .Select(l => l!)
            .ToList();
    }
}

/// <summary>做完之後的結果。</summary>
public sealed record FileOpResult(int Done, IReadOnlyList<(string Path, string Error)> Errors)
{
    public int Failed => Errors.Count;
}

/// <summary>
/// 真的動檔案的地方：改名、移走、復原。<b>絕不刪除也不覆蓋</b>：目標已經有東西時那一個不做、記下原因。
/// 每一步都寫進 <see cref="FileOpLog"/>（<paramref name="save"/> 在中途也會呼叫，當掉時紀錄還在）。
/// </summary>
public static class FileOps
{
    /// <summary>照計畫改名：先全部改成暫時名稱，再改成新名稱（避免 A→B、B→C 這種連鎖撞名）。</summary>
    public static FileOpResult Rename(IReadOnlyList<RenameItem> plan, FileOpLog log, Action<FileOpLog>? save = null, CancellationToken cancel = default)
    {
        log.Kind = FileOpLog.RenameKind;
        var errors = new List<(string, string)>();
        var entries = new List<FileOpEntry>();
        foreach (var item in plan.Where(x => x.WillRename))
        {
            var e = new FileOpEntry { From = item.Source, To = item.Target };
            log.Entries.Add(e);
            entries.Add(e);
        }
        save?.Invoke(log);

        // 第一段：改成暫時名稱
        foreach (var e in entries)
        {
            if (cancel.IsCancellationRequested) { e.Error = "取消了"; continue; }
            var temp = Path.Combine(Path.GetDirectoryName(e.From)!, FolderScan.TempPrefix + Guid.NewGuid().ToString("N")[..12] + ".tmp");
            try
            {
                File.Move(e.From, temp, overwrite: false);
                e.Temp = temp;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                e.Error = Reason(ex);
                errors.Add((e.From, e.Error));
            }
        }
        save?.Invoke(log);

        // 第二段：暫時名稱 → 新名稱（新名稱被別的東西占走了就改回原本的名字）
        int done = 0;
        foreach (var e in entries.Where(x => x.Temp != null))
        {
            try
            {
                if (File.Exists(e.To) || Directory.Exists(e.To)) throw new IOException("新名稱已經有別的東西了");
                File.Move(e.Temp!, e.To, overwrite: false);
                e.Temp = null;
                e.Done = true;
                done++;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                e.Error = Reason(ex);
                errors.Add((e.From, e.Error));
                try
                {
                    File.Move(e.Temp!, e.From, overwrite: false);
                    e.Temp = null;
                }
                catch (Exception ex2) when (ex2 is IOException or UnauthorizedAccessException)
                {
                    e.Error += $"；也改不回原本的名字，暫時叫 {Path.GetFileName(e.Temp)}（按復原可以再試）";
                }
            }
        }
        save?.Invoke(log);
        return new FileOpResult(done, errors);
    }

    /// <summary>把檔案移到別的地方（需要時建立資料夾）。</summary>
    public static FileOpResult Move(IReadOnlyList<(string From, string To)> moves, FileOpLog log, Action<FileOpLog>? save = null, CancellationToken cancel = default)
    {
        log.Kind = FileOpLog.MoveKind;
        var entries = moves.Select(m => new FileOpEntry { From = m.From, To = m.To }).ToList();
        log.Entries.AddRange(entries);
        save?.Invoke(log);
        var errors = new List<(string, string)>();
        int done = 0;
        foreach (var e in entries)
        {
            if (cancel.IsCancellationRequested) { e.Error = "取消了"; continue; }
            try
            {
                if (File.Exists(e.To) || Directory.Exists(e.To)) throw new IOException("目的地已經有同名的東西了");
                Directory.CreateDirectory(Path.GetDirectoryName(e.To)!);
                File.Move(e.From, e.To, overwrite: false);
                e.Done = true;
                done++;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                e.Error = Reason(ex);
                errors.Add((e.From, e.Error));
            }
        }
        save?.Invoke(log);
        return new FileOpResult(done, errors);
    }

    /// <summary>
    /// 復原一份紀錄：把每個檔案搬回原本的地方。和改名一樣分兩段（先改成暫時名稱，再搬回去），
    /// 所以 001→002、002→003 這種連鎖的也能復原。原本的地方又有東西了、檔案已經不在新的地方，那一個就不動。
    /// 改名到一半（只剩暫時名稱）的也找回來。
    /// </summary>
    public static FileOpResult Undo(FileOpLog log, Action<FileOpLog>? save = null)
    {
        var errors = new List<(string, string)>();
        // 第一段：新的位置 → 暫時名稱
        foreach (var e in log.Entries.Where(x => x.Done))
        {
            var temp = Path.Combine(Path.GetDirectoryName(e.To)!, FolderScan.TempPrefix + Guid.NewGuid().ToString("N")[..12] + ".tmp");
            try
            {
                if (!File.Exists(e.To)) throw new IOException($"找不到 {Path.GetFileName(e.To)}（可能被搬走或改名了）");
                File.Move(e.To, temp, overwrite: false);
                e.Temp = temp;
                e.Done = false;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                errors.Add((e.From, Reason(ex)));
            }
        }
        save?.Invoke(log);

        // 第二段：暫時名稱 → 原本的位置（不行就放回新的位置）
        int done = 0;
        for (int i = log.Entries.Count - 1; i >= 0; i--)
        {
            var e = log.Entries[i];
            if (e.Temp == null) continue;
            try
            {
                if (!File.Exists(e.Temp)) throw new IOException($"找不到暫時的 {Path.GetFileName(e.Temp)}");
                if (File.Exists(e.From) || Directory.Exists(e.From)) throw new IOException("原本的位置已經有同名的東西了");
                Directory.CreateDirectory(Path.GetDirectoryName(e.From)!);
                File.Move(e.Temp, e.From, overwrite: false);
                e.Temp = null;
                done++;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                errors.Add((e.From, Reason(ex)));
                try
                {
                    if (File.Exists(e.Temp) && !File.Exists(e.To))
                    {
                        File.Move(e.Temp, e.To, overwrite: false);
                        e.Temp = null;
                        e.Done = true;
                    }
                }
                catch (Exception ex2) when (ex2 is IOException or UnauthorizedAccessException) { }
            }
        }
        log.Undone = log.Entries.All(x => !x.Done && x.Temp == null);
        log.UndoneAt = DateTime.Now;
        save?.Invoke(log);
        return new FileOpResult(done, errors);
    }

    private static string Reason(Exception ex) => ex switch
    {
        UnauthorizedAccessException => "沒有權限（可能是唯讀或系統檔案）",
        FileNotFoundException or DirectoryNotFoundException => "找不到這個檔案了",
        IOException when ex.HResult is unchecked((int)0x80070020) or unchecked((int)0x80070021) => "檔案正在被別的程式使用",
        _ => ex.Message,
    };
}
