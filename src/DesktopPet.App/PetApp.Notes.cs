using System.Text.Json.Nodes;
using DesktopPet.App.Platform;
using DesktopPet.App.UI;
using DesktopPet.Core.Features.Jobs;
using DesktopPet.Core.Features.Notes;
using DesktopPet.Core.Features.Panel;

namespace DesktopPet.App;

/// <summary>
/// 便利貼與提醒：控制面板的「便利貼」分頁、寵物右鍵「記一下…」、貼在桌面上的便利貼（<see cref="StickyNote"/>）。
/// 時間到了交給 <see cref="JobBoard"/>（<see cref="JobKind.Reminder"/>）讓寵物叫你，小卡上可以按完成、等一下再提醒。
/// 判斷都在 Core 的 <c>Features/Notes/</c>：什麼時候叫 <see cref="NoteSchedule"/>、從文字抓時間 <see cref="QuickTime"/>、存檔 <see cref="NoteStore"/>。
/// 存在 %APPDATA%\DesktopPet\notes.json。
/// </summary>
internal sealed partial class PetApp
{
    private static string NotesFile => Path.Combine(AppPaths.RoamingData, "notes.json");
    private List<Note> _notes = new();
    private readonly Dictionary<string, StickyNote> _stickies = new();
    /// <summary>剛刪除的便利貼（控制面板可以按「復原」；一陣子之後就不能復原了）。</summary>
    private (Note Note, int Index, DateTime At)? _noteUndo;
    private const double NoteUndoSeconds = 20;
    /// <summary>正在用「記一下…」幫你記的寵物（牠停下來等）。</summary>
    private PetHost? _noteInputHost;

    internal const string NoteDoneLabel = "完成";
    internal const string NoteOkLabel = "知道了";
    internal const string Snooze10Label = "10 分鐘後再提醒";
    internal const string Snooze60Label = "1 小時後再提醒";
    internal const string OpenNoteLabel = "打開便利貼";

    private static string NoteKey(Note n) => "note:" + n.Id;
    private Note? NoteOf(string id) => _notes.FirstOrDefault(n => n.Id == id);
    private Note? NoteOfJob(Job job) => job.Kind == JobKind.Reminder && job.Key.StartsWith("note:", StringComparison.Ordinal) ? NoteOf(job.Key[5..]) : null;

    // ───────── 讀寫 ─────────

    private void StartNotes()
    {
        try
        {
            _notes = NoteStore.Load(NotesFile);
        }
        catch (Exception ex)
        {
            // 看不懂的檔案先備份起來，不要蓋掉
            _notes = new();
            try { File.Copy(NotesFile, NotesFile + $".bad-{DateTime.Now:yyyyMMdd-HHmmss}", overwrite: false); }
            catch (Exception copy) { Log.Error("備份便利貼", copy); }
            Log.Warn($"便利貼的檔案看不懂（已備份成 notes.json.bad-…）：{ex.Message}");
            ShowBalloon("便利貼讀不出來", "notes.json 的格式有問題，已經備份成 notes.json.bad-…。", ToolTipIcon.Warning);
        }
        if (_notes.Count > 0) Log.Info($"便利貼：{_notes.Count} 張（{_notes.Count(n => n.Due != null && !n.Done)} 張有提醒、{_notes.Count(n => n.Sticky != null && !n.Done)} 張貼在桌面）");
        SyncStickies();
    }

    private void SaveNotes()
    {
        try { NoteStore.Save(NotesFile, _notes); }
        catch (Exception ex) { Log.Error("儲存便利貼", ex); }
    }

    /// <summary>便利貼改了：存檔、更新桌面上的便利貼與面板。</summary>
    private void NotesChanged()
    {
        SaveNotes();
        SyncStickies();
        if (PanelVisible) PushPanel(force: false);
    }

    private void ShutdownNotes()
    {
        foreach (var s in _stickies.Values) s.Flush();
        foreach (var s in _stickies.Values.ToList()) s.Dispose();
        _stickies.Clear();
    }

