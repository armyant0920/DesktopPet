using System.Diagnostics;
using DesktopPet.App.Platform;
using DesktopPet.App.UI;
using DesktopPet.Core;
using DesktopPet.Core.Features;

namespace DesktopPet.App;

/// <summary>
/// 寵物的實用功能：搜尋檔案、整理桌面、把檔案拖給寵物收納、復原。
/// 住在資料夾裡的寵物：搜尋、整理、收納都只針對那個資料夾。
/// </summary>
internal sealed partial class PetApp
{
    private readonly FileIndex _index = new();
    /// <summary>住在資料夾裡的寵物用的索引（每個資料夾一份）。</summary>
    private readonly Dictionary<string, FileIndex> _folderIndexes = new(StringComparer.OrdinalIgnoreCase);
    private readonly CancellationTokenSource _featureCancel = new();
    private SearchWindow? _search;
    /// <summary>目前搜尋視窗的範圍（null = 所有常用資料夾）。</summary>
    private string? _searchScope;
    private OrganizeDialog? _organize;
    private bool _moving;

    /// <summary>整理後的根資料夾：相對路徑 = 放在桌面上。</summary>
    private string OrganizeRoot
    {
        get
        {
            var f = Environment.ExpandEnvironmentVariables(_settings.Features.OrganizeFolder ?? "");
            if (string.IsNullOrWhiteSpace(f)) f = "桌面收納";
            return Path.GetFullPath(Path.IsPathRooted(f) ? f : Path.Combine(KnownFolders.Desktop, f));
        }
    }

    private IEnumerable<string> SearchRoots()
        => KnownFolders.SearchRoots().Concat(_settings.Features.SearchFolders.Select(Environment.ExpandEnvironmentVariables));

    // ───────── 搜尋 ─────────

    /// <summary>需要時在背景（低優先權）重建檔名索引。</summary>
    private void RefreshIndex(bool force = false)
    {
        BuildIndex(_index, SearchRoots().ToList(), force);
        foreach (var (folder, index) in _folderIndexes) BuildIndex(index, new List<string> { folder }, force);
    }

    private FileIndex FolderIndex(string folder)
    {
        if (!_folderIndexes.TryGetValue(folder, out var index)) _folderIndexes[folder] = index = new FileIndex();
        BuildIndex(index, new List<string> { folder }, force: false);
        return index;
    }

    private void BuildIndex(FileIndex index, List<string> roots, bool force)
    {
        if (index.IsBuilding) return;
        if (!force && index.Count > 0 && DateTime.Now - index.BuiltAt < TimeSpan.FromMinutes(2)) return;
        var token = _featureCancel.Token;
        var thread = new Thread(() =>
        {
            var sw = Stopwatch.StartNew();
            try
            {
                if (index.Build(roots, token))
                    Log.Info($"檔案索引完成（{string.Join("、", roots.Take(2))}{(roots.Count > 2 ? "…" : "")}）：{index.Count:N0} 個項目，{sw.ElapsedMilliseconds} ms");
            }
            catch (OperationCanceledException) { return; }
            catch (Exception ex) { Log.Error("建立檔案索引失敗", ex); }
            _ui.Post(_ => { if (!_disposed) _search?.IndexUpdated(); }, null);
        })
        {
            IsBackground = true,
            Priority = ThreadPriority.BelowNormal,
            Name = "DesktopPet.FileIndex",
        };
        thread.Start();
    }

    /// <param name="folder">只在這個資料夾裡找（住在資料夾裡的寵物）；null = 所有常用資料夾。</param>
    public void ShowSearch(PetHost? near = null, string? folder = null)
    {
        if (_search is { IsDisposed: false })
        {
            if (string.Equals(_searchScope, folder, StringComparison.OrdinalIgnoreCase))
            {
                _search.Activate();
                return;
            }
            _search.Close();
        }
        FileIndex index;
        if (folder != null) index = FolderIndex(folder);
        else
        {
            index = _index;
            RefreshIndex();
        }
        // 寵物隱藏時也能搜尋：視窗出現在滑鼠附近，寵物不出來
        var host = _shown ? near ?? NearestPet(CursorPos()) : null;
        if (host is { Away: true }) host = null;
        var w = folder == null ? new SearchWindow(index) : new SearchWindow(index, $"在「{FolderName(folder)}」裡找檔案", folder);
        _searchScope = folder;
        w.PlaceNear(host != null ? ToRect(host.Pet.BodyRect) : new Rectangle(Control.MousePosition, Size.Empty));
        w.Opened += _ => host?.Pet.React("found", "sparkle", "happy");
        w.FormClosed += (_, _) => { if (_search == w) _search = null; };
        _search = w;
        host?.Pet.React("search", "exclaim", "idle_look");
        w.Show();
        Native.SetForegroundWindow(w.Handle);
    }

    // ───────── 整理桌面 ─────────

