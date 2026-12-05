using System.Text.Json.Nodes;
using DesktopPet.Core.Definitions;
using DesktopPet.Core.Editing;

namespace DesktopPet.Core.Tests;

/// <summary>像素編輯器（<see cref="PixelArt"/>）與自己畫的裝飾（<see cref="Drawing"/>）。</summary>
public sealed class DrawingTests : IDisposable
{
    private readonly string _userPets = Path.Combine(Path.GetTempPath(), "desktoppet-draw", Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try { Directory.Delete(_userPets, true); } catch { }
    }

    private PetLibrary Lib() => PetLibrary.Load(TestUtil.RepoPets, _userPets);

    private PetDraft Child(PetLibrary lib, string baseId) => PetDraft.CreateFrom(lib, baseId, "draw_" + baseId, _userPets, "測試");

    private static List<string> Warnings(PetDraft d) => d.Diagnostics.Select(x => x.ToString()).ToList();

    private static PixelArt Art(params string[] rows)
    {
        var a = new PixelArt(rows.Max(r => r.Length), rows.Length);
        for (int y = 0; y < rows.Length; y++)
            for (int x = 0; x < rows[y].Length; x++) a[x, y] = rows[y][x];
        return a;
    }

    // ───────── PixelArt ─────────

    [Fact]
    public void PlotLineAndMirror()
    {
        var a = new PixelArt(5, 3);
        Assert.True(a.Plot(0, 0, 'E', mirror: true));
        Assert.False(a.Plot(0, 0, 'E'));
        Assert.Equal(new[] { "E...E", ".....", "....." }, a.Rows());
        a.Line(0, 2, 4, 2, 'W');
        Assert.Equal("WWWWW", a.Rows()[2]);
        a.Plot(9, 9, 'E'); // 畫布外：沒有作用
        a.Plot(1, 1, ' ');  // 空白 = 透明
        Assert.Equal('.', a[1, 1]);
        Assert.Equal(new[] { (0, 0), (1, 1), (2, 1), (3, 2) }, PixelArt.LinePoints(0, 0, 3, 2).ToArray());
    }

    [Fact]
    public void FillStopsAtOtherColors()
    {
        var a = Art(".....",
                    ".KKK.",
                    ".K.K.",
                    ".KKK.");
        a.Fill(2, 2, '3');
        Assert.Equal(".K3K.", a.Rows()[2]);
        Assert.Equal('.', a[0, 0]);
        a.Fill(0, 0, 'W');
        Assert.Equal(new[] { "WWWWW", "WKKKW", "WK3KW", "WKKKW" }, a.Rows());
    }

    [Fact]
    public void FlipShiftAndResizeKeepThePivot()
    {
        var a = Art("E..",
                    "...");
        a.FlipX();
        Assert.Equal("..E", a.Rows()[0]);
        a.FlipY();
        Assert.Equal(new[] { "...", "..E" }, a.Rows());
        a.Shift(1, 0); // 繞回左邊
        Assert.Equal(new[] { "...", "E.." }, a.Rows());

        var b = new PixelArt(3, 3, 1, 1);
        b[1, 1] = 'E';
        var big = b.Resized(7, 7, 3, 3);
        Assert.Equal('E', big[3, 3]);
        var small = big.Resized(3, 3, 1, 2);
        Assert.Equal('E', small[1, 2]);
    }

    [Fact]
    public void ToStampTrimsAndKeepsTheAnchor()
    {
        var a = new PixelArt(7, 7, 3, 3);
        a[3, 2] = 'W';
        a[3, 3] = 'E';
        a[4, 3] = 'E';
        var stamp = a.ToStamp();
        Assert.Equal("""{"rows":["W.","EE"],"pivot":[0,1]}""", stamp.ToJsonString());

        // 放回一張畫布：對齊點落在同一格
        var back = PixelArt.Place(stamp, 7, 7, 3, 3);
        Assert.True(back.SameAs(a));

        // 全空 = 一個透明的格子（引擎讀得懂）
        Assert.Equal("""{"rows":["."],"pivot":[0,0]}""", new PixelArt(3, 3).ToStamp().ToJsonString());
    }

