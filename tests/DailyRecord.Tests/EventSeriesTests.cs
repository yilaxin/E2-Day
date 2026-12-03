using DailyRecord.Core;

internal static class EventSeriesTests
{
    internal static void Run(Action<string, Action> test, Action<bool, string> check, Func<Fixture> fixture)
    {
        test("按次数安排、截到月底、跨闰年与农历年度", () =>
        {
            foreach (var rule in new[] { RepeatRule.Weekly, RepeatRule.Monthly, RepeatRule.Yearly, RepeatRule.LunarYearly })
            {
                var ev = TaskService.PreviewSeries(new(2028, 2, 29), rule, 5);
                var dates = Recurrence.Between(ev, ev.StartDate, new(2040, 12, 31)).ToList();
                check(dates.Count == 5 && dates[0] == ev.StartDate && dates[^1] == ev.EndDate, "预览和实际排期不一致");
                check(EventSessions.Label(ev, dates[3]) == "第 4/5 次", "场次编号错误");
            }
            var month = TaskService.PreviewSeries(new(2027, 1, 31), RepeatRule.Monthly, 3);
            check(month.EndDate == new DateOnly(2027,3,31), "短月份导致锚点漂移");
            try { TaskService.PreviewSeries(new(2100,12,1), RepeatRule.Monthly, 2); throw new Exception("越界排期被接受"); } catch (ArgumentException) { }
        });
        test("单次改期、查看、取消和补场各自保留身份", () =>
        {
            using var f = fixture(); var s = f.Service; var day = f.Clock.Today;
            var ev = s.AddEvent("排练", "", day, EventImportance.Important, RepeatRule.Weekly, sessionCount: 3);
            var first = s.State.Tasks.Single(); s.ToggleViewed(first);
            s.EditEvent(first, first.Title, "", day.AddDays(2), ev.Importance, ev.Repeat, EditScope.ThisOccurrence);
            check(s.SessionLabel(first) == "第 1/3 次" && !s.CalendarForYear(day.Year).ContainsKey(day), "改期重建场次");
            s.CancelEvent(first, EditScope.ThisOccurrence); s.AppendCancelledSession(first);
            check(ev.Series!.Count == 4 && first.ReplacementAppended && s.State.Activities.Count == 2, "补场影响查看或取消记录");
            try { s.AppendCancelledSession(first); throw new Exception("重复补场"); } catch (ArgumentException) { }
            var second = s.ForDate(day.AddDays(7)).Single(); s.CancelEvent(second, EditScope.ThisOccurrence, append: true);
            check(ev.EndDate == day.AddDays(28) && second.State == TaskState.Cancelled, "取消并补场错位");
        });
        test("续排保留末场改期、图片、历史和空档；整组备份恢复", () =>
        {
            using var f = fixture(); var s = f.Service;
            var image = NoteImage.Create("示例.png", Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+aN1kAAAAASUVORK5CYII="));
            f.Clock.Today = new(2027,1,31);
            var ev = s.AddEvent("排练", "原备注", f.Clock.Today, EventImportance.Normal, RepeatRule.Monthly, [image], sessionCount: 2);
            var last = s.ForDate(new(2027,2,28)).Single();
            s.EditEvent(last, last.Title, "临时备注", new(2027,3,2), ev.Importance, ev.Repeat, EditScope.ThisOccurrence);
            f.Clock.Today = new(2027,2,28); check(!s.SeriesDecisions().Any(), "改期前触发决定");
            f.Clock.Today = last.ScheduledDate; s.ToggleCompleted(last); check(s.SeriesDecisions().Single() == ev,"完成后末场入口消失");
            f.Clock.Today = new(2027,4,2); s.RefreshDay();
            var start = s.NextSeriesStart(ev); check(start == new DateOnly(2027,4,30), "补出了空档");
            s.RenewSeries(ev, start, 2); var next = s.State.Events.Last();
            check(next.EndDate == new DateOnly(2027,5,31) && next.Series!.PreviousId == ev.Id && !s.SeriesDecisions().Any(), "续排月底漂移或重复提示");
            var path = Path.Combine(f.Store.DataDirectory,"series-backup.json"); s.ExportBackup(path);
            using var restored = fixture(); restored.Clock.Today = f.Clock.Today; restored.Service.RestoreBackup(path);
            var state = restored.Service.State;
            check(state.Tasks.Single(t => t.Id == last.Id).Notes == "临时备注" && state.Activities.Single().ImageIds.Single() == image.Id &&
                restored.Service.GetNoteImages(state.Events.Last().ImageIds).Single().Data.SequenceEqual(image.Data) &&
                state.Events.Last().Series == next.Series, "恢复丢失排期、历史或图片");
            f.Clock.Today = next.EndDate!.Value; s.FinishSeries(next); check(!s.SeriesDecisions().Any(), "已结束继续提示");
        });
        test("从本场起调整次数继承序号，旧记录仍可查阅", () =>
        {
            using var f = fixture(); var s = f.Service; var day = f.Clock.Today;
            var ev = s.AddEvent("课程", "", day, EventImportance.Normal, RepeatRule.Weekly, sessionCount: 8);
            var first = s.State.Tasks.Single(); s.ToggleCompleted(first);
            var fifth = s.ForDate(day.AddDays(28)).Single();
            s.EditEvent(fifth, "课程", "", fifth.ScheduledDate, ev.Importance, ev.Repeat, EditScope.ThisAndFuture, sessionCount: 3);
            check(s.SessionLabel(fifth) == "第 5/7 次" && s.State.Events.Last().EndDate == day.AddDays(42) && first.State == TaskState.Completed && ev.Series!.Closed, "修改范围或序号错误");
        });
    }
}
