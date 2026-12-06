using System.Globalization;
using System.Text;
using DesktopPet.Core.Features.Jobs;

namespace DesktopPet.Core.Features.Flows;

/// <summary>腳本資料夾裡的一個腳本。<see cref="Group"/> 是所在的子資料夾（最上層 = 空的）。</summary>
public sealed record ScriptEntry(string Path, string Name, string Group);

/// <summary>
/// 腳本資料夾：你自己集中管理的腳本（.bat、.ps1、.py…），不用設定就能叫任何一隻寵物跑，
/// 也可以拖檔案給寵物時「交給腳本」。要觸發條件、串接時，再包成流程。
/// </summary>
public static class ScriptLibrary
{
    public const int MaxScripts = 300;

    /// <summary>列出腳本：最上層和一層子資料夾，隱藏的、底線開頭的（給腳本自己用的共用檔）不算。</summary>
    public static List<ScriptEntry> List(string? folder)
    {
        var list = new List<ScriptEntry>();
        try
        {
            folder = Environment.ExpandEnvironmentVariables(folder ?? "");
            if (folder.Length == 0 || !Directory.Exists(folder)) return list;
            Add(folder, "");
            foreach (var sub in Directory.EnumerateDirectories(folder).OrderBy(d => d, StringComparer.CurrentCultureIgnoreCase))
            {
                var name = System.IO.Path.GetFileName(sub);
                if (Hidden(sub, name)) continue;
                Add(sub, name);
                if (list.Count >= MaxScripts) break;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return list;

        void Add(string dir, string group)
        {
            foreach (var f in Directory.EnumerateFiles(dir).OrderBy(f => f, StringComparer.CurrentCultureIgnoreCase))
            {
                var name = System.IO.Path.GetFileName(f);
                if (Hidden(f, name) || !IsScript(f)) continue;
                list.Add(new ScriptEntry(f, System.IO.Path.GetFileNameWithoutExtension(f), group));
                if (list.Count >= MaxScripts) return;
            }
        }
    }

    private static bool Hidden(string path, string name)
    {
        if (name.StartsWith('_') || name.StartsWith('.')) return true;
        try { return (File.GetAttributes(path) & (FileAttributes.Hidden | FileAttributes.System)) != 0; }
        catch { return true; }
    }

    public static bool IsScript(string path)
        => CommandRunner.RunnableExtensions.Contains(System.IO.Path.GetExtension(path), StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// 臨時的一步流程：執行這個腳本（在腳本所在的資料夾），後面接上 <paramref name="args"/>（例如 <c>{files}</c>）。
    /// id 由路徑決定，同一個腳本每次都是同一份工作。
    /// </summary>
    public static FlowDefinition? FlowFor(string path, string? args = null)
    {
        if (CommandRunner.ForFile(path) is not { } command) return null;
        return new FlowDefinition
        {
            Id = "script-" + Hash(path.ToUpperInvariant()),
            Name = System.IO.Path.GetFileNameWithoutExtension(path),
            Steps =
            {
                new FlowStep
                {
                    Name = System.IO.Path.GetFileName(path),
                    Command = string.IsNullOrWhiteSpace(args) ? command : command + " " + args.Trim(),
                    Folder = System.IO.Path.GetDirectoryName(path),
                    TimeoutMinutes = 0,
                },
            },
        };
    }

    private static string Hash(string s)
    {
        ulong h = 14695981039346656037UL;
        foreach (var b in Encoding.UTF8.GetBytes(s))
        {
            h ^= b;
            h *= 1099511628211UL;
        }
        return h.ToString("x10", CultureInfo.InvariantCulture)[..10];
    }
}
