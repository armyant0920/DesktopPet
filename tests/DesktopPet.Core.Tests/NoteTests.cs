using DesktopPet.Core.Features.Jobs;
using DesktopPet.Core.Features.Notes;
using Xunit;

namespace DesktopPet.Core.Tests;

public class NoteTests
{
    // 2026/12/22 是星期二
    private static readonly DateTime Now = new(2026, 12, 22, 10, 0, 0);

    private static DateTime D(int m, int d, int h, int min = 0, int y = 2026) => new(y, m, d, h, min, 0);

    // ───────── 從文字抓時間 ─────────

    [Theory]
    [InlineData("30 分鐘後 開會", "開會", 2026, 12, 22, 10, 30)]
    [InlineData("半小時後泡麵好了", "泡麵好了", 2026, 12, 22, 10, 30)]
    [InlineData("一個半小時後 出門", "出門", 2026, 12, 22, 11, 30)]
    [InlineData("2 小時後", "2 小時後", 2026, 12, 22, 12, 0)]
    [InlineData("3天後 回覆客戶", "回覆客戶", 2026, 12, 25, 10, 0)]
    [InlineData("明天下午三點半 交報表", "交報表", 2026, 12, 23, 15, 30)]
    [InlineData("明天 9 點 交報表", "交報表", 2026, 12, 23, 9, 0)]
    [InlineData("明天交報表", "交報表", 2026, 12, 23, 9, 0)]
    [InlineData("交報表 明天早上", "交報表", 2026, 12, 23, 9, 0)]
    [InlineData("下午 3 點開會", "開會", 2026, 12, 22, 15, 0)]
    [InlineData("3點20分 打電話", "打電話", 2026, 12, 22, 15, 20)]
    [InlineData("9點 打卡", "打卡", 2026, 12, 23, 9, 0)]
    [InlineData("凌晨 3 點 看流星", "看流星", 2026, 12, 23, 3, 0)]
    [InlineData("中午 12 點 吃飯", "吃飯", 2026, 12, 22, 12, 0)]
    [InlineData("今晚 倒垃圾", "倒垃圾", 2026, 12, 22, 20, 0)]
    [InlineData("14:45 拿包裹", "拿包裹", 2026, 12, 22, 14, 45)]
    [InlineData("週五 10:00 週會", "週會", 2026, 12, 25, 10, 0)]
    [InlineData("星期五晚上七點 看電影", "看電影", 2026, 12, 25, 19, 0)]
    [InlineData("下週一 開會", "開會", 2026, 12, 28, 9, 0)]
    [InlineData("週二 9 點 例會", "例會", 2026, 12, 29, 9, 0)]  // 今天週二但 9 點過了 = 下週二
    [InlineData("週二 11 點 例會", "例會", 2026, 12, 22, 11, 0)]
    [InlineData("12/25 晚上 8 點 聚餐", "聚餐", 2026, 12, 25, 20, 0)]
    [InlineData("1/5 繳費", "繳費", 2027, 1, 5, 9, 0)]              // 已經過了的日期 = 明年
    [InlineData("12月24日 寄卡片", "寄卡片", 2026, 12, 24, 9, 0)]
    [InlineData("2027/3/1 14:00 續約", "續約", 2027, 3, 1, 14, 0)]
    public void FindsTheTimeInASentence(string input, string text, int y, int mo, int d, int h, int min)
    {
        var r = QuickTime.Parse(input, Now);
        Assert.NotNull(r);
        Assert.Equal(new DateTime(y, mo, d, h, min, 0), r!.Due);
        Assert.Equal(NoteRepeat.None, r.Repeat);
        Assert.Equal(text, r.Text);
    }

    [Theory]
    [InlineData("每天 9 點 吃藥", "吃藥", NoteRepeat.Daily, 12, 23, 9, 0)]
    [InlineData("每天11點喝水", "喝水", NoteRepeat.Daily, 12, 22, 11, 0)]
    [InlineData("平日 8:30 打卡", "打卡", NoteRepeat.Weekdays, 12, 23, 8, 30)]
    [InlineData("週一到週五 下午 5 點 寫日報", "寫日報", NoteRepeat.Weekdays, 12, 22, 17, 0)]
    [InlineData("每週一 10 點 週會", "週會", NoteRepeat.Weekly, 12, 28, 10, 0)]
    [InlineData("每個禮拜二 早上 繳房租", "繳房租", NoteRepeat.Weekly, 12, 29, 9, 0)]
    [InlineData("每月 5 號 繳卡費", "繳卡費", NoteRepeat.Monthly, 1, 5, 9, 0)]
    [InlineData("每月31號 結帳", "結帳", NoteRepeat.Monthly, 12, 31, 9, 0)]
    public void FindsRepeatingTimes(string input, string text, NoteRepeat repeat, int mo, int d, int h, int min)
    {
        var r = QuickTime.Parse(input, Now);
        Assert.NotNull(r);
        Assert.Equal(repeat, r!.Repeat);
        Assert.Equal(new DateTime(mo == 1 ? 2027 : 2026, mo, d, h, min, 0), r.Due);
        Assert.Equal(text, r.Text);
    }

