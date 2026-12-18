using System.Diagnostics;
using DesktopPet.App.Platform;
using DesktopPet.App.UI;
using DesktopPet.Core;
using DesktopPet.Core.Features;

namespace DesktopPet.App;

/// <summary>
/// 寵物的實用功能：搜尋檔案、把檔案拖給寵物（交給流程處理，見 PetApp.Flows.cs）。
/// 住在資料夾裡的寵物：搜尋只針對那個資料夾。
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

    // ───────── 把檔案拖給寵物 ─────────

    private void OnFilesDragHover(PetHost host, bool hovering)
    {
        host.Pet.SetAttention(hovering && host.CanAcceptDrop());
    }

    private void OnFilesDropped(PetHost host, string[] files)
    {
        host.Pet.SetAttention(false);
        if (!host.CanAcceptDrop() || files.Length == 0) return;
        GiveFiles(host, files);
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

    /// <summary>
    /// 功能視窗開著時，維持在置頂的寵物上面（寵物每幾秒會重新置頂）。
    /// 寵物平常在桌面這一層時，只有小卡（在叫你的寵物旁邊）與搜尋（點別的地方就關掉）需要；管理流程是一般的視窗。
    /// 開著對話框（修改流程、確認、選檔案…）時不動：不然功能視窗會一直跑到對話框上面，對話框就沒辦法操作。
    /// </summary>
    private void KeepFeatureWindowsOnTop()
    {
        if (DialogInFront()) return;
        var windows = _settings.AlwaysOnTop ? new Form?[] { _search, _card, _flowManager } : new Form?[] { _search, _card };
        foreach (var f in windows)
            if (f is { IsDisposed: false, Visible: true } && Native.IsWindowEnabled(f.Handle))
                Native.SetWindowPos(f.Handle, Native.HWND_TOPMOST, 0, 0, 0, 0,
                    Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE | Native.SWP_NOOWNERZORDER);
    }

    /// <summary>管理流程：寵物永遠在最上層時才需要置頂（不然會被寵物擋住），平常是一般的視窗。</summary>
    private void ApplyFeatureWindowLayer()
    {
        if (_flowManager is { IsDisposed: false } m && m.TopMost != _settings.AlwaysOnTop) m.TopMost = _settings.AlwaysOnTop;
    }

    /// <summary>
    /// 自己開的對話框在最前面：ShowDialog 的視窗，或是 MessageBox、選檔案這種不是 Form 的視窗
    /// （寵物、對話泡泡、功能視窗都是 Form）。
    /// </summary>
    private static bool DialogInFront()
    {
        foreach (Form f in Application.OpenForms)
            if (f is { Modal: true, Visible: true }) return true;
        var fg = Native.GetForegroundWindow();
        if (fg == IntPtr.Zero) return false;
        Native.GetWindowThreadProcessId(fg, out uint pid);
        return pid == (uint)Environment.ProcessId && Control.FromHandle(fg) == null;
    }

    /// <summary>從功能視窗（例如管理流程）開的對話框，掛在它底下：永遠在它上面。</summary>
    private Form? DialogOwner
    {
        get
        {
            var active = Form.ActiveForm;
            return active != null && (active == _flowManager || active == _search || active == _card) ? active : null;
        }
    }

    private void ShutdownFeatures()
    {
        _featureCancel.Cancel();
        _search?.Close();
        _processes?.Close();
    }
}
