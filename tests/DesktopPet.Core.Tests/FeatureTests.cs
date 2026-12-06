using DesktopPet.Core.Features;

namespace DesktopPet.Core.Tests;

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
