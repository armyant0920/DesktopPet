using System.Text.Json.Nodes;
using DesktopPet.Core.Definitions;
using DesktopPet.Core.Editing;
using DesktopPet.Core.Graphics;

namespace DesktopPet.Core.Tests;

public sealed class DecorationTests : IDisposable
{
    private readonly string _userPets = Path.Combine(Path.GetTempPath(), "desktoppet-deco", Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try { Directory.Delete(_userPets, true); } catch { }
    }

    private PetLibrary Lib() => PetLibrary.Load(TestUtil.RepoPets, _userPets);

    /// <summary>以某個品種為基礎的新寵物（和工作室「以這隻為基礎做新寵物」一樣）。</summary>
    private PetDraft Child(PetLibrary lib, string baseId)
        => PetDraft.CreateFrom(lib, baseId, "mix_" + baseId, _userPets, "測試");

    private static Decoration Get(IReadOnlyList<Decoration> catalog, string id) => catalog.Single(d => d.Id == id);

    private static List<string> Warnings(PetDraft d) => d.Diagnostics.Select(x => x.ToString()).ToList();

    [Fact]
    public void CatalogListsEveryBreedsDecorationsOnce()
    {
        var catalog = Decorations.Catalog(Lib());
        var ids = catalog.Select(d => d.Id).ToList();
        Assert.Equal(ids.Count, ids.Distinct().Count());
        foreach (var id in new[]
                 {
                     "magma.pattern", "frost.pattern", "cosmo.pattern", "bobo.inner", "cosmo.inner",
                     "spark.acc.bolt", "sprout.acc.sprout", "frost.acc.crystal", "mochi.acc.sakura", "cosmo.acc.orbiter",
                     "magma.ambient.ember", "frost.ambient.snow", "wisp.ambient.ecto", "spark.ambient.zap",
                 })
            Assert.Contains(id, ids);
        Assert.Equal("閃電（霹霹）", Get(catalog, "spark.acc.bolt").Title);
        Assert.Equal("火星（熔熔）", Get(catalog, "magma.ambient.ember").Title);
        Assert.Equal("熔熔的花紋", Get(catalog, "magma.pattern").Title);
        Assert.Equal("氣泡", Get(catalog, "bobo.inner").Label);
    }

    [Fact]
    public void CatalogSkipsCopiesInUserPets()
    {
        var lib = Lib();
        var d = Child(lib, "bobo");
        Get(Decorations.Catalog(lib), "spark.acc.bolt").Add(d);
        d.Save();
        var catalog = Decorations.Catalog(Lib());
        // 使用者的寵物身上的閃電和霹霹的一樣：只列一次（列在霹霹下面）
        Assert.Single(catalog, x => x.Kind == DecorationKind.Accessory && x.Label == "閃電");
        Assert.DoesNotContain(catalog, x => x.SourceId == "mix_bobo");
    }

    /// <summary>每個品種 × 每個裝飾：加上、拿掉都不會出錯，也不會多出警告；新寵物加上再拿掉 = 回到原本的檔案。</summary>
    [Fact]
    public void EveryDecorationCanBeAddedToAndRemovedFromEveryPet()
    {
        var lib = Lib();
        var catalog = Decorations.Catalog(lib);
        foreach (var pet in lib.Playable)
        foreach (var deco in catalog)
        {
            var d = Child(lib, pet.Id);
            var original = d.Own.DeepClone();
            var before = Warnings(d);
            bool on = deco.IsOn(d);
            string what = $"{pet.Id} {(on ? "-" : "+")} {deco.Id}";

            deco.SetOn(d, !on);
            Assert.True(deco.IsOn(d) == !on, what);
            Assert.False(d.HasErrors, what + "：" + string.Join("\n", d.Diagnostics));
            Assert.Equal(before, Warnings(d));

            deco.SetOn(d, on);
            Assert.True(deco.IsOn(d) == on, what + "（再切回來）");
            Assert.False(d.HasErrors, what + "（再切回來）：" + string.Join("\n", d.Diagnostics));
            Assert.Equal(before, Warnings(d));
            // 身體裡的東西只能有一種：原本有別種的話，加上再拿掉會變成「沒有」
            bool replaced = deco.Kind == DecorationKind.Inner && d.GetInherited("inner") is not null;
            if (!on && !replaced)
                Assert.True(JsonNode.DeepEquals(original, d.Own), $"{what} 再拿掉之後檔案沒有回到原本的樣子：\n{d.ToJson()}");
        }
    }