    [Fact]
    public void PlaceGrowsTheCanvasSymmetrically()
    {
        var stamp = JsonNode.Parse("""{"rows":["EEEEEEEEE"],"pivot":[0,0]}""");
        var a = PixelArt.Place(stamp, 7, 7, 3, 3);
        Assert.True(a.Width >= 12);
        Assert.Equal(a.Width - 1 - a.PivotX, a.PivotX); // 對齊點還在中線上
        Assert.Equal('E', a[a.PivotX, a.PivotY]);
        Assert.Equal('E', a[a.PivotX + 8, a.PivotY]);
    }

    [Fact]
    public void UndoAndRedo()
    {
        var h = new UndoHistory<PixelArt>(a => a.Clone());
        var art = new PixelArt(2, 1);
        h.Save(art);
        art.Plot(0, 0, 'E');
        h.Save(art);
        art.Plot(1, 0, 'E');
        art = h.Undo(art)!;
        Assert.Equal("E.", art.Rows()[0]);
        art = h.Undo(art)!;
        Assert.Equal("..", art.Rows()[0]);
        Assert.Null(h.Undo(art));
        art = h.Redo(art)!;
        Assert.Equal("E.", art.Rows()[0]);
        h.Save(art); // 新的修改：重做的紀錄清掉
        Assert.False(h.CanRedo);
    }

    [Fact]
    public void BlinkMatchesTheTemplateEyes()
    {
        var stamps = (JsonObject)TestUtil.Library.ResolvedJson("_slime")!["stamps"]!;
        foreach (var style in FaceStyles.Eyes)
        {
            var open = PixelArt.Place(stamps[style.Open], 7, 7, 3, 3);
            Assert.True(Blink.Half(open).SameAs(PixelArt.Place(stamps[style.Half], 7, 7, 3, 3)), style.Id + " half");
            Assert.True(Blink.Closed(open).SameAs(PixelArt.Place(stamps[style.Closed], 7, 7, 3, 3)), style.Id + " closed");
        }
    }

    [Fact]
    public void TiltLeansTheTopAndKeepsTheRoot()
    {
        var a = new PixelArt(5, 5, 2, 4);
        for (int y = 0; y < 5; y++) a[2, y] = 'K';
        var left = Drawing.Tilt(a, -1);
        Assert.Equal(left.PivotX, Enumerable.Range(0, left.Width).Single(x => left[x, 4] == 'K'));
        Assert.Equal(left.PivotX - 1, Enumerable.Range(0, left.Width).Single(x => left[x, 0] == 'K'));
        var right = Drawing.Tilt(a, 1);
        Assert.Equal(right.PivotX + 1, Enumerable.Range(0, right.Width).Single(x => right[x, 0] == 'K'));
    }

    // ───────── 自己畫的裝飾 ─────────

    [Fact]
    public void OpeningAndApplyingWithoutChangesKeepsTheFile()
    {
        var lib = Lib();
        foreach (var id in new[] { "spark", "magma", "bobo", "sprout" })
        {
            var d = Child(lib, id);
            var original = d.Own.ToJsonString();
            foreach (var t in Drawing.Existing(d))
            {
                var dr = Drawing.Open(d, t);
                dr.Apply(d);
                Assert.True(original == d.Own.ToJsonString(), $"{id} {t.Label}：\n{d.ToJson()}");
            }
        }
    }

