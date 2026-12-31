using System.Globalization;
using System.Text;

namespace DesktopPet.Core.Features.Files;

public enum RenameMode
{
    /// <summary>全隨機：<c>k3f9x2qa.jpg</c>。</summary>
    Random,
    /// <summary>前綴＋序號：<c>旅行_0001.jpg</c>。</summary>
    Sequence,
    /// <summary>前綴＋日期：<c>20241231_235959.jpg</c>（同一秒的加 _2、_3）。</summary>
    Date,
    /// <summary>原檔名＋序號：<c>IMG_1234_0001.jpg</c>。</summary>
    NameAndNumber,
    /// <summary>原檔名＋日期：<c>IMG_1234_20241231.jpg</c>。</summary>
    NameAndDate,
}

public enum RenameSort { Name, Modified, Created, Size }

public enum DateSource
{
    Modified,
    Created,
    /// <summary>照片的拍攝時間（EXIF），沒有就用修改時間。</summary>
    Taken,
}

/// <summary>重新命名的規則（整理檔案視窗左邊的選項）。</summary>
public sealed record RenameRule
{
    public RenameMode Mode { get; init; } = RenameMode.Sequence;
    /// <summary>新名稱的開頭（序號、日期、隨機用）。</summary>
    public string Prefix { get; init; } = "";
    /// <summary>序號幾位數；0 = 自動（至少 3 位、夠放最大的號碼）。</summary>
    public int Digits { get; init; }
    public int Start { get; init; } = 1;
    /// <summary>序號照什麼排。</summary>
    public RenameSort Sort { get; init; } = RenameSort.Name;
    public bool Descending { get; init; }
    public DateSource DateSource { get; init; } = DateSource.Modified;
    public string DateFormat { get; init; } = "yyyyMMdd_HHmmss";
    public int RandomLength { get; init; } = 8;
    /// <summary>副檔名改成小寫（<c>.JPG</c> → <c>.jpg</c>）。</summary>
    public bool LowerExtension { get; init; }

    public bool UsesDate => Mode is RenameMode.Date or RenameMode.NameAndDate;
    public bool UsesNumber => Mode is RenameMode.Sequence or RenameMode.NameAndNumber;

    /// <summary>規則本身的問題（有問題就不能執行）。</summary>
    public List<string> Problems()
    {
        var list = new List<string>();
        if (Prefix.IndexOfAny(RenamePlan.Invalid) >= 0) list.Add("開頭不能有 \\ / : * ? \" < > | 這些符號");
        if (Prefix.Length > 100) list.Add("開頭太長");
        if (UsesNumber && Digits is < 0 or > 9) list.Add("序號位數要在 1～9 之間（0 = 自動）");
        if (UsesNumber && Start is < 0 or > 999_999_999) list.Add("起始號碼要在 0～999999999 之間");
        if (Mode == RenameMode.Random && RandomLength is < 4 or > 32) list.Add("隨機名稱長度要在 4～32 之間");
        if (UsesDate)
        {
            string sample;
            try { sample = new DateTime(2024, 12, 31, 23, 59, 58).ToString(DateFormat, CultureInfo.InvariantCulture); }
            catch (FormatException) { sample = ""; list.Add("日期格式看不懂"); }
            if (string.IsNullOrWhiteSpace(DateFormat)) list.Add("日期格式是空的");
            else if (sample.IndexOfAny(RenamePlan.Invalid) >= 0) list.Add("日期格式不能產生 : / \\ 這些符號（時間用 HHmmss 或 HH-mm-ss）");
        }
        return list;
    }
}

/// <summary>計畫裡的一個檔案：原本的路徑 → 新名稱。</summary>
public sealed record RenameItem(FileEntry File, string NewName, string? Problem)
{
    public string Source => File.Path;
    public string Target => Path.Combine(File.Directory, NewName);
    /// <summary>新名稱和原本一樣（不用動）。</summary>
    public bool Unchanged => string.Equals(File.Name, NewName, StringComparison.Ordinal);
    /// <summary>真的要改名的（沒有問題、名稱有變）。</summary>
    public bool WillRename => Problem == null && !Unchanged;
}

