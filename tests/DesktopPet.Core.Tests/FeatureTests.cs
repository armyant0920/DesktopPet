using DesktopPet.Core.Features;

namespace DesktopPet.Core.Tests;

public sealed class OrganizerTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "desktoppet-org", Guid.NewGuid().ToString("N"));
    private string Desktop => Path.Combine(_root, "Desktop");
    private string Target => Path.Combine(Desktop, "桌面收納");

    public OrganizerTests()
    {
        Directory.CreateDirectory(Desktop);
        foreach (var f in new[] { "報告.docx", "照片.JPG", "預算.xlsx", "app.zip", "setup.exe", "Chrome.lnk", "notes.txt", "奇怪.xyz" })
            File.WriteAllText(Path.Combine(Desktop, f), f);
        Directory.CreateDirectory(Path.Combine(Desktop, "專案A"));
        File.WriteAllText(Path.Combine(Desktop, "專案A", "a.txt"), "a");
        var hidden = Path.Combine(Desktop, "desktop.ini");
        File.WriteAllText(hidden, "");
        File.SetAttributes(hidden, FileAttributes.Hidden | FileAttributes.System);
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch { }
    }

    [Fact]
    public void PlanSkipsShortcutsFoldersAndHiddenByDefault()
    {
        var plan = Organizer.PlanFolder(Desktop, new OrganizeOptions { TargetRoot = Target });
        var names = plan.Select(p => p.Name).ToHashSet();
        Assert.DoesNotContain("Chrome.lnk", names);
        Assert.DoesNotContain("專案A", names);
        Assert.DoesNotContain("desktop.ini", names);
        Assert.Equal(7, plan.Count);
        Assert.Equal("圖片", plan.Single(p => p.Name == "照片.JPG").Category);
        Assert.Equal("其他", plan.Single(p => p.Name == "奇怪.xyz").Category);

        var all = Organizer.PlanFolder(Desktop, new OrganizeOptions { TargetRoot = Target, IncludeFolders = true, IncludeShortcuts = true });
        Assert.Equal(9, all.Count);
        Assert.Equal(FileCategories.Folders, all.Single(p => p.Name == "專案A").Category);
    }

    [Fact]
    public void ExecuteThenUndoRestoresEverything()
    {
        // 目的地已經有同名檔案：要自動改名，不能覆蓋
        Directory.CreateDirectory(Path.Combine(Target, "文件"));
        File.WriteAllText(Path.Combine(Target, "文件", "notes.txt"), "old");

        var plan = Organizer.PlanFolder(Desktop, new OrganizeOptions { TargetRoot = Target, IncludeFolders = true });
        var journal = Organizer.Execute(plan, "整理桌面", Target);
        Assert.Empty(journal.Failed);
        Assert.Equal(8, journal.Moves.Count);
        Assert.True(File.Exists(Path.Combine(Target, "文件", "notes (2).txt")));
        Assert.Equal("old", File.ReadAllText(Path.Combine(Target, "文件", "notes.txt")));
        Assert.True(File.Exists(Path.Combine(Target, "資料夾", "專案A", "a.txt")));
        Assert.True(File.Exists(Path.Combine(Desktop, "Chrome.lnk")));

        var journalDir = Path.Combine(_root, "history");
        journal.Save(Path.Combine(journalDir, "1.json"));
        var latest = MoveJournal.Latest(journalDir);
        Assert.NotNull(latest);

        var undo = Organizer.Undo(latest!);
        Assert.Equal(8, undo.Restored);
        Assert.Empty(undo.Failed);
        Assert.Equal("notes.txt", File.ReadAllText(Path.Combine(Desktop, "notes.txt")));
        Assert.True(File.Exists(Path.Combine(Desktop, "專案A", "a.txt")));
        // 原本就在的檔案不受影響；空掉的分類資料夾被清掉
        Assert.True(File.Exists(Path.Combine(Target, "文件", "notes.txt")));
        Assert.False(Directory.Exists(Path.Combine(Target, "圖片")));
        Assert.Null(MoveJournal.Latest(journalDir));
    }

    [Fact]
    public void PlanItemsIgnoresTargetAndAlreadySorted()
    {
        var plan = Organizer.PlanItems(new[] { Path.Combine(Desktop, "照片.JPG"), Target, Path.Combine(Desktop, "不存在.txt") },
            new OrganizeOptions { TargetRoot = Target });
        Assert.Single(plan);
        Organizer.Execute(plan, "drop", Target);
        var again = Organizer.PlanItems(new[] { Path.Combine(Target, "圖片", "照片.JPG") }, new OrganizeOptions { TargetRoot = Target });
        Assert.Empty(again);
    }

    [Fact]
    public void OrganizeFolderInPlaceAndUndoKeepsTheFolder()
    {
        // 住在「專案B」資料夾的寵物：分類資料夾建在同一個資料夾裡
        var folder = Path.Combine(_root, "專案B");
        Directory.CreateDirectory(Path.Combine(folder, "圖片")); // 上次整理留下的分類資料夾
        File.WriteAllText(Path.Combine(folder, "圖片", "舊.png"), "x");
        Directory.CreateDirectory(Path.Combine(folder, "原始碼"));
        foreach (var f in new[] { "a.png", "b.docx", "c.xyz" }) File.WriteAllText(Path.Combine(folder, f), f);

        var o = new OrganizeOptions { TargetRoot = folder, IncludeFolders = true };
        var plan = Organizer.PlanFolder(folder, o);
        var names = plan.Select(p => p.Name).ToHashSet();
        Assert.Equal(new[] { "a.png", "b.docx", "c.xyz", "原始碼" }.ToHashSet(), names);
        Assert.Equal(Path.Combine(folder, "圖片"), plan.Single(p => p.Name == "a.png").TargetFolder);

        var j = Organizer.Execute(plan, "整理「專案B」", folder);
        Assert.Equal(4, j.Moves.Count);
        Assert.True(File.Exists(Path.Combine(folder, "圖片", "a.png")));
        Assert.Empty(Organizer.PlanFolder(folder, new OrganizeOptions { TargetRoot = folder }));

        // 拖給住在這裡的寵物：資料夾裡最上層的檔案也會被分類
        File.WriteAllText(Path.Combine(folder, "d.txt"), "d");
        var drop = Organizer.PlanItems(new[] { Path.Combine(folder, "d.txt"), Path.Combine(folder, "圖片"), folder }, o);
        Assert.Equal("d.txt", Assert.Single(drop).Name);

        var undo = Organizer.Undo(j);
        Assert.Equal(4, undo.Restored);
        Assert.True(Directory.Exists(folder));
        Assert.True(File.Exists(Path.Combine(folder, "a.png")));
        Assert.True(Directory.Exists(Path.Combine(folder, "原始碼")));
        // 原本就有東西的分類資料夾留著，整理時才建的空資料夾清掉
        Assert.True(File.Exists(Path.Combine(folder, "圖片", "舊.png")));
        Assert.False(Directory.Exists(Path.Combine(folder, "文件")));

        // 資料夾整個變空的時候，也不能把使用者的資料夾刪掉
        var empty = Path.Combine(_root, "空的");
        Directory.CreateDirectory(empty);
        File.WriteAllText(Path.Combine(empty, "x.txt"), "x");
        var j2 = Organizer.Execute(Organizer.PlanFolder(empty, new OrganizeOptions { TargetRoot = empty }), "t", empty);
        File.Delete(Path.Combine(empty, "文件", "x.txt")); // 使用者後來把檔案刪了
        Organizer.Undo(j2);
        Assert.True(Directory.Exists(empty));
    }
}