    [Fact]
    public void DrawEyesWithAutomaticBlink()
    {
        var lib = Lib();
        var d = Child(lib, "spark");
        var original = d.Own.DeepClone();
        var dr = Drawing.New(d, DrawKind.Eyes);
        Assert.False(dr.IsNew);
        Assert.True(dr.AutoBlink); // 範本的眼睛就是這樣做的
        var open = dr.Frames[0].Art;
        open.ClearAll();
        open[3, 2] = 'W';
        open.Line(2, 3, 4, 3, 'E');
        open.Line(2, 4, 4, 4, 'E');
        dr.Apply(d);

        Assert.False(d.HasErrors, string.Join("\n", d.Diagnostics));
        Assert.Equal("my_eye_open", d.GetString("face.eyes.open"));
        Assert.Equal("my_eye_half", d.GetString("face.eyes.half"));
        Assert.Equal("my_eye_closed", d.GetString("face.eyes.closed"));
        Assert.Null(FaceStyles.CurrentEyes(d));
        Assert.Equal(new[] { ".W.", "EEE", "EEE" }, DecoJsonRows(d, "my_eye_open"));
        Assert.Equal(new[] { "EEE", "EEE" }, DecoJsonRows(d, "my_eye_half"));
        Assert.Equal(new[] { "EEE" }, DecoJsonRows(d, "my_eye_closed"));
        Assert.Contains(Drawing.Existing(d), t => t.Label == "眼睛：自己畫的");

        // 再改一次：同一個名字，不會越來越多
        open[2, 2] = 'E';
        dr.Apply(d);
        Assert.Equal("my_eye_open", d.GetString("face.eyes.open"));
        Assert.DoesNotContain(((JsonObject)d.Own["stamps"]!).Select(kv => kv.Key), k => k.StartsWith("my_eye_open_"));

        // 恢復預設：檔案回到原本的樣子
        Drawing.Open(d, new DrawingTarget(DrawKind.Eyes, "")).Remove(d);
        Assert.True(JsonNode.DeepEquals(original, d.Own), d.ToJson());
    }

    [Fact]
    public void DrawingTheSameAsAnExistingStampReusesIt()
    {
        var lib = Lib();
        var d = Child(lib, "mochi");
        var dr = Drawing.New(d, DrawKind.Eyes);
        var open = dr.Frames[0].Art;
        open.ClearAll();
        // 和範本的豆豆眼一模一樣
        open[2, 2] = open[3, 2] = open[2, 3] = open[3, 3] = 'E';
        dr.Apply(d);
        Assert.Equal("bean", FaceStyles.CurrentEyes(d)?.Id);
        Assert.Null((d.Own["stamps"] as JsonObject)?["my_eye_open"]);
    }

    [Fact]
    public void DrawAMouth()
    {
        var lib = Lib();
        var d = Child(lib, "bobo");
        var dr = Drawing.New(d, DrawKind.Mouth);
        var a = dr.Frames[0].Art;
        a.ClearAll();
        a.Line(1, 1, 5, 1, 'E');
        a.Plot(3, 2, 'T');
        dr.Apply(d);
        Assert.False(d.HasErrors, string.Join("\n", d.Diagnostics));
        Assert.Equal("my_mouth", d.GetString("face.mouths.smile"));
        Assert.Null(FaceStyles.CurrentMouth(d));
        Assert.Equal(new JsonArray(2, 0).ToJsonString(), d.Get("stamps.my_mouth.pivot")!.ToJsonString());
    }

    [Fact]
    public void DrawAPatternThenRemoveIt()
    {
        var lib = Lib();
        var d = Child(lib, "frost");
        var original = d.Own.DeepClone();
        int before = d.Definition!.Patterns.Count;
        var dr = Drawing.New(d, DrawKind.Pattern);
        Assert.True(dr.IsNew);
        Assert.False(dr.CanRemove(d));
        dr.Frames[0].Art.Plot(5, 5, '5', mirror: true);
        dr.Apply(d);
        dr.Frames[0].Art.Plot(4, 5, '5', mirror: true);
        dr.X = -0.3;
        dr.Apply(d);

        Assert.False(d.HasErrors, string.Join("\n", d.Diagnostics));
        Assert.Equal(before + 1, d.Definition!.Patterns.Count);
        var p = d.Definition.Patterns[^1];
        Assert.Equal("my_pattern", p.Stamp.Name);
        Assert.Equal(3, p.Stamp.Width);
        Assert.Equal(-0.3, p.X, 3);
        Assert.Contains(Drawing.Existing(d), t => t.Kind == DrawKind.Pattern && t.Index == before);

        Assert.True(dr.CanRemove(d));
        dr.Remove(d);
        Assert.True(JsonNode.DeepEquals(original, d.Own), d.ToJson());
    }