    [Theory]
    [InlineData("買牛奶")]
    [InlineData("報告第3點要改")]
    [InlineData("晚上要記得關窗")]
    [InlineData("13/40 是什麼")]
    [InlineData("")]
    public void LeavesSentencesWithoutATimeAlone(string input) => Assert.Null(QuickTime.Parse(input, Now));

    [Theory]
    [InlineData("十", 10)]
    [InlineData("十二", 12)]
    [InlineData("二十", 20)]
    [InlineData("二十五", 25)]
    [InlineData("兩", 2)]
    [InlineData("08", 8)]
    public void ReadsChineseNumbers(string s, int n) => Assert.Equal(n, QuickTime.Number(s));

    // ───────── 什麼時候叫 ─────────

    [Fact]
    public void OneTimeNoteCallsOnceThenWaitsForYou()
    {
        var n = new Note { Text = "交報表" };
        NoteSchedule.SetDue(n, D(12, 22, 15), NoteRepeat.None, Now);
        Assert.False(NoteSchedule.ShouldFire(n, Now));
        Assert.True(NoteSchedule.ShouldFire(n, D(12, 22, 15)));
        NoteSchedule.MarkFired(n, D(12, 22, 15));
        Assert.False(NoteSchedule.ShouldFire(n, D(12, 22, 16)));
        Assert.True(NoteSchedule.Overdue(n, D(12, 22, 16)));
        Assert.StartsWith("時間到了", NoteSchedule.Describe(n, D(12, 22, 16)));

        // 等一下再提醒
        NoteSchedule.SnoozeUntil(n, D(12, 22, 15, 10));
        Assert.False(NoteSchedule.ShouldFire(n, D(12, 22, 15, 5)));
        Assert.True(NoteSchedule.ShouldFire(n, D(12, 22, 15, 10)));
        NoteSchedule.MarkFired(n, D(12, 22, 15, 10));
        Assert.Null(n.Snooze);
        Assert.False(NoteSchedule.ShouldFire(n, D(12, 22, 15, 11)));

        NoteSchedule.Complete(n, D(12, 22, 15, 12));
        Assert.True(n.Done);
        Assert.False(NoteSchedule.Overdue(n, D(12, 22, 16)));

        // 改了時間：重新叫、也取消打勾
        NoteSchedule.SetDue(n, D(12, 23, 9), NoteRepeat.None, D(12, 22, 16));
        Assert.False(n.Done);
        Assert.True(NoteSchedule.ShouldFire(n, D(12, 23, 9)));
    }

    [Fact]
    public void RepeatingNoteCallsOnceAfterMissingSeveral()
    {
        var n = new Note { Text = "吃藥" };
        NoteSchedule.SetDue(n, D(12, 22, 9), NoteRepeat.Daily, D(12, 22, 8));
        Assert.Equal(D(12, 22, 9), n.Due);
        // 電腦關了三天：開機後叫一次，下一次是明天
        var later = D(12, 25, 10);
        Assert.True(NoteSchedule.ShouldFire(n, later));
        NoteSchedule.MarkFired(n, later);
        Assert.Equal(D(12, 26, 9), n.Due);
        Assert.False(NoteSchedule.ShouldFire(n, later));
        // 重複的「完成」只是這一次好了
        NoteSchedule.Complete(n, later);
        Assert.False(n.Done);
        Assert.Equal("每天 09:00・下次 明天 09:00", NoteSchedule.Describe(n, later));
    }