/// <summary>
/// 依規則算出每個檔案的新名稱（純計算，不動檔案）：
/// <list type="bullet">
/// <item>副檔名一律保留</item>
/// <item>新名稱在<b>所有</b>子資料夾之間都不重複，之後把檔案搬到同一個地方也不會撞名</item>
/// <item>也不會和資料夾裡沒有要改名的東西撞名；撞到時加 <c>_2</c>、<c>_3</c>（隨機的重抽）</item>
/// <item>新名稱可以是另一個要改名的檔案原本的名字（執行時先全部改成暫時名稱）</item>
/// </list>
/// </summary>
public static class RenamePlan
{
    internal static readonly char[] Invalid = { '\\', '/', ':', '*', '?', '"', '<', '>', '|', '\0', '\r', '\n', '\t' };
    private const string RandomChars = "abcdefghijkmnpqrstuvwxyz23456789"; // 沒有容易看錯的 l 1 o 0
    /// <summary>Windows 傳統的路徑長度上限（很多程式還是只認這個）。</summary>
    public const int MaxPath = 259;

    /// <param name="files">要改名的檔案（順序不重要，序號照 <see cref="RenameRule.Sort"/>）。</param>
    /// <param name="namesInDir">資料夾裡現在有的所有名稱（檔案和資料夾）；null = 讀磁碟。</param>
    /// <param name="taken">照片的拍攝時間；null = 讀 EXIF。</param>
    public static List<RenameItem> Build(IReadOnlyList<FileEntry> files, RenameRule rule,
        Func<string, IEnumerable<string>>? namesInDir = null, Func<FileEntry, DateTime?>? taken = null, Random? random = null)
    {
        namesInDir ??= ListNames;
        taken ??= f => ExifDate.Read(f.Path);
        random ??= System.Random.Shared;
        var order = Sorted(files, rule);

        // 每個資料夾裡「不會被改名」的名稱 = 現有的名稱 − 要改名的檔案
        var renaming = new HashSet<string>(files.Select(f => f.Path), StringComparer.OrdinalIgnoreCase);
        var blocked = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
        HashSet<string> Blocked(string dir)
        {
            if (blocked.TryGetValue(dir, out var set)) return set;
            set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var name in namesInDir(dir))
                if (!renaming.Contains(Path.Combine(dir, name))) set.Add(name);
            return blocked[dir] = set;
        }