    [Fact]
    public void DrawAnAccessoryWithTilt()
    {
        var lib = Lib();
        var d = Child(lib, "bobo");
        var original = d.Own.DeepClone();
        var dr = Drawing.New(d, DrawKind.Accessory);
        var a = dr.Frames[0].Art;
        a.Line(7, 12, 7, 6, 'K');
        a.Plot(6, 6, 'H', mirror: true);
        dr.Label = "小花";
        dr.Y = 2;
        dr.Apply(d);

        Assert.False(d.HasErrors, string.Join("\n", d.Diagnostics));
        var acc = d.Definition!.Accessories.Single(x => x.Id == "my_acc");
        Assert.Equal(-2, acc.Y);
        Assert.Equal(new[] { "center", "left", "right" }, acc.Stamps.Keys.OrderBy(k => k == "center" ? 0 : k == "left" ? 1 : 2));
        Assert.Equal(6, acc.Stamps["center"].PivotY);
        Assert.Contains(Drawing.Existing(d), t => t.Label == "配件：小花");
        // 存檔後會出現在其他寵物的裝飾清單
        Assert.Contains(Decorations.From("draw_bobo", "測試", d.Effective), x => x.Kind == DecorationKind.Accessory && x.Label == "小花");

        // 不要自動傾斜：左右兩張拿掉、用不到的像素圖清掉
        dr.AutoTilt = false;
        dr.Apply(d);
        Assert.Equal(new[] { "center" }, d.Definition!.Accessories.Single(x => x.Id == "my_acc").Stamps.Keys);
        Assert.Null(d.Get("stamps.my_acc_l"));

        dr.Remove(d);
        Assert.True(JsonNode.DeepEquals(original, d.Own), d.ToJson());
    }

    [Fact]
    public void EditingAnOwnStampKeepsItsName()
    {
        var lib = Lib();
        var d = Child(lib, "bobo");
        var dr = Drawing.New(d, DrawKind.Accessory);
        dr.Frames[0].Art.Line(7, 12, 7, 8, 'K');
        dr.AutoTilt = false;
        dr.Apply(d);

        var again = Drawing.Open(d, Drawing.Existing(d).Single(t => t.Kind == DrawKind.Accessory));
        Assert.False(again.AutoTilt);
        again.Frames[0].Art.Plot(6, 8, 'K');
        again.Apply(d);
        Assert.Equal("my_acc_c", d.Definition!.Accessories.Single().Stamps["center"].Name);
        Assert.Equal(new[] { "KK", ".K", ".K", ".K", ".K" }, DecoJsonRows(d, "my_acc_c"));
        Assert.Single((JsonObject)d.Own["stamps"]!, kv => kv.Key.StartsWith("my_acc"));
    }

    [Fact]
    public void RedrawingAnAccessoryKeepsTheTiltNames()
    {
        var lib = Lib();
        var d = Child(lib, "bobo");
        var dr = Drawing.New(d, DrawKind.Accessory);
        dr.Frames[0].Art.Line(7, 12, 7, 8, 'K');
        dr.Apply(d);

        var again = Drawing.Open(d, Drawing.Existing(d).Single(t => t.Kind == DrawKind.Accessory));
        again.Frames[0].Art.Line(5, 8, 9, 8, 'K');
        again.Apply(d);
        var stamps = d.Definition!.Accessories.Single().Stamps;
        Assert.Equal("my_acc_c", stamps["center"].Name);
        Assert.Equal("my_acc_l", stamps["left"].Name);
        Assert.Equal("my_acc_r", stamps["right"].Name);
        Assert.Equal(3, ((JsonObject)d.Own["stamps"]!).Count(kv => kv.Key.StartsWith("my_acc")));
    }

    [Fact]
    public void EditingAnInheritedAccessoryLeavesTheBreedAlone()
    {
        var lib = Lib();
        var d = Child(lib, "spark");
        var bolt = d.Get("stamps.bolt_c")!.ToJsonString();
        var dr = Drawing.Open(d, Drawing.Existing(d).Single(t => t.Kind == DrawKind.Accessory));
        Assert.True(dr.AutoTilt);
        Assert.Equal("閃電", dr.Label);
        dr.Frames[0].Art.FlipX();
        dr.Apply(d);
        Assert.False(d.HasErrors, string.Join("\n", d.Diagnostics));
        Assert.Equal(bolt, d.Get("stamps.bolt_c")!.ToJsonString());
        var acc = d.Definition!.Accessories.Single();
        Assert.Equal("bolt", acc.Id);
        Assert.NotEqual("bolt_c", acc.Stamps["center"].Name);
        Assert.DoesNotContain(d.SmokeTest(5), x => x.Severity == Severity.Error);
    }

