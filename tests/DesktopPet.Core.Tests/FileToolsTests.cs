using System.Text;
using DesktopPet.Core.Features.Files;

namespace DesktopPet.Core.Tests;

/// <summary>整理檔案：重新命名（不撞名、可以復原）與找內容重複的檔案。都在暫存資料夾裡實際建檔測試。</summary>
public sealed class FileToolsTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "dp-filetools-" + Guid.NewGuid().ToString("N")[..8]);

    public FileToolsTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch { }
    }

    private string Make(string rel, string content, DateTime? modified = null)
    {
        var p = Path.Combine(_root, rel);
        Directory.CreateDirectory(Path.GetDirectoryName(p)!);
        File.WriteAllText(p, content);
        if (modified is { } m) File.SetLastWriteTime(p, m);
        return p;
    }

    private string[] Names(string rel = "") => Directory.GetFiles(Path.Combine(_root, rel)).Select(Path.GetFileName).OrderBy(x => x, StringComparer.Ordinal).ToArray()!;

    // ───────── 重新命名 ─────────

    [Fact]
    public void SequenceKeepsExtensionsAndNaturalOrder()
    {
        Make("10.jpg", "a");
        Make("2.JPG", "b");
        Make("1.png", "c");
        var plan = RenamePlan.Build(FolderScan.List(_root, false), new RenameRule { Mode = RenameMode.Sequence, Prefix = "旅行_", LowerExtension = true });
        Assert.Equal(new[] { "旅行_001.png", "旅行_002.jpg", "旅行_003.jpg" }, plan.Select(x => x.NewName));
        Assert.Equal("2.JPG", plan[1].File.Name);
    }

    [Fact]
    public void ChainedNamesAreRenamedSafelyAndCanBeUndone()
    {
        // 新名稱剛好是另一個檔案原本的名字：001 → 002、002 → 003…
        Make("001.txt", "one");
        Make("002.txt", "two");
        Make("003.txt", "three");
        var files = FolderScan.List(_root, false);
        var plan = RenamePlan.Build(files, new RenameRule { Mode = RenameMode.Sequence, Start = 2 });
        Assert.Equal(new[] { "002.txt", "003.txt", "004.txt" }, plan.Select(x => x.NewName));

        var log = new FileOpLog { Root = _root };
        var logs = Path.Combine(_root, "..", Path.GetFileName(_root) + "-logs");
        var result = FileOps.Rename(plan, log, l => l.Save(logs));
        Assert.Equal(3, result.Done);
        Assert.Equal(new[] { "002.txt", "003.txt", "004.txt" }, Names());
        Assert.Equal("one", File.ReadAllText(Path.Combine(_root, "002.txt")));
        Assert.Equal("three", File.ReadAllText(Path.Combine(_root, "004.txt")));

        var saved = FileOpLog.List(logs).Single();
        var undo = FileOps.Undo(saved, l => l.Save(logs));
        Assert.Equal(0, undo.Failed);
        Assert.Equal(new[] { "001.txt", "002.txt", "003.txt" }, Names());
        Assert.Equal("one", File.ReadAllText(Path.Combine(_root, "001.txt")));
        Assert.True(FileOpLog.List(logs).Single().Undone);
        Directory.Delete(logs, true);
    }

    [Fact]
    public void NewNamesNeverCollideWithFilesLeftAloneOrAcrossFolders()
    {
        var t = new DateTime(2024, 5, 1, 10, 0, 0);
        Make("a.jpg", "a", t);
        Make("b.jpg", "b", t);           // 同一秒
        Make("sub/c.jpg", "c", t);       // 另一個資料夾也同一秒
        // 已經有一個叫這個名字、不在這次改名裡的檔案（子資料夾不含時，sub 的不改）
        Make("x/20240501_100000.jpg", "keep");
        var files = FolderScan.List(_root, true).Where(f => !f.Path.Contains($"{Path.DirectorySeparatorChar}x{Path.DirectorySeparatorChar}")).ToList();
        var plan = RenamePlan.Build(files, new RenameRule { Mode = RenameMode.Date });
        var names = plan.Select(x => x.NewName).ToList();
        Assert.Equal(3, names.Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.Contains("20240501_100000.jpg", names);
        Assert.Contains("20240501_100000_2.jpg", names);
        Assert.Contains("20240501_100000_3.jpg", names);

        // 同一個資料夾裡不改名的檔案占住的名字
        Make("20240501_100000.jpg", "other");
        var only = FolderScan.List(_root, false).Where(f => f.Name != "20240501_100000.jpg").ToList();
        var plan2 = RenamePlan.Build(only, new RenameRule { Mode = RenameMode.Date });
        Assert.DoesNotContain(plan2, x => x.NewName == "20240501_100000.jpg");
    }

    [Fact]
    public void RandomNamesAreUniqueAndReproducibleWithSeed()
    {
        for (int i = 0; i < 30; i++) Make($"f{i}.dat", i.ToString());
        var files = FolderScan.List(_root, false);
        var rule = new RenameRule { Mode = RenameMode.Random, RandomLength = 4 };
        var a = RenamePlan.Build(files, rule, random: new Random(7));
        var b = RenamePlan.Build(files, rule, random: new Random(7));
        Assert.Equal(a.Select(x => x.NewName), b.Select(x => x.NewName));
        Assert.Equal(30, a.Select(x => x.NewName).Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.All(a, x => Assert.Matches("^[a-z2-9]{4}\\.dat$", x.NewName));
    }

    [Fact]
    public void NameAndDateUsesPhotoTakenTimeWhenAsked()
    {
        var p = Make("IMG_1.jpg", "x", new DateTime(2020, 1, 1));
        var files = FolderScan.List(_root, false);
        var rule = new RenameRule { Mode = RenameMode.NameAndDate, DateSource = DateSource.Taken, DateFormat = "yyyyMMdd" };
        var plan = RenamePlan.Build(files, rule, taken: _ => new DateTime(2019, 7, 8));
        Assert.Equal("IMG_1_20190708.jpg", plan.Single().NewName);
        // 沒有拍攝時間 = 修改時間
        plan = RenamePlan.Build(files, rule, taken: _ => null);
        Assert.Equal("IMG_1_20200101.jpg", plan.Single().NewName);
    }

    [Fact]
    public void BadRulesAreReported()
    {
        Assert.NotEmpty(new RenameRule { Prefix = "a:b" }.Problems());
        Assert.NotEmpty(new RenameRule { Mode = RenameMode.Date, DateFormat = "HH:mm" }.Problems());
        Assert.Empty(new RenameRule { Mode = RenameMode.Date, DateFormat = "yyyy-MM-dd HH-mm-ss" }.Problems());
        Assert.Empty(new RenameRule().Problems());
    }

    [Fact]
    public void LockedTargetAppearingMidwayDoesNotOverwrite()
    {
        Make("a.txt", "a");
        var plan = RenamePlan.Build(FolderScan.List(_root, false), new RenameRule { Mode = RenameMode.Sequence });
        Make("001.txt", "someone else");  // 算完之後才出現
        var result = FileOps.Rename(plan, new FileOpLog { Root = _root });
        Assert.Equal(0, result.Done);
        Assert.Single(result.Errors);
        Assert.Equal("someone else", File.ReadAllText(Path.Combine(_root, "001.txt")));
        Assert.Equal("a", File.ReadAllText(Path.Combine(_root, "a.txt")));
        Assert.DoesNotContain(Names(), n => n.StartsWith(FolderScan.TempPrefix));
    }

    [Fact]
    public void ScanSkipsDuplicatesFolderAndTempFiles()
    {
        Make("a.txt", "a");
        Make($"{FolderScan.DuplicatesFolder}/b.txt", "b");
        Make(FolderScan.TempPrefix + "x.tmp", "t");
        Make("sub/c.txt", "c");
        Assert.Equal(new[] { "a.txt", "c.txt" }, FolderScan.List(_root, true).Select(f => f.Name));
        Assert.Equal(new[] { "a.txt" }, FolderScan.List(_root, false).Select(f => f.Name));
    }

    [Fact]
    public void SystemFoldersAndWholeDrivesAreRefused()
    {
        var sys = Path.Combine(_root, "Windows");
        var home = Path.Combine(_root, "Users", "kevin");
        Assert.NotNull(FolderScan.Unsafe(Path.GetPathRoot(_root)!, new[] { sys }));
        Assert.NotNull(FolderScan.Unsafe(sys, new[] { sys }));
        Assert.NotNull(FolderScan.Unsafe(Path.Combine(sys, "System32"), new[] { sys + Path.DirectorySeparatorChar }));
        Assert.Null(FolderScan.Unsafe(sys + "Old", new[] { sys }));
        Assert.NotNull(FolderScan.Unsafe(home, new[] { sys }, new[] { home }));
        Assert.Null(FolderScan.Unsafe(Path.Combine(home, "Downloads"), new[] { sys }, new[] { home }));
    }

    [Fact]
    public void NaturalCompareOrdersNumbersByValue()
    {
        var list = new List<string> { "img10", "img2", "img1", "img02b" };
        list.Sort(RenamePlan.NaturalCompare);
        Assert.Equal(new[] { "img1", "img2", "img02b", "img10" }, list);
    }

    // ───────── 重複的檔案 ─────────

    [Fact]
    public void FindsSameContentWithDifferentNames()
    {
        Make("a.txt", "hello", new DateTime(2020, 1, 1));
        Make("sub/copy of a.txt", "hello", new DateTime(2021, 1, 1));
        Make("b.txt", "hellp");                 // 一樣大小、內容不同
        Make("c.txt", "something else");
        Make("empty1.txt", "");
        Make("empty2.txt", "");                 // 空檔案預設不算
        var result = DuplicateFinder.Find(FolderScan.List(_root, true));
        var g = Assert.Single(result.Groups);
        Assert.Equal(new[] { "a.txt", "copy of a.txt" }, g.Files.Select(f => f.Name));
        Assert.Equal(5, g.Wasted);
        Assert.Equal("a.txt", DuplicateFinder.PickKeep(g, KeepRule.Oldest).Name);
        Assert.Equal("copy of a.txt", DuplicateFinder.PickKeep(g, KeepRule.Newest).Name);
    }

    [Fact]
    public void LargeFilesDifferingAfterTheHeadAreNotDuplicates()
    {
        var head = new string('x', DuplicateFinder.HeadBytes + 10);
        Make("big1.bin", head + "AAAA");
        Make("big2.bin", head + "BBBB");
        Make("big3.bin", head + "AAAA");
        var result = DuplicateFinder.Find(FolderScan.List(_root, false));
        var g = Assert.Single(result.Groups);
        Assert.Equal(new[] { "big1.bin", "big3.bin" }, g.Files.Select(f => f.Name));
    }

    [Fact]
    public void MovingDuplicatesKeepsStructureNeverOverwritesAndCanBeUndone()
    {
        Make("a.txt", "same");
        Make("sub/a.txt", "same");
        Make("sub2/a.txt", "same");
        Make($"{FolderScan.DuplicatesFolder}/sub/a.txt", "already here");
        var result = DuplicateFinder.Find(FolderScan.List(_root, true));
        var g = Assert.Single(result.Groups);
        var keep = DuplicateFinder.PickKeep(g, KeepRule.ShortestPath);
        Assert.Equal(Path.Combine(_root, "a.txt"), keep.Path);
        var remove = g.Files.Where(f => f != keep).Select(f => f.Path).ToHashSet();
        Assert.Null(DuplicateFinder.Problem(result.Groups, remove));
        Assert.NotNull(DuplicateFinder.Problem(result.Groups, g.Files.Select(f => f.Path).ToHashSet()));

        var moves = DuplicateFinder.PlanMoves(_root, remove);
        Assert.Contains(moves, m => m.To == Path.Combine(_root, FolderScan.DuplicatesFolder, "sub", "a (2).txt"));
        Assert.Contains(moves, m => m.To == Path.Combine(_root, FolderScan.DuplicatesFolder, "sub2", "a.txt"));

        var log = new FileOpLog { Root = _root };
        Assert.Equal(2, FileOps.Move(moves, log).Done);
        Assert.False(File.Exists(Path.Combine(_root, "sub", "a.txt")));
        Assert.Equal("already here", File.ReadAllText(Path.Combine(_root, FolderScan.DuplicatesFolder, "sub", "a.txt")));

        Assert.Equal(2, FileOps.Undo(log).Done);
        Assert.Equal("same", File.ReadAllText(Path.Combine(_root, "sub", "a.txt")));
        Assert.Equal("same", File.ReadAllText(Path.Combine(_root, "sub2", "a.txt")));
    }

    [Theory]
    [InlineData(1, KeepRule.Oldest)]
    [InlineData(2, KeepRule.Newest)]
    [InlineData(3, KeepRule.ShortestPath)]
    [InlineData(4, KeepRule.Oldest)]
    [InlineData(5, KeepRule.ShortestPath)]
    public void EndToEndOnlyTrueDuplicatesAreMovedAndACopyAlwaysStays(int seed, KeepRule keepRule)
    {
        var rnd = new Random(seed);
        var dirs = new[] { "", "a", "a/b", "c", "同名" };
        var contents = new List<string>();
        var big = new string('z', DuplicateFinder.HeadBytes + 100);
        for (int i = 0; i < 25; i++)
            contents.Add(rnd.Next(4) switch
            {
                0 => "x" + i.ToString("D3"),                    // 同樣大小、不同內容
                1 => big + i.ToString("D3"),                    // 開頭 64 KB 一樣、後面不同
                2 => new string((char)('a' + i % 26), rnd.Next(1, 300)),
                _ => "內容" + i + new string('.', rnd.Next(50)),
            });
        int n = 0;
        foreach (var c in contents)
        {
            int copies = rnd.Next(4) == 0 ? 1 : rnd.Next(1, 5);
            for (int k = 0; k < copies; k++)
            {
                var dir = dirs[rnd.Next(dirs.Length)];
                // 常常用一樣的檔名（不同資料夾裡同名、內容可能不同）
                var name = rnd.Next(3) == 0 ? $"same{rnd.Next(3)}.txt" : $"f{n++}.txt";
                var rel = Path.Combine(dir, name);
                if (File.Exists(Path.Combine(_root, rel))) rel = Path.Combine(dir, $"f{n++}.txt");
                Make(rel, c, new DateTime(2020, 1, 1).AddMinutes(rnd.Next(10000)));
            }
        }
        var files = FolderScan.List(_root, true);
        var bytes = files.ToDictionary(f => f.Path, f => File.ReadAllBytes(f.Path));
        var result = DuplicateFinder.Find(files);

        // 分組：同一組的內容逐位元組一樣；不同組內容不同；沒有被分組的檔案和任何其他檔案都不一樣
        var grouped = result.Groups.SelectMany(g => g.Files).Select(f => f.Path).ToHashSet();
        foreach (var g in result.Groups)
            Assert.All(g.Files, f => Assert.Equal(bytes[g.Files[0].Path], bytes[f.Path]));
        foreach (var f in files.Where(f => !grouped.Contains(f.Path) && f.Size > 0))
            Assert.DoesNotContain(files, o => o.Path != f.Path && bytes[o.Path].AsSpan().SequenceEqual(bytes[f.Path]));
        Assert.Equal(result.Groups.Count, result.Groups.Select(g => Convert.ToBase64String(bytes[g.Files[0].Path])).Distinct().Count());

        // 預設勾選 + 使用者隨機改幾個勾（每組至少留一個）
        var remove = new HashSet<string>();
        foreach (var g in result.Groups)
        {
            var keep = DuplicateFinder.PickKeep(g, keepRule);
            foreach (var f in g.Files) if (f != keep) remove.Add(f.Path);
            if (g.Files.Count > 2 && rnd.Next(2) == 0) remove.Remove(g.Files[rnd.Next(g.Files.Count)].Path);
        }
        Assert.Null(DuplicateFinder.Problem(result.Groups, remove));
        var moves = DuplicateFinder.PlanMoves(_root, remove);
        var log = new FileOpLog { Root = _root };
        var r = FileOps.Move(moves, log);
        Assert.Equal(0, r.Failed);
        Assert.Equal(remove.Count, r.Done);

        // 移走的 = 勾的；每個移走的，原處都還有一份內容一樣的；移到的檔案內容沒變
        var left = FolderScan.List(_root, true).Select(f => f.Path).ToHashSet();
        foreach (var (from, to) in moves)
        {
            Assert.False(File.Exists(from));
            Assert.Equal(bytes[from], File.ReadAllBytes(to));
            Assert.Contains(left, p => bytes[p].AsSpan().SequenceEqual(bytes[from]));
        }
        Assert.Equal(files.Count - remove.Count, left.Count);
        Assert.All(left, p => Assert.DoesNotContain(p, remove));

        // 再找一次：剩下的可能還有重複（使用者取消勾選的），但都是真的重複
        var again = DuplicateFinder.Find(FolderScan.List(_root, true));
        foreach (var g in again.Groups) Assert.All(g.Files, f => Assert.Equal(bytes[g.Files[0].Path], bytes[f.Path]));

        // 復原：全部回到原處、內容不變
        Assert.Equal(remove.Count, FileOps.Undo(log).Done);
        foreach (var f in files) Assert.Equal(bytes[f.Path], File.ReadAllBytes(f.Path));
    }

    [Fact]
    public void CsvEscapesAndBlocksFormulas()
    {
        var g = new DuplicateGroup("AB", 3, new[]
        {
            new FileEntry(@"C:\x\=cmd,1.txt", 3, new DateTime(2024, 1, 2), DateTime.MinValue),
            new FileEntry(@"C:\x\b.txt", 3, new DateTime(2024, 1, 2), DateTime.MinValue),
        });
        var csv = DuplicateFinder.Csv(new[] { g }, p => p.EndsWith("b.txt"));
        Assert.Contains("\"C:\\x\\=cmd,1.txt\"", csv);
        Assert.Contains("保留", csv);
        Assert.Contains("移走", csv);
        var g2 = g with { Files = new[] { new FileEntry("=1+1", 3, DateTime.Now, DateTime.Now) } };
        Assert.Contains(",'=1+1,", DuplicateFinder.Csv(new[] { g2 }));
    }

    // ───────── EXIF、預覽 ─────────

    [Fact]
    public void ReadsExifDateTimeOriginal()
    {
        var jpeg = MakeJpegWithExif("2019:07:08 09:10:11", littleEndian: true);
        Assert.Equal(new DateTime(2019, 7, 8, 9, 10, 11), ExifDate.Parse(jpeg));
        jpeg = MakeJpegWithExif("2001:02:03 04:05:06", littleEndian: false);
        Assert.Equal(new DateTime(2001, 2, 3, 4, 5, 6), ExifDate.Parse(jpeg));
        Assert.Null(ExifDate.Parse(new byte[] { 0xFF, 0xD8, 0xFF, 0xD9 }));
        Assert.Null(ExifDate.Parse(Encoding.ASCII.GetBytes("not a jpeg")));
        // 壞掉的 EXIF 不丟例外
        var broken = (byte[])jpeg.Clone();
        for (int i = 20; i < broken.Length - 2; i++) broken[i] = 0xEE;
        ExifDate.Parse(broken);
    }

    [Fact]
    public void TextPreviewDetectsEncodingAndBinary()
    {
        Assert.Equal("你好", FilePreview.Decode(Encoding.UTF8.GetBytes("你好"), Encoding.Latin1));
        Assert.Equal("hi", FilePreview.Decode(new byte[] { 0xFF, 0xFE, (byte)'h', 0, (byte)'i', 0 }, Encoding.Latin1));
        Assert.Null(FilePreview.Decode(new byte[] { 1, 0, 2 }, Encoding.Latin1));
        var many = string.Join("\n", Enumerable.Range(1, 100));
        Assert.EndsWith("…", FilePreview.Decode(Encoding.UTF8.GetBytes(many), Encoding.Latin1, maxLines: 5));
        Assert.Equal(PreviewKind.Image, FilePreview.KindOf("a.JPG", 100));
        Assert.Equal(PreviewKind.Shell, FilePreview.KindOf("a.jpg", FilePreview.MaxImageBytes + 1));
        Assert.Equal(PreviewKind.Text, FilePreview.KindOf("a.md", 100));
        Assert.Equal(PreviewKind.Shell, FilePreview.KindOf("a.mp4", 100));
    }

    /// <summary>最小的 JPEG：SOI、APP1（EXIF：IFD0 → Exif IFD → DateTimeOriginal）、EOI。</summary>
    private static byte[] MakeJpegWithExif(string date, bool littleEndian)
    {
        var t = new List<byte>();
        void U16(int v) { if (littleEndian) { t.Add((byte)v); t.Add((byte)(v >> 8)); } else { t.Add((byte)(v >> 8)); t.Add((byte)v); } }
        void U32(int v) { if (littleEndian) { U16(v & 0xFFFF); U16(v >> 16); } else { U16(v >> 16); U16(v & 0xFFFF); } }
        t.AddRange(littleEndian ? "II"u8.ToArray() : "MM"u8.ToArray());
        U16(42);
        U32(8);
        // IFD0 @8：一個項目（ExifIFD 指標）
        U16(1);
        U16(0x8769); U16(4); U32(1); U32(26);
        U32(0);
        // Exif IFD @26：一個項目（DateTimeOriginal，20 位元組 ASCII，放在 @44）
        U16(1);
        U16(0x9003); U16(2); U32(20); U32(44);
        U32(0);
        t.AddRange(Encoding.ASCII.GetBytes(date));
        t.Add(0);
        var app1 = new List<byte>();
        app1.AddRange("Exif\0\0"u8.ToArray());
        app1.AddRange(t);
        int len = app1.Count + 2;
        var jpeg = new List<byte> { 0xFF, 0xD8, 0xFF, 0xE1, (byte)(len >> 8), (byte)len };
        jpeg.AddRange(app1);
        jpeg.AddRange(new byte[] { 0xFF, 0xD9 });
        return jpeg.ToArray();
    }
}