    [Fact]
    public void RemovingAnInheritedAccessoryAlsoTurnsOffItsAnimationTrack()
    {
        var lib = Lib();
        var d = Child(lib, "sprout");
        var original = d.Own.DeepClone();
        var sprout = Get(Decorations.Catalog(lib), "sprout.acc.sprout");
        sprout.Remove(d);
        Assert.Empty(d.Definition!.Accessories);
        Assert.DoesNotContain(d.Diagnostics, x => x.Message.Contains("配件"));
        Assert.False(d.Effective["animations"]!["sunbathe"]!["tracks"]!.AsObject().ContainsKey("acc.sprout"));

        sprout.Add(d);
        Assert.True(sprout.IsOn(d));
        Assert.True(JsonNode.DeepEquals(original, d.Own), d.ToJson());
    }

    [Fact]
    public void ConflictingPaletteKeysAreRenamedAndKeepTheirColors()
    {
        var lib = Lib();
        var d = Child(lib, "cosmo");
        // 星星的 y 是白色，霹霹的閃電用的 y 是淡黃色：要換一個字元
        Get(Decorations.Catalog(lib), "spark.acc.bolt").Add(d);
        var bolt = d.Definition!.Accessories.Single(a => a.Id == "bolt").Stamps["center"];
        var keys = bolt.Keys.Where(k => !Stamp.IsTransparent(k)).Distinct().ToList();
        Assert.Contains('K', keys); // 外框跟著新身體
        var fill = keys.Single(k => k != 'K');
        Assert.NotEqual('y', fill);
        Assert.Equal(0xFFFFF6B0u, d.Definition.Palette[fill]);
        Assert.Equal(0xFFFFFFFFu, d.Definition.Palette['y']); // 原本的 y 不受影響
    }

    [Fact]
    public void GlowingPatternsBringTheirPaletteCycle()
    {
        var lib = Lib();
        var d = Child(lib, "bobo");
        Get(Decorations.Catalog(lib), "magma.pattern").Add(d);
        Assert.Equal(5, d.Definition!.Patterns.Count);
        var keys = d.Definition.Patterns.SelectMany(p => p.Stamp.Keys).Where(k => !Stamp.IsTransparent(k)).Distinct().ToList();
        Assert.All(keys, k => Assert.Contains(d.Definition.PaletteCycles, c => c.Key == k));
    }

    [Fact]
    public void DecorationsAreStillRecognisedAfterRecolouring()
    {
        var lib = Lib();
        var catalog = Decorations.Catalog(lib);
        var d = Child(lib, "bobo");
        foreach (var id in new[] { "magma.pattern", "spark.acc.bolt", "frost.ambient.snow" }) Get(catalog, id).Add(d);
        d.SetColors(PaletteGenerator.FromBase(0xFFE0503A));
        foreach (var id in new[] { "magma.pattern", "spark.acc.bolt", "frost.ambient.snow", "bobo.inner" })
            Assert.True(Get(catalog, id).IsOn(d), id);
    }

    [Fact]
    public void ParametersChangeTheRightFields()
    {
        var lib = Lib();
        var catalog = Decorations.Catalog(lib);
        var d = Child(lib, "magma");
        var ember = Get(catalog, "magma.ambient.ember");
        Assert.Equal(1.05, ember.Get(d, "every")!.Value, 3);
        ember.Set(d, "every", 3);
        var every = d.Definition!.Ambient.Single(a => a.Fx == "ember").Every;
        Assert.Equal(3, (every.Min + every.Max) / 2, 1);
        Assert.Equal(1.6 / 0.5, every.Max / every.Min, 1); // 保持原本的比例
        ember.Set(d, "count", 4);
        Assert.Equal(4, d.Definition.Effects["ember"].Count);
        Assert.True(ember.IsOn(d));

        var bolt = Get(catalog, "spark.acc.bolt");
        Assert.Null(bolt.Get(d, "height"));
        bolt.Add(d);
        bolt.Set(d, "height", 3);
        bolt.Set(d, "x", -2);
        var acc = d.Definition.Accessories.Single(a => a.Id == "bolt");
        Assert.Equal(-3, acc.Y);
        Assert.Equal(-2, acc.X);
        Assert.Equal(3, bolt.Get(d, "height"));

        var stars = Get(catalog, "cosmo.inner");
        Decorations.SetInner(d, stars);
        stars.Set(d, "count", 8);
        Assert.Equal(8, d.Definition.Inner!.Count);
        Assert.True(stars.IsOn(d));
    }