    [Fact]
    public void DrawAnEffect()
    {
        var lib = Lib();
        var d = Child(lib, "mochi");
        var original = d.Own.DeepClone();
        var dr = Drawing.New(d, DrawKind.Effect);
        dr.Frames[0].Art.Plot(4, 4, 'Y');
        int second = dr.AddFrame(0, copy: true);
        dr.Frames[second].Art.Plot(4, 3, 'y', mirror: false);
        dr.Frames[second].Art.Plot(4, 5, 'y');
        dr.Label = "小星星";
        dr.Every = 1.5;
        dr.Apply(d);

        Assert.False(d.HasErrors, string.Join("\n", d.Diagnostics));
        var fx = d.Definition!.Effects["my_fx"];
        Assert.Equal(new[] { "my_fx_1", "my_fx_2" }, fx.Frames.Select(f => f.Name));
        Assert.Equal(12, fx.VelY);
        var amb = d.Definition.Ambient.Single(a => a.Fx == "my_fx");
        Assert.Equal(1.5, (amb.Every.Min + amb.Every.Max) / 2, 2);
        Assert.Contains(Drawing.Existing(d), t => t.Label == "特效：小星星");

        // 換動作
        dr.Motion = "fall";
        dr.Apply(d);
        Assert.Equal(-4, d.Definition!.Effects["my_fx"].VelY);
        Assert.Equal("fall", Drawing.Open(d, new DrawingTarget(DrawKind.Effect, "", Key: "my_fx")).Motion);

        // 刪掉一格：用不到的像素圖清掉
        dr.RemoveFrame(1);
        dr.Apply(d);
        Assert.Null(d.Get("stamps.my_fx_2"));

        dr.Remove(d);
        Assert.True(JsonNode.DeepEquals(original, d.Own), d.ToJson());
    }

    [Fact]
    public void EditingAnotherBreedsEffectKeepsItsMotion()
    {
        var lib = Lib();
        var d = Child(lib, "magma");
        var dr = Drawing.Open(d, Drawing.Existing(d).First(t => t.Key == "ember"));
        Assert.Equal(Drawing.KeepMotion, dr.Motion);
        dr.Frames[0].Art.Plot(0, 0, 'Y');
        dr.Apply(d);
        var fx = d.Definition!.Effects["ember"];
        Assert.Equal(12, fx.VelY);
        Assert.True(fx.World);
        Assert.False(d.HasErrors);

        // 換成別的動作，再選回「保持原本的動作」：原本的動作回來
        dr.Motion = "fall";
        dr.Apply(d);
        Assert.Equal(-4, d.Definition!.Effects["ember"].VelY);
        dr.Motion = Drawing.KeepMotion;
        dr.Apply(d);
        Assert.Equal(12, d.Definition!.Effects["ember"].VelY);
        Assert.Equal(1.6, d.Definition.Effects["ember"].SwayFreq, 3);
    }

    [Fact]
    public void DrawInnerThingsReplacesTheOldOnes()
    {
        var lib = Lib();
        var d = Child(lib, "bobo");
        var dr = Drawing.New(d, DrawKind.Inner);
        dr.Frames[0].Art.Line(2, 3, 4, 3, '4');
        dr.Frames[0].Art.Line(3, 2, 3, 4, '5');
        dr.Motion = "twinkle";
        dr.Apply(d);
        Assert.False(d.HasErrors, string.Join("\n", d.Diagnostics));
        Assert.Equal("twinkle", d.Definition!.Inner!.Motion);
        Assert.Equal(new[] { "my_inner" }, d.Definition.Inner.Stamps.Select(s => s.Name));
        Assert.Equal("我畫的小東西", d.GetString("inner.label"));

        dr.Remove(d);
        Assert.Null(d.Definition!.Inner);
        Assert.False(d.HasErrors);
    }