    // ───────── 每秒 ─────────

    private void NotesTick()
    {
        var now = DateTime.Now;
        foreach (var n in _notes.ToList())
            if (NoteSchedule.ShouldFire(n, now)) FireNote(n, now);
        if (_noteUndo is { } u && (now - u.At).TotalSeconds > NoteUndoSeconds) _noteUndo = null;
        foreach (var n in _notes)
            if (_stickies.TryGetValue(n.Id, out var s))
            {
                s.Apply(n, NoteSchedule.Describe(n, now), NoteSchedule.Overdue(n, now));
                KeepStickyDown(s);
            }
    }

    /// <summary>時間到了：交給寵物叫你。</summary>
    private void FireNote(Note n, DateTime now)
    {
        bool snoozed = n.Snooze is { } s && s <= now;
        var due = n.Due;
        NoteSchedule.MarkFired(n, now);
        SaveNotes();
        Log.Info($"便利貼提醒：{n.FirstLine(40)}" + (snoozed ? "（再提醒）" : due is { } d && now - d > TimeSpan.FromMinutes(5) ? $"（補叫：原本是 {d:MM/dd HH:mm}）" : ""));
        _jobs.Apply(new JobSignal(NoteKey(n), JobKind.Reminder, JobState.NeedsYou)
        {
            Title = "提醒：" + n.FirstLine(30),
            Text = n.FirstLine(80),
            Detail = n.Text + (NoteSchedule.Describe(n, now) is { } when ? "\n\n" + when : ""),
            Pet = n.Pet ?? "",
        });
        if (PanelVisible) PushPanel(force: false);
    }

    // ───────── 新增、修改 ─────────

    /// <summary>新增一張便利貼。<paramref name="findTime"/> = 從文字抓提醒時間。</summary>
    private Note? AddNote(string text, bool findTime, bool stick, PetHost? by)
    {
        text = text.Replace("\r\n", "\n").Trim();
        if (text.Length == 0) return null;
        if (text.Length > NoteStore.MaxText) text = text[..NoteStore.MaxText];
        var now = DateTime.Now;
        var n = new Note { Text = text, Created = now, Updated = now, Pet = by?.Pet.Def.Id };
        if (findTime && QuickTime.Parse(text, now) is { } q)
        {
            n.Text = q.Text;
            NoteSchedule.SetDue(n, q.Due, q.Repeat, now);
        }
        if (stick) n.Sticky = NewStickyPlace();
        _notes.Add(n);
        Log.Info($"便利貼：新增「{n.FirstLine(40)}」" + (n.Due is { } d ? $"，{NoteSchedule.Describe(n, now)} 提醒" : ""));
        by?.Pet.React("note", "sparkle", "happy");
        NotesChanged();
        if (stick && _stickies.TryGetValue(n.Id, out var s)) s.FocusText();
        return n;
    }

    private void SetNoteText(Note n, string text)
    {
        text = text.Replace("\r\n", "\n");
        if (text.Length > NoteStore.MaxText) text = text[..NoteStore.MaxText];
        if (n.Text == text) return;
        n.Text = text;
        n.Updated = DateTime.Now;
        NotesChanged();
    }

    private void CompleteNote(Note n)
    {
        NoteSchedule.Complete(n, DateTime.Now);
        _jobs.Remove(NoteKey(n));
        if (n.Done) Log.Info($"便利貼：完成「{n.FirstLine(40)}」");
        NotesChanged();
    }

    private void ReopenNote(Note n)
    {
        NoteSchedule.Reopen(n, DateTime.Now);
        NotesChanged();
    }

    private void SetNoteDue(Note n, DateTime? due, NoteRepeat repeat)
    {
        NoteSchedule.SetDue(n, due, repeat, DateTime.Now);
        _jobs.Remove(NoteKey(n)); // 原本的「時間到了」已經不算了
        NotesChanged();
    }

