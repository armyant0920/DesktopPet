using System.Text.Json.Nodes;
using DesktopPet.Core.Definitions;
using DesktopPet.Core.Editing;
using DesktopPet.Core.Graphics;

namespace DesktopPet.Core.Tests;

public sealed class EditingTests : IDisposable
{
    private readonly string _userPets = Path.Combine(Path.GetTempPath(), "desktoppet-edit", Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try { Directory.Delete(_userPets, true); } catch { }
    }

    private PetLibrary Lib() => PetLibrary.Load(TestUtil.RepoPets, _userPets);

    [Fact]
    public void SetWritesOnlyDifferencesAndResetInherits()
    {
        var lib = Lib();
        var d = PetDraft.Open(lib, "bobo");
        double templatePeak = d.Definition!.Body.Peak;
        Assert.False(d.IsOverridden("body.peak"));

        d.SetNumber("body.peak", 0.55);
        Assert.True(d.Dirty);
        Assert.True(d.IsOverridden("body.peak"));
        Assert.Equal(0.55, d.Definition!.Body.Peak, 6);
        Assert.Equal(0.55, d.Own["body"]!["peak"]!.GetValue<double>(), 6);

        d.Reset("body.peak");
        Assert.False(d.IsOverridden("body.peak"));
        Assert.Null(d.Own["body"]); // 變空的物件也一起清掉
        Assert.Equal(templatePeak, d.Definition!.Body.Peak, 6);

        // 設成和父定義一樣的值 = 不寫進檔案
        d.SetNumber("body.jiggle.freq", d.GetInherited("body.jiggle.freq")!.GetValue<double>());
        Assert.False(d.IsOverridden("body.jiggle.freq"));
        d.SetColor('3', d.GetColor('3')!.Value);
        Assert.Null(d.Own["palette"]);
    }

    [Fact]
    public void ArrayElementPathCopiesWholeArray()
    {
        var d = PetDraft.Open(Lib(), "bobo");
        var before = d.Get("brain.sleep.duration")!.AsArray().Select(x => x!.GetValue<double>()).ToArray();
        d.SetNumber("brain.sleep.duration[1]", 99);
        var own = d.Own["brain"]!["sleep"]!["duration"]!.AsArray();
        Assert.Equal(before[0], own[0]!.GetValue<double>());
        Assert.Equal(99, own[1]!.GetValue<double>());
        Assert.Equal(99, d.GetNumber("brain.sleep.duration[1]"));
    }

    [Fact]
    public void ErrorsKeepLastGoodDefinition()
    {
        var d = PetDraft.Open(Lib(), "bobo");
        var good = d.Definition;
        d.SetString("extends", "no_such_pet");
        Assert.True(d.HasErrors);
        Assert.Contains(d.Diagnostics, x => x.Path == "extends");
        Assert.Same(good, d.Definition);

        Assert.ThrowsAny<System.Text.Json.JsonException>(() => d.ReplaceOwn("{ 這不是 JSON"));
        Assert.Equal("no_such_pet", d.Extends);
    }

    [Fact]
    public void NewPetSavesLoadsAndSurvivesSimulation()
    {
        var lib = Lib();
        var id = PetIds.Unique("bobo", lib.All.ContainsKey);
        Assert.Equal("bobo_2", id);
        var d = PetDraft.CreateFrom(lib, "bobo", id, _userPets, "啵啵二號");
        Assert.True(d.Dirty);
        d.SetColors(PaletteGenerator.FromBase(0xFFE0609A));
        d.SetNumber("body.width", 30);
        d.SetString("movement.mode", "slide");
        Assert.False(d.HasErrors, string.Join("\n", d.Diagnostics));
        Assert.DoesNotContain(d.SmokeTest(20), x => x.Severity == Severity.Error);
        d.Save();
        Assert.False(d.Dirty);

        var lib2 = Lib();
        Assert.False(lib2.Diagnostics.Any(x => x.PetId == id && x.Severity == Severity.Error), string.Join("\n", lib2.Diagnostics));
        var def = lib2.Get(id)!;
        Assert.Equal("啵啵二號", def.Name);
        Assert.Equal(30, def.Body.Width);
        Assert.Equal(0xFFE0609A, def.Palette['3']);
        Assert.Equal(lib.Get("bobo")!.Inner!.Count, def.Inner!.Count); // 其餘繼承自啵啵

        // 再打開來改：讀到的是剛存的內容
        var again = PetDraft.Open(lib2, id);
        Assert.Equal("slide", again.GetString("movement.mode"));
        Assert.False(again.Dirty);
    }