    [Fact]
    public void RepeatsSkipWeekendsAndShortMonths()
    {
        // 星期五 9 點之後的下一個平日 = 星期一
        Assert.Equal(D(12, 28, 9), NoteSchedule.Next(NoteRepeat.Weekdays, D(12, 25, 9), D(12, 25, 10)));
        Assert.Equal(D(12, 29, 9), NoteSchedule.Next(NoteRepeat.Weekly, D(12, 22, 9), D(12, 22, 9)));
        // 每月 31 號：二月用最後一天，三月又是 31 號
        var anchor = new DateTime(2026, 12, 31, 9, 0, 0);
        Assert.Equal(new DateTime(2027, 1, 31, 9, 0, 0), NoteSchedule.Next(NoteRepeat.Monthly, anchor, new DateTime(2027, 1, 1)));
        Assert.Equal(new DateTime(2027, 2, 28, 9, 0, 0), NoteSchedule.Next(NoteRepeat.Monthly, anchor, new DateTime(2027, 2, 1)));
        Assert.Equal(new DateTime(2027, 3, 31, 9, 0, 0), NoteSchedule.Next(NoteRepeat.Monthly, anchor, new DateTime(2027, 3, 1)));
        // 設成「平日」但給了星期六：從下一個平日開始
        var n = new Note();
        NoteSchedule.SetDue(n, D(12, 26, 9), NoteRepeat.Weekdays, Now);
        Assert.Equal(D(12, 28, 9), n.Due);
    }

    [Fact]
    public void ListPutsDueNotesFirstAndDoneNotesLast()
    {
        var a = new Note { Text = "沒時間的舊", Updated = D(12, 1, 9) };
        var b = new Note { Text = "沒時間的新", Updated = D(12, 20, 9) };
        var c = new Note { Text = "明天", Due = D(12, 23, 9) };
        var d = new Note { Text = "今天", Due = D(12, 22, 15) };
        var e = new Note { Text = "完成了", Done = true, DoneAt = D(12, 21, 9), Due = D(12, 21, 8) };
        var order = NoteSchedule.Order(new[] { a, b, c, d, e }).Select(n => n.Text).ToArray();
        Assert.Equal(new[] { "今天", "明天", "沒時間的新", "沒時間的舊", "完成了" }, order);
    }

    [Fact]
    public void ReminderGoesToThePetThatTookTheNoteAndLeavesAfterYouSawIt()
    {
        var clock = Now;
        var b = new JobBoard { Clock = () => clock, PetOf = k => k == 2 ? "mochi" : "bobo" };
        b.AddWorker(1, true);
        b.AddWorker(2, acceptsAgents: false); // 沒勾自動接，但便利貼是牠記的
        var job = b.Apply(new JobSignal("note:abc", JobKind.Reminder, JobState.NeedsYou) { Title = "提醒：交報表", Pet = "mochi" })!;
        Assert.Equal(2, job.Worker);
        Assert.True(job.Pending);
        b.Acknowledge(job.Key);
        clock = clock.AddMinutes(5);
        b.Tick();
        Assert.NotNull(b.Get(job.Key));
        clock = clock.AddMinutes(11);
        b.Tick();
        Assert.Null(b.Get(job.Key));
    }

    [Fact]
    public void NotesSurviveSavingAndBadValuesAreFixed()
    {
        var n = new Note { Text = "多行\n第二行", Pet = "mochi", Color = "pink", Created = Now, Updated = Now, Sticky = new NoteSticky { X = -5, Y = 40, Width = 20, Height = 300 } };
        NoteSchedule.SetDue(n, D(12, 23, 9), NoteRepeat.Weekly, Now);
        var json = NoteStore.Serialize(new[] { n, new Note { Id = n.Id, Text = "同一個 id" } });
        Assert.Contains("\"weekly\"", json);
        var back = NoteStore.Parse(json);
        Assert.Equal(2, back.Count);
        Assert.NotEqual(back[0].Id, back[1].Id);
        Assert.Equal("多行\n第二行", back[0].Text);
        Assert.Equal("第二行", new Note { Text = "\n  \n第二行\n" }.FirstLine());
        Assert.Equal(NoteRepeat.Weekly, back[0].Repeat);
        Assert.Equal(D(12, 23, 9), back[0].Due);
        Assert.Equal(120, back[0].Sticky!.Width); // 太小的放大
        Assert.Equal(-5, back[0].Sticky!.X);
        Assert.Equal("pink", NoteColors.Of(back[0].Color).Name);
        Assert.Equal("yellow", NoteColors.Of("不存在").Name);
        // 沒有時間就不能重複
        Assert.Equal(NoteRepeat.None, NoteStore.Parse("{\"notes\":[{\"text\":\"x\",\"repeat\":\"daily\"}]}")[0].Repeat);
    }
}