    /// <param name="folder">就地整理這個資料夾（住在資料夾裡的寵物）；null = 整理桌面。</param>
    public void ShowOrganize(string? folder = null, PetHost? host = null)
    {
        if (_organize is { IsDisposed: false })
        {
            _organize.Activate();
            return;
        }
        if (_moving)
        {
            ShowBalloon("還在搬檔案", "上一次整理還沒完成，請稍等一下。");
            return;
        }
        if (folder != null && !Directory.Exists(folder))
        {
            ShowBalloon("找不到資料夾", folder, ToolTipIcon.Warning);
            return;
        }
        var source = folder ?? KnownFolders.Desktop;
        string scope = folder == null ? "桌面" : $"「{FolderName(folder)}」";
        // 資料夾裡的整理：分類資料夾直接建在同一個資料夾裡；預設不動子資料夾和捷徑
        var dlg = folder == null
            ? new OrganizeDialog(source, OrganizeRoot, _settings.Features.IncludeFolders, _settings.Features.IncludeShortcuts,
                o => Organizer.PlanFolder(source, o))
            : new OrganizeDialog(source, folder, false, false, o => Organizer.PlanFolder(source, o), scope);
        dlg.Confirmed += (moves, o) =>
        {
            if (folder == null)
            {
                _settings.Features.IncludeFolders = o.IncludeFolders;
                _settings.Features.IncludeShortcuts = o.IncludeShortcuts;
                _settings.Save();
            }
            var who = host is { Away: false } ? host : _shown ? NearestPet(CursorPos()) : null;
            RunMoves(moves, "整理" + scope, o.TargetRoot, who);
        };
        dlg.FormClosed += (_, _) => { if (_organize == dlg) _organize = null; };
        _organize = dlg;
        dlg.Show();
        Native.SetForegroundWindow(dlg.Handle);
    }

    /// <summary>在背景搬檔案（跨磁碟時可能要一點時間），完成後存紀錄、通知、寵物開心一下。</summary>
    private void RunMoves(List<PlannedMove> plan, string title, string targetRoot, PetHost? host)
    {
        if (plan.Count == 0) return;
        _moving = true;
        Task.Run(() => Organizer.Execute(plan, title, targetRoot)).ContinueWith(t => _ui.Post(_ =>
        {
            _moving = false;
            if (_disposed) return;
            if (t.IsFaulted)
            {
                Log.Error("整理失敗", t.Exception!.GetBaseException());
                ShowBalloon("整理失敗", t.Exception!.GetBaseException().Message, ToolTipIcon.Error);
                return;
            }
            var j = t.Result;
            if (j.Moves.Count > 0)
            {
                try { j.Save(Path.Combine(AppPaths.OrganizeHistory, $"{j.Time:yyyyMMdd-HHmmss-fff}.json")); }
                catch (Exception ex) { Log.Error("整理紀錄寫入失敗", ex); }
            }
            foreach (var m in j.Moves) Log.Info($"{title}：{m.From} → {m.To}");
            foreach (var f in j.Failed) Log.Warn($"{title}失敗：{f.Path}（{f.Reason}）");

            var summary = SummarizeMoves(j);
            if (j.Moves.Count > 0)
            {
                ShowBalloon(title + "完成", summary + "\n點系統匣選單「復原上次整理」可以放回原位。");
                host?.Pet.React("organized", "heart", "happy");
            }
            else
            {
                ShowBalloon(title, summary, ToolTipIcon.Warning);
                host?.Pet.React("organize_failed", null, "dizzy");
            }
            RefreshIndex(force: true);
        }, null));
    }

    private static string SummarizeMoves(MoveJournal j)
    {
        var parts = new List<string>();
        if (j.Moves.Count > 0)
        {
            var byCat = j.Moves.GroupBy(m => Path.GetFileName(Path.GetDirectoryName(m.To)) ?? "")
                .Select(g => $"{g.Key} {g.Count()}");
            parts.Add($"移動了 {j.Moves.Count} 個項目（{string.Join("、", byCat)}）");
        }
        if (j.Failed.Count > 0)
            parts.Add($"{j.Failed.Count} 個無法移動：{string.Join("、", j.Failed.Take(3).Select(f => $"{Path.GetFileName(f.Path)}（{f.Reason}）"))}"
                + (j.Failed.Count > 3 ? "…" : ""));
        return parts.Count > 0 ? string.Join("\n", parts) : "沒有需要移動的檔案。";
    }