    private void SnoozeNote(Note n, int minutes)
    {
        NoteSchedule.SnoozeUntil(n, NoteSchedule.Trim(DateTime.Now.AddMinutes(minutes)));
        _jobs.Remove(NoteKey(n));
        NotesChanged();
    }

    private void DeleteNote(Note n)
    {
        int i = _notes.IndexOf(n);
        if (i < 0) return;
        _notes.RemoveAt(i);
        _jobs.Remove(NoteKey(n));
        _noteUndo = (n, i, DateTime.Now);
        Log.Info($"便利貼：刪除「{n.FirstLine(40)}」");
        NotesChanged();
    }

    private void UndoDeleteNote()
    {
        if (_noteUndo is not { } u) return;
        _noteUndo = null;
        _notes.Insert(Math.Clamp(u.Index, 0, _notes.Count), u.Note);
        Log.Info($"便利貼：復原「{u.Note.FirstLine(40)}」");
        NotesChanged();
    }

    private void StickNote(Note n, bool on)
    {
        if (on == (n.Sticky != null)) return;
        n.Sticky = on ? NewStickyPlace() : null;
        if (on && n.Done) NoteSchedule.Reopen(n, DateTime.Now);
        NotesChanged();
    }

    private void EditNoteDue(Note n)
    {
        using var dlg = new NoteTimeDialog(n.FirstLine(20), n.Due, n.Repeat);
        if (dlg.ShowDialog() != DialogResult.OK) return;
        if (dlg.Clear) SetNoteDue(n, null, NoteRepeat.None);
        else SetNoteDue(n, dlg.Due, dlg.Repeat);
    }

    // ───────── 記一下（寵物右鍵） ─────────

    private void ShowNoteInput(PetHost? h)
    {
        using var dlg = new NoteInputDialog(h?.Pet.Def.Name ?? "寵物");
        var at = h != null ? new Point((int)h.Pet.Pos.X, (int)(h.Pet.BodyRect.Top - 8 * h.Pet.Scale)) : Control.MousePosition;
        dlg.PlaceNear(at);
        _noteInputHost = h;
        try
        {
            if (dlg.ShowDialog() != DialogResult.OK) return;
            AddNote(dlg.NoteText, findTime: !dlg.NoTime, stick: dlg.Stick, by: h);
        }
        finally { _noteInputHost = null; }
    }

    /// <summary>打開控制面板的便利貼分頁（<paramref name="id"/> = 捲到這一張）。面板不能用時改成把它貼到桌面。</summary>
    private void ShowNotesPanel(string? id)
    {
        if (_panelBroken != null || ControlPanel.RuntimeMissing() != null)
        {
            if (id != null && NoteOf(id) is { } n)
            {
                StickNote(n, true);
                if (_stickies.TryGetValue(n.Id, out var s)) s.FocusText();
            }
            else ShowNoteInput(null);
            return;
        }
        ShowPanel();
        var msg = new JsonObject { ["type"] = "show", ["tab"] = "notes" };
        if (id != null) msg["note"] = id;
        _panel?.Post(msg.ToJsonString());
    }

    // ───────── 小卡（提醒） ─────────

    private static string? NoteHint(string label) => label switch
    {
        NoteDoneLabel => "打勾完成，不會再提醒。",
        NoteOkLabel => "這一次好了。重複的提醒到下一次的時間會再叫你。",
        Snooze10Label or Snooze60Label => "先收起來，到時候寵物再叫你一次。",
        OpenNoteLabel => "在控制面板的「便利貼」分頁看這一張、改內容或提醒時間。",
        _ => null,
    };

