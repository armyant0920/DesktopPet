using DesktopPet.Core.Definitions;

namespace DesktopPet.Core.Tests;

internal static class TestUtil
{
    public static string RepoPets
    {
        get
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir != null && !File.Exists(Path.Combine(dir.FullName, "pets", "_slime", "pet.json"))) dir = dir.Parent;
            return dir == null ? throw new DirectoryNotFoundException("找不到 repo 的 pets/") : Path.Combine(dir.FullName, "pets");
        }
    }

    private static PetLibrary? _lib;
    public static PetLibrary Library => _lib ??= PetLibrary.Load(RepoPets);

    /// <summary>在暫存資料夾建立寵物（用來測繼承與錯誤訊息）。</summary>
    public static string TempPets(params (string Id, string Json)[] pets)
    {
        var root = Path.Combine(Path.GetTempPath(), "desktoppet-tests", Guid.NewGuid().ToString("N"));
        foreach (var (id, json) in pets)
        {
            Directory.CreateDirectory(Path.Combine(root, id));
            File.WriteAllText(Path.Combine(root, id, "pet.json"), json);
        }
        return root;
    }
}