public sealed class FileIndexTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "desktoppet-idx", Guid.NewGuid().ToString("N"));

    public FileIndexTests()
    {
        void F(string rel, int daysAgo = 0)
        {
            var p = Path.Combine(_root, rel);
            Directory.CreateDirectory(Path.GetDirectoryName(p)!);
            File.WriteAllText(p, "x");
            File.SetLastWriteTime(p, DateTime.Now.AddDays(-daysAgo));
        }
        F("docs/年度報告.docx", 30);
        F("docs/報告草稿.docx", 1);
        F("docs/舊/2025 報告.pdf", 400);
        F("src/node_modules/報告.js");
        F("photos/beach.jpg");
        F("photos/Report-final.PDF", 2);
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch { }
    }

    [Fact]
    public void FindsByNameRanksAndSkipsHeavyFolders()
    {
        var idx = new FileIndex();
        Assert.True(idx.Build(new[] { _root, _root }));
        var hits = idx.Search("報告");
        Assert.Equal(3, hits.Count);
        Assert.DoesNotContain(hits, h => h.Path.Contains("node_modules"));
        Assert.Equal("報告草稿.docx", hits[0].Name); // 開頭相符優先
        Assert.Equal("2025 報告.pdf", hits[1].Name); // 單字開頭
    }

    [Fact]
    public void MultipleWordsAndExtensionFilter()
    {
        var idx = new FileIndex();
        idx.Build(new[] { _root });
        Assert.Single(idx.Search("report final"));
        Assert.Equal(2, idx.Search(".pdf").Count);
        Assert.Single(idx.Search("報告 .pdf"));
        Assert.Empty(idx.Search("   "));
        Assert.Contains(idx.Search("photos"), h => h.IsDirectory);
    }

    [Fact]
    public void NestedRootsAreScannedOnce()
    {
        var docs = Path.Combine(_root, "docs");
        var roots = FileIndex.DistinctRoots(new[] { docs, _root, Path.Combine(_root, "不存在"), _root + Path.DirectorySeparatorChar });
        Assert.Equal(new[] { _root }, roots);

        var idx = new FileIndex();
        idx.Build(new[] { docs, _root });
        Assert.Single(idx.Search("年度報告"));
    }
}