    private void AddReminderActions(Job job, List<(string, Action)> list)
    {
        void Hide() => _card?.Hide();
        if (NoteOfJob(job) is not { } n)
        {
            list.Add((RemoveJob, () => { _jobs.Remove(job.Key); Hide(); }));
            return;
        }
        if (n.Repeat == NoteRepeat.None) list.Insert(0, (NoteDoneLabel, () => { CompleteNote(n); Hide(); }));
        else list.Insert(0, (NoteOkLabel, () => { CompleteNote(n); Hide(); }));
        list.Add((Snooze10Label, () => { SnoozeNote(n, 10); Hide(); }));
        list.Add((Snooze60Label, () => { SnoozeNote(n, 60); Hide(); }));
        list.Add((OpenNoteLabel, () => { Hide(); ShowNotesPanel(n.Id); }));
    }

    // ───────── 控制面板 ─────────

    private JsonObject NotesPanelState()
    {
        var now = DateTime.Now;
        var list = new JsonArray();
        int done = 0;
        foreach (var n in NoteSchedule.Order(_notes))
        {
            if (n.Done && ++done > 30) break;
            var pet = n.Pet != null ? _library.Get(n.Pet)?.Name : null;
            list.Add(PanelProtocol.NoteJson(n, now, pet, _jobs.Get(NoteKey(n)) is { Pending: true }));
        }
        var o = new JsonObject { ["list"] = list, ["doneCount"] = _notes.Count(n => n.Done) };
        if (_noteUndo is { } u) o["undo"] = u.Note.FirstLine(24);
        return o;
    }

    /// <summary>面板的便利貼要求（名字都是 note 開頭）。</summary>
    private void DoNoteCommand(PanelCommand c)
    {
        var n = c.Key != null ? NoteOf(c.Key) : null;
        switch (c.Name)
        {
            case "noteAdd" when c.Arg != null:
                AddNote(c.Arg, findTime: true, stick: c.Key == "stick", by: null);
                break;
            case "notePreview":
            {
                var q = QuickTime.Parse(c.Arg, DateTime.Now);
                var msg = new JsonObject
                {
                    ["type"] = "notePreview",
                    ["text"] = q == null ? "" : $"⏰ {QuickTime.Describe(q, DateTime.Now)} 提醒：{q.Text}",
                };
                _panel?.Post(msg.ToJsonString());
                break;
            }
            case "noteUndo":
                UndoDeleteNote();
                break;
            case "noteText" when n != null && c.Arg != null:
                SetNoteText(n, c.Arg);
                break;
            case "noteDone" when n != null:
                if (c.Arg == "off") ReopenNote(n);
                else CompleteNote(n);
                break;
            case "noteDue" when n != null && PanelProtocol.ParseDue(c.Arg) is { } due:
                SetNoteDue(n, due.Due, due.Repeat);
                break;
            case "noteStick" when n != null:
                StickNote(n, c.Arg != "off");
                break;
            case "noteColor" when n != null && NoteColors.All.Any(x => x.Name == c.Arg):
                n.Color = c.Arg;
                NotesChanged();
                break;
            case "noteDelete" when n != null:
                DeleteNote(n);
                break;
        }
    }

    // ───────── 桌面上的便利貼 ─────────

    /// <summary>新的便利貼放在主螢幕右上，一張一張錯開。</summary>
    private NoteSticky NewStickyPlace()
    {
        var wa = Screen.PrimaryScreen!.WorkingArea;
        double dpi = PrimaryDpiScale();
        int w = (int)(230 * dpi), h = (int)(170 * dpi), step = (int)(26 * dpi);
        int k = _notes.Count(x => x.Sticky != null && !x.Done) % 8;
        return new NoteSticky { X = wa.Right - w - (int)(48 * dpi) - k * step, Y = wa.Top + (int)(64 * dpi) + k * step, Width = w, Height = h };
    }