    [Theory]
    [InlineData("sprout")]
    [InlineData("magma")]
    [InlineData("_slime")]
    public void PrettyJsonRoundTripsAndStaysCompact(string id)
    {
        var own = Lib().OwnJson(id)!;
        var text = JsonPretty.Format(own);
        var back = JsonNode.Parse(text)!;
        Assert.True(JsonNode.DeepEquals(own, back));
        // 關鍵影格與像素列放在同一行，不會一個數字一行
        Assert.DoesNotContain(text.Split('\n'), l => l.Trim() is "0," or "1,");
        Assert.Contains("[[0, ", text); // 關鍵影格一行一個軌道
        Assert.DoesNotContain(text.Split('\n'), l => l.Trim().StartsWith('[') && l.Trim().TrimEnd(',') is "[" or "]");
    }

    [Fact]
    public void PaletteGeneratorMakesOrderedShadesAndReadableFace()
    {
        var p = PaletteGenerator.FromBase(0xFF6CC35A);
        double L(char k) => PaletteGenerator.Luma(p[k]);
        Assert.True(L('K') < L('1') && L('1') < L('2') && L('2') < L('3') && L('3') < L('4') && L('4') < L('5'));
        Assert.Equal(0xFF6CC35Au, p['3']);
        Assert.True(L('E') < 0.2); // 亮身體配深色眼睛

        var dark = PaletteGenerator.FromBase(0xFF6E2214);
        Assert.True(PaletteGenerator.Luma(dark['E']) > 0.7); // 暗身體配亮眼睛
        Assert.True(PaletteGenerator.Luma(dark['K']) < PaletteGenerator.Luma(dark['1']));

        var white = PaletteGenerator.FromBase(0xFFFFFFFF);
        Assert.True(PaletteGenerator.Luma(white['2']) < PaletteGenerator.Luma(white['3']));

        var rng = new Rng(3);
        for (int i = 0; i < 20; i++)
        {
            var c = PaletteGenerator.RandomBase(rng);
            Assert.InRange(PaletteGenerator.Luma(c), 0.2, 0.9);
        }
    }

    [Fact]
    public void PetIdRules()
    {
        Assert.True(PetIds.IsValid("berry"));
        Assert.True(PetIds.IsValid("my_slime_2"));
        Assert.False(PetIds.IsValid("_slime"));
        Assert.False(PetIds.IsValid("Berry"));
        Assert.False(PetIds.IsValid("果凍"));
        Assert.Equal("pet", PetIds.Unique("果凍", _ => false));
        Assert.Equal("my_pet_3", PetIds.Unique("My Pet", s => s is "my_pet" or "my_pet_2"));
    }
}

public class EditorFieldTests
{
    public static IEnumerable<object[]> NumericFields()
        => EditorFields.All.SelectMany(s => s.Fields)
            .Where(f => f.Kind is FieldKind.Number or FieldKind.Integer)
            .Select(f => new object[] { f.Path });

    private static Field FieldAt(string path) => EditorFields.All.SelectMany(s => s.Fields).Single(f => f.Path == path);

    /// <summary>工作室的每個滑桿拉到最小、最大，寵物都還要能載入並在桌面上正常跑。</summary>
    [Theory]
    [MemberData(nameof(NumericFields))]
    public void SliderExtremesStayValid(string path)
    {
        var f = FieldAt(path);
        foreach (var id in new[] { "bobo", "wisp" })
        {
            foreach (var v in new[] { f.Min, f.Max })
            {
                var d = PetDraft.Open(TestUtil.Library, id);
                d.SetNumber(f.Path, v);
                Assert.False(d.HasErrors, $"{id} {f.Path}={v}: " + string.Join("\n", d.Diagnostics));
                Assert.Equal(v, d.GetNumber(f.Path), 3);
                Assert.DoesNotContain(d.SmokeTest(30), x => x.Severity == Severity.Error);
            }
        }
    }

    [Fact]
    public void EveryFieldReadsAValueOrHasFallback()
    {
        var d = PetDraft.Open(TestUtil.Library, "bobo");
        foreach (var f in EditorFields.All.SelectMany(s => s.Fields))
        {
            Assert.False(string.IsNullOrWhiteSpace(f.Label));
            switch (f.Kind)
            {
                case FieldKind.Color:
                    Assert.True(d.GetColor(f.ColorKey).HasValue, f.Path);
                    break;
                case FieldKind.Choice:
                    Assert.Contains(f.Choices!, c => c.Value == d.GetString(f.Path));
                    foreach (var (value, _) in f.Choices!)
                    {
                        var x = PetDraft.Open(TestUtil.Library, "bobo");
                        x.SetString(f.Path, value);
                        Assert.False(x.HasErrors, $"{f.Path}={value}: " + string.Join("\n", x.Diagnostics));
                        Assert.DoesNotContain(x.SmokeTest(30), e => e.Severity == Severity.Error);
                    }
                    break;
                case FieldKind.Number or FieldKind.Integer:
                    Assert.True(f.Min < f.Max, f.Path);
                    Assert.InRange(f.Fallback, f.Min, f.Max);
                    break;
            }
        }
    }
}