    [Fact]
    public void InnerIsASingleChoice()
    {
        var lib = Lib();
        var catalog = Decorations.Catalog(lib);
        var d = Child(lib, "bobo");
        var original = d.Own.DeepClone();
        Assert.Equal("bobo.inner", Decorations.CurrentInner(d, catalog)?.Id);
        Decorations.SetInner(d, Get(catalog, "cosmo.inner"));
        Assert.Equal("cosmo.inner", Decorations.CurrentInner(d, catalog)?.Id);
        Assert.Equal("twinkle", d.Definition!.Inner!.Motion);
        Decorations.SetInner(d, null);
        Assert.Null(d.Definition!.Inner);
        Assert.Null(Decorations.CurrentInner(d, catalog));
        Decorations.SetInner(d, Get(catalog, "bobo.inner"));
        Assert.True(JsonNode.DeepEquals(original, d.Own), d.ToJson());
    }

    [Fact]
    public void FaceStylesChangeOnlyTheRestingFace()
    {
        var lib = Lib();
        var d = Child(lib, "bobo");
        Assert.Equal("round", FaceStyles.CurrentEyes(d)?.Id);
        Assert.Equal("smile", FaceStyles.CurrentMouth(d)?.Id);
        Assert.Equal(FaceStyles.Eyes.Length, FaceStyles.AvailableEyes(d).Count());

        FaceStyles.SetEyes(d, "bean");
        FaceStyles.SetMouth(d, "cat");
        Assert.Equal("bean", FaceStyles.CurrentEyes(d)?.Id);
        Assert.Equal("eye_bean", d.Definition!.Face.Eyes["open"].Left.Name);
        Assert.Equal("eye_happy", d.Definition.Face.Eyes["happy"].Left.Name); // 其他表情不變
        Assert.Equal("mouth_cat", d.Definition.Face.Mouths["smile"].Name);

        FaceStyles.SetMouth(d, "none");
        Assert.False(d.HasErrors, string.Join("\n", d.Diagnostics));
        Assert.Equal("mouth_none", d.Definition.Face.Mouths["smile"].Name);
        Assert.Equal("none", FaceStyles.CurrentMouth(d)?.Id);

        // 換回預設 = 從檔案移除（恢復繼承）
        FaceStyles.SetEyes(d, "round");
        FaceStyles.SetMouth(d, "smile");
        Assert.Null(d.Own["face"]);
    }

    /// <summary>每個品種都把所有裝飾一次加上去，在假桌面上跑一段時間不會出問題。</summary>
    [Fact]
    public void EverythingAtOnceStillSimulates()
    {
        var lib = Lib();
        var catalog = Decorations.Catalog(lib);
        foreach (var pet in lib.Playable)
        {
            var d = Child(lib, pet.Id);
            foreach (var deco in catalog.Where(x => x.Kind != DecorationKind.Inner)) deco.Add(d);
            Decorations.SetInner(d, Get(catalog, "cosmo.inner"));
            FaceStyles.SetEyes(d, "big");
            FaceStyles.SetMouth(d, "fang");
            Assert.All(catalog.Where(x => x.Kind != DecorationKind.Inner), x => Assert.True(x.IsOn(d), $"{pet.Id} {x.Id}"));
            var problems = d.SmokeTest(15);
            Assert.DoesNotContain(problems, p => p.Severity == Severity.Error);
        }
    }
}