    /// <summary>桌面上的便利貼跟著資料：貼著、沒完成的才顯示。</summary>
    private void SyncStickies()
    {
        var now = DateTime.Now;
        var want = _notes.Where(n => n.Sticky != null && !n.Done).ToDictionary(n => n.Id);
        foreach (var id in _stickies.Keys.Where(id => !want.ContainsKey(id)).ToList())
        {
            var s = _stickies[id];
            _stickies.Remove(id);
            s.Flush();
            s.Dispose();
        }
        foreach (var n in want.Values)
        {
            if (!_stickies.TryGetValue(n.Id, out var s))
            {
                s = CreateSticky(n);
                _stickies[n.Id] = s;
            }
            s.Apply(n, NoteSchedule.Describe(n, now), NoteSchedule.Overdue(n, now));
        }
    }

    private StickyNote CreateSticky(Note n)
    {
        var place = n.Sticky!;
        var r = new Rectangle(place.X, place.Y, place.Width, place.Height);
        // 原本的螢幕不見了（拔掉外接螢幕）：放回主螢幕
        if (!Screen.AllScreens.Any(sc => Rectangle.Intersect(sc.WorkingArea, r) is { Width: >= 60, Height: >= 40 }))
        {
            var p = NewStickyPlace();
            r = new Rectangle(p.X, p.Y, place.Width, place.Height);
            place.X = r.X;
            place.Y = r.Y;
        }
        var s = new StickyNote(n.Id) { Bounds = r };
        s.TextEdited += (sticky, text) => { if (NoteOf(sticky.NoteId) is { } note) SetNoteText(note, text); };
        s.Moved += sticky =>
        {
            if (NoteOf(sticky.NoteId) is not { Sticky: { } at }) return;
            var b = sticky.Bounds;
            (at.X, at.Y, at.Width, at.Height) = (b.X, b.Y, b.Width, b.Height);
            SaveNotes();
        };
        s.Unfocused += KeepStickyDown;
        // 等按鈕、選單的事件跑完再做：完成、收回會把這張便利貼的視窗關掉
        s.Command += (sticky, cmd) => _ui.Post(_ => { if (!_disposed) OnStickyCommand(sticky, cmd); }, null);
        s.Apply(n, NoteSchedule.Describe(n, DateTime.Now), NoteSchedule.Overdue(n, DateTime.Now));
        s.Show();
        KeepStickyDown(s);
        return s;
    }

    private void OnStickyCommand(StickyNote s, string cmd)
    {
        if (NoteOf(s.NoteId) is not { } n) return;
        try
        {
            switch (cmd)
            {
                case "done": CompleteNote(n); break;
                case "unstick": StickNote(n, false); break;
                case "due": EditNoteDue(n); break;
                case "panel": ShowNotesPanel(n.Id); break;
                case "ontop":
                    if (n.Sticky != null) n.Sticky.OnTop = !n.Sticky.OnTop;
                    NotesChanged();
                    break;
                case "delete":
                    if (MessageBox.Show(s, $"刪除這張便利貼？\n\n{n.FirstLine(60)}", "便利貼", MessageBoxButtons.OKCancel, MessageBoxIcon.Question) == DialogResult.OK)
                        DeleteNote(n);
                    break;
                default:
                    if (cmd.StartsWith("color:", StringComparison.Ordinal))
                    {
                        n.Color = cmd[6..];
                        NotesChanged();
                    }
                    break;
            }
        }
        catch (Exception ex) { Log.Error("便利貼：" + cmd, ex); }
    }

    /// <summary>
    /// 便利貼平常待在桌面這一層（和寵物一樣，你在用的視窗都在它前面）。你正在用它、或設了「放在所有視窗前面」時不動。
    /// </summary>
    private void KeepStickyDown(StickyNote s)
    {
        if (s.IsDisposed || !s.IsHandleCreated || !s.Visible || s.OnTop) return;
        if (Native.GetForegroundWindow() == s.Handle || s.ContainsFocus) return;
        var below = DesktopHost(_clock.Elapsed.TotalSeconds);
        if (below == IntPtr.Zero) return;
        ZOrder.KeepAbove(s.Handle, below, _petHandles);
    }
}