    public void UndoLastOrganize()
    {
        if (_moving)
        {
            ShowBalloon("還在搬檔案", "請等目前的整理完成再復原。");
            return;
        }
        var j = MoveJournal.Latest(AppPaths.OrganizeHistory);
        if (j == null)
        {
            ShowBalloon("沒有可以復原的整理", "目前沒有還沒復原的整理紀錄。");
            return;
        }
        var answer = AskTopmost(
            $"要把「{j.Title}」（{j.Time:M/d HH:mm}）搬動的 {j.Moves.Count} 個項目放回原來的位置嗎？",
            "復原整理", MessageBoxButtons.YesNo, MessageBoxIcon.Question);
        if (answer != DialogResult.Yes) return;
        _moving = true;
        Task.Run(() => Organizer.Undo(j)).ContinueWith(t => _ui.Post(_ =>
        {
            _moving = false;
            if (_disposed) return;
            if (t.IsFaulted)
            {
                Log.Error("復原失敗", t.Exception!.GetBaseException());
                ShowBalloon("復原失敗", t.Exception!.GetBaseException().Message, ToolTipIcon.Error);
                return;
            }
            var r = t.Result;
            foreach (var f in r.Failed) Log.Warn($"復原失敗：{f.Path}（{f.Reason}）");
            var text = $"放回了 {r.Restored} 個項目。";
            if (r.Failed.Count > 0)
                text += $"\n{r.Failed.Count} 個無法放回：{string.Join("、", r.Failed.Take(3).Select(f => $"{Path.GetFileName(f.Path)}（{f.Reason}）"))}";
            ShowBalloon("復原完成", text, r.Failed.Count > 0 ? ToolTipIcon.Warning : ToolTipIcon.Info);
            RefreshIndex(force: true);
        }, null));
    }

    private bool CanUndo() => !_moving && MoveJournal.Latest(AppPaths.OrganizeHistory) != null;

    public void OpenOrganizeFolder()
    {
        var root = OrganizeRoot;
        if (!Directory.Exists(root))
        {
            ShowBalloon("還沒有收納資料夾", $"整理過一次之後就會出現在：\n{root}");
            return;
        }
        OpenPath(root);
    }

    // ───────── 把檔案拖給寵物 ─────────

    private void OnFilesDragHover(PetHost host, bool hovering)
    {
        host.Pet.SetAttention(hovering && host.CanAcceptDrop());
    }

    private void OnFilesDropped(PetHost host, string[] files)
    {
        host.Pet.SetAttention(false);
        if (!host.CanAcceptDrop() || files.Length == 0) return;
        if (_moving)
        {
            host.Pet.React("busy", null, "shake");
            ShowBalloon("還在搬檔案", "上一批還沒搬完，等一下再拖給我。");
            return;
        }
        // 住在資料夾裡的寵物：收進牠的資料夾（依類型分好）
        var home = host.Pet.IsResident && Directory.Exists(host.Entry.Home) ? host.Entry.Home! : null;
        var o = new OrganizeOptions { TargetRoot = home ?? OrganizeRoot, IncludeFolders = true, IncludeShortcuts = true };
        List<PlannedMove> plan;
        try { plan = Organizer.PlanItems(files, o); }
        catch (Exception ex)
        {
            Log.Error("規劃收納失敗", ex);
            return;
        }
        if (plan.Count == 0)
        {
            host.Pet.React("already_tidy", null, "shake");
            ShowBalloon(host.Pet.Def.Name, "這些檔案已經收好了。");
            return;
        }
        host.Pet.React("catch", null, "happy");
        RunMoves(plan, home != null ? $"{host.Pet.Def.Name}收進「{FolderName(home)}」" : $"{host.Pet.Def.Name}收納", o.TargetRoot, host);
    }

    // ───────── 小工具 ─────────

    private PetHost? NearestPet(Vec2 p)
        => _pets.Count == 0 ? null : _pets.MinBy(h => (h.Pet.Pos - p).Length);

    private static Rectangle ToRect(RectD r)
        => Rectangle.FromLTRB((int)r.Left, (int)r.Top, (int)Math.Ceiling(r.Right), (int)Math.Ceiling(r.Bottom));

    /// <summary>總是在最上層的訊息框（寵物視窗不會取得焦點，沒有擁有者的訊息框容易被蓋住）。</summary>
    private static DialogResult AskTopmost(string text, string caption, MessageBoxButtons buttons, MessageBoxIcon icon)
    {
        using var owner = new Form
        {
            TopMost = true,
            ShowInTaskbar = false,
            FormBorderStyle = FormBorderStyle.None,
            StartPosition = FormStartPosition.Manual,
            Location = new Point(-32000, -32000),
            Size = new Size(1, 1),
        };
        owner.Show();
        Native.SetForegroundWindow(owner.Handle);
        return MessageBox.Show(owner, text, caption, buttons, icon);
    }

    /// <summary>功能視窗開著時，維持在寵物上面（寵物每幾秒會重新置頂）。</summary>
    private void KeepFeatureWindowsOnTop()
    {
        foreach (var f in new Form?[] { _search, _organize, _card })
            if (f is { IsDisposed: false, Visible: true })
                Native.SetWindowPos(f.Handle, Native.HWND_TOPMOST, 0, 0, 0, 0,
                    Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE | Native.SWP_NOOWNERZORDER);
    }

    private void ShutdownFeatures()
    {
        _featureCancel.Cancel();
        _search?.Close();
        _organize?.Close();
    }
}