        int digits = rule.Digits > 0 ? rule.Digits : Math.Max(3, (rule.Start + Math.Max(files.Count, 1) - 1).ToString(CultureInfo.InvariantCulture).Length);
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase); // 所有新名稱（跨資料夾）
        var result = new List<RenameItem>(order.Count);
        for (int i = 0; i < order.Count; i++)
        {
            var f = order[i];
            var ext = Path.GetExtension(f.Name);
            if (rule.LowerExtension) ext = ext.ToLowerInvariant();
            var stem = Path.GetFileNameWithoutExtension(f.Name);
            string number = (rule.Start + i).ToString(CultureInfo.InvariantCulture).PadLeft(digits, '0');
            string Date() => DateOf(f, rule.DateSource, taken).ToString(rule.DateFormat, CultureInfo.InvariantCulture);
            string baseName = rule.Mode switch
            {
                RenameMode.Sequence => rule.Prefix + number,
                RenameMode.Date => rule.Prefix + Date(),
                RenameMode.NameAndNumber => stem + "_" + number,
                RenameMode.NameAndDate => stem + "_" + Date(),
                _ => rule.Prefix + RandomName(random, rule.RandomLength),
            };
            var dirBlocked = Blocked(f.Directory);
            bool Free(string name) => !used.Contains(name) && !dirBlocked.Contains(name);
            string name = baseName + ext;
            for (int n = 2; !Free(name); n++)
                name = rule.Mode == RenameMode.Random
                    ? rule.Prefix + RandomName(random, rule.RandomLength) + ext
                    : $"{baseName}_{n}{ext}";
            string? problem = Path.Combine(f.Directory, name).Length > MaxPath ? "新的路徑太長" : null;
            if (problem != null) name = f.Name;
            used.Add(name);
            result.Add(new RenameItem(f, name, problem));
        }

        // 有問題不改名的檔案留在原地，別的檔案的新名稱不能是它（少見；一直檢查到沒有新的衝突）
        for (bool changed = true; changed;)
        {
            changed = false;
            var stay = new HashSet<string>(result.Where(x => !x.WillRename).Select(x => x.Source), StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < result.Count; i++)
            {
                var x = result[i];
                if (x.WillRename && stay.Contains(x.Target))
                {
                    result[i] = x with { NewName = x.File.Name, Problem = "會和沒有改名的檔案撞名" };
                    changed = true;
                }
            }
        }
        return result;
    }

    /// <summary>序號的順序（同樣的再照路徑，結果固定）。</summary>
    public static List<FileEntry> Sorted(IEnumerable<FileEntry> files, RenameRule rule)
    {
        IComparer<FileEntry> cmp = rule.Sort switch
        {
            RenameSort.Modified => Comparer<FileEntry>.Create((a, b) => a.Modified.CompareTo(b.Modified)),
            RenameSort.Created => Comparer<FileEntry>.Create((a, b) => a.Created.CompareTo(b.Created)),
            RenameSort.Size => Comparer<FileEntry>.Create((a, b) => a.Size.CompareTo(b.Size)),
            _ => Comparer<FileEntry>.Create((a, b) => NaturalCompare(a.Name, b.Name)),
        };
        var list = files.ToList();
        list.Sort((a, b) =>
        {
            int c = cmp.Compare(a, b);
            if (rule.Descending) c = -c;
            return c != 0 ? c : NaturalCompare(a.Path, b.Path);
        });
        return list;
    }

    private static DateTime DateOf(FileEntry f, DateSource source, Func<FileEntry, DateTime?> taken) => source switch
    {
        DateSource.Created => f.Created,
        DateSource.Taken => taken(f) ?? f.Modified,
        _ => f.Modified,
    };

    private static string RandomName(Random random, int length)
    {
        var sb = new StringBuilder(length);
        for (int i = 0; i < length; i++) sb.Append(RandomChars[random.Next(RandomChars.Length)]);
        return sb.ToString();
    }

    private static IEnumerable<string> ListNames(string dir)
    {
        try { return Directory.EnumerateFileSystemEntries(dir).Select(p => Path.GetFileName(p)).ToList(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return Array.Empty<string>(); }
    }

    /// <summary>和檔案總管一樣，數字照大小排（「2」在「10」前面）。</summary>
    public static int NaturalCompare(string a, string b)
    {
        int i = 0, j = 0;
        while (i < a.Length && j < b.Length)
        {
            if (char.IsAsciiDigit(a[i]) && char.IsAsciiDigit(b[j]))
            {
                int si = i, sj = j;
                while (i < a.Length && char.IsAsciiDigit(a[i])) i++;
                while (j < b.Length && char.IsAsciiDigit(b[j])) j++;
                var na = a.AsSpan(si, i - si).TrimStart('0');
                var nb = b.AsSpan(sj, j - sj).TrimStart('0');
                if (na.Length != nb.Length) return na.Length.CompareTo(nb.Length);
                int c = na.CompareTo(nb, StringComparison.Ordinal);
                if (c != 0) return c;
                continue;
            }
            int d = string.Compare(a, i, b, j, 1, StringComparison.CurrentCultureIgnoreCase);
            if (d != 0) return d;
            i++;
            j++;
        }
        return (a.Length - i).CompareTo(b.Length - j);
    }
}
