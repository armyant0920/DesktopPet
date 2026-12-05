using System.Text.Json.Nodes;
using DesktopPet.Core.Definitions;

namespace DesktopPet.Core.Tests;

public class LoaderTests
{
    [Fact]
    public void MergeOverridesDeepAndReplacesArraysAndDeletesNulls()
    {
        var parent = JsonNode.Parse("""{ "a": { "x": 1, "y": 2 }, "list": [1, 2], "gone": 5, "obj": { "k": 1, "j": 2 } }""")!.AsObject();
        var child = JsonNode.Parse("""{ "a": { "y": 3 }, "list": [9], "gone": null, "obj": { "$replace": true, "z": 1 } }""")!.AsObject();
        var m = JsonMerge.Merge(parent, child);
        Assert.Equal(1, (int)m["a"]!["x"]!);
        Assert.Equal(3, (int)m["a"]!["y"]!);
        Assert.Single(m["list"]!.AsArray());
        Assert.False(m.ContainsKey("gone"));
        Assert.False(m["obj"]!.AsObject().ContainsKey("k"));
        Assert.False(m["obj"]!.AsObject().ContainsKey("$replace"));
    }

    [Fact]
    public void ChildInheritsFromSlimeTemplate()
    {
        var bobo = TestUtil.Library.Get("bobo")!;
        var template = TestUtil.Library.All["_slime"];
        Assert.True(template.Abstract);
        Assert.Null(TestUtil.Library.Get("_slime"));
        Assert.Equal("_slime", bobo.Extends);
        Assert.True(bobo.Animations.Count >= template.Animations.Count);
    }

    [Fact]
    public void ReportsUsefulErrors()
    {
        var dir = TestUtil.TempPets(
            ("cycle_a", """{ "extends": "cycle_b" }"""),
            ("cycle_b", """{ "extends": "cycle_a" }"""),
            ("broken", """{ "name": "x", """),
            ("orphan", """{ "extends": "nobody" }"""),
            ("twice", """{ "extends": "_slime", "brain": { "idle": { "weight": 1, "weight": 2 } } }"""));
        var lib = PetLibrary.Load(TestUtil.RepoPets, dir);
        Assert.Contains(lib.Diagnostics, d => d.PetId == "twice" && d.Message.Contains("重複"));
        Assert.Contains(lib.Diagnostics, d => d.PetId is "cycle_a" or "cycle_b" && d.Path == "extends");
        Assert.Contains(lib.Diagnostics, d => d.PetId == "broken" && d.Message.Contains("JSON"));
        Assert.Contains(lib.Diagnostics, d => d.PetId == "orphan" && d.Message.Contains("nobody"));
        // 其他寵物不受影響
        Assert.NotNull(lib.Get("bobo"));
    }

    [Fact]
    public void LaterFolderOverridesSameId()
    {
        var dir = TestUtil.TempPets(("bobo", """{ "extends": "_slime", "name": "自訂啵啵" }"""));
        var lib = PetLibrary.Load(TestUtil.RepoPets, dir);
        Assert.Equal("自訂啵啵", lib.Get("bobo")!.Name);
    }

    [Fact]
    public void ValidationPointsAtJsonPath()
    {
        var dir = TestUtil.TempPets(("typo", """
            {
              "extends": "_slime",
              "name": "打錯字",
              "animations": { "idle": { "length": 1, "loop": true, "tracks": { "squashY": [[0, 1, "bouncy"]] } } }
            }
            """));
        var lib = PetLibrary.Load(TestUtil.RepoPets, dir);
        var d = lib.Diagnostics.Where(x => x.PetId == "typo").ToList();
        Assert.NotEmpty(d);
        Assert.Contains(d, x => x.Path.StartsWith("animations.idle"));
    }
}