    [Fact]
    public void NewColorsAreWrittenOnlyWhileUsed()
    {
        var lib = Lib();
        var d = Child(lib, "spark");
        var original = d.Own.DeepClone();
        var dr = Drawing.New(d, DrawKind.Pattern);
        // 範本已經有的顏色：直接用那個字元
        Assert.Equal('Y', dr.AddColor(d, 0xFFFFD84D));
        char k = dr.AddColor(d, 0xFF12AB34);
        Assert.True(dr.IsNewColor(k));
        Assert.Equal(k, dr.AddColor(d, 0xFF12AB34));
        Assert.Contains(dr.Swatches(d), s => s.Key == k && s.Group == "新顏色");
        dr.Frames[0].Art.Plot(5, 5, k);
        dr.Apply(d);
        Assert.Equal("#12ab34", d.GetString($"palette.{k}"));
        Assert.False(d.HasErrors, string.Join("\n", d.Diagnostics));

        dr.SetNewColor(k, 0xFF0000FF);
        dr.Apply(d);
        Assert.Equal("#0000ff", d.GetString($"palette.{k}"));

        dr.Frames[0].Art.Plot(5, 5, '5');
        dr.Apply(d);
        Assert.Null(d.Get($"palette.{k}"));
        dr.Remove(d);
        Assert.True(JsonNode.DeepEquals(original, d.Own), d.ToJson());
    }

    [Fact]
    public void SwatchesListBodyColorsFirst()
    {
        var d = Child(Lib(), "spark");
        var s = Drawing.New(d, DrawKind.Pattern).Swatches(d);
        Assert.Equal("Kk12345", new string(s.Take(7).Select(x => x.Key).ToArray()));
        Assert.All(s.Take(7), x => Assert.Equal("身體", x.Group));
        Assert.Equal(s.Count, s.Select(x => x.Key).Distinct().Count());
    }

    [Fact]
    public void RollbackRestoresEverything()
    {
        var lib = Lib();
        var d = Child(lib, "spark");
        d.Save();
        var original = d.Own.DeepClone();
        var cp = d.Checkpoint();
        var dr = Drawing.New(d, DrawKind.Accessory);
        dr.Frames[0].Art.Plot(7, 12, 'K');
        dr.Apply(d);
        Assert.True(d.Dirty);
        d.Rollback(cp);
        Assert.False(d.Dirty);
        Assert.True(JsonNode.DeepEquals(original, d.Own));
        Assert.DoesNotContain(d.Definition!.Accessories, a => a.Id == "my_acc");
    }

    [Fact]
    public void ResizeKeepsTheDrawingAtTheAnchor()
    {
        var d = Child(Lib(), "spark");
        var dr = Drawing.New(d, DrawKind.Accessory);
        dr.Frames[0].Art.Plot(7, 12, 'K');
        dr.Resize(9, 20);
        Assert.Equal(9, dr.CanvasWidth);
        Assert.Equal('K', dr.Frames[0].Art[4, 19]);
        dr.Apply(d);
        Assert.Equal("""{"rows":["K"],"pivot":[0,0]}""", d.Get("stamps.my_acc_c")!.ToJsonString());
    }

    /// <summary>每個品種身上的每樣東西：打開、改一格、套用、拿掉，都不會出錯，也不會多出警告。</summary>
    [Fact]
    public void EverythingOnEveryPetCanBeRedrawn()
    {
        var lib = Lib();
        foreach (var pet in lib.Playable)
        {
            var probe = Child(lib, pet.Id);
            foreach (var target in Drawing.Existing(probe))
            {
                var d = Child(lib, pet.Id);
                var before = Warnings(d);
                string what = $"{pet.Id} {target.Label}";
                var dr = Drawing.Open(d, target);
                var art = dr.Frames[0].Art;
                art.Plot(art.PivotX, art.PivotY, art[art.PivotX, art.PivotY] == 'E' ? 'W' : 'E');
                dr.Apply(d);
                Assert.False(d.HasErrors, what + "：" + string.Join("\n", d.Diagnostics));
                Assert.Equal(before, Warnings(d));
                if (dr.CanRemove(d))
                {
                    dr.Remove(d);
                    Assert.False(d.HasErrors, what + "（拿掉）：" + string.Join("\n", d.Diagnostics));
                    Assert.Equal(before, Warnings(d));
                }
            }
        }
    }

    private static string[] DecoJsonRows(PetDraft d, string stamp)
        => ((d.Get($"stamps.{stamp}") as JsonObject)?["rows"] as JsonArray ?? new JsonArray()).Select(r => r!.GetValue<string>()).ToArray();
}
