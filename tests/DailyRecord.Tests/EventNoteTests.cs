using DailyRecord.Core;

internal static class EventNoteTests
{
    internal static void Run(Action<string, Action> test, Action<bool, string> check, Func<Fixture> fixture, string runRoot)
    {
        static NoteDraft Draft(string text, params NoteImage[] images) => new(text, images);
        static RecurringNoteDraft Notes(string shared, string local) => new(Draft(shared), Draft(local));

        test("从已完成的旧场次更新系列备注，今日和未来同步且历史保留", () =>
        {
            using var f = fixture(); var service = f.Service; var day = f.Clock.Today;
            var definition = service.AddEvent("值班", "旧公告", day, EventImportance.VeryImportant, RepeatRule.Weekly);
            var first = service.ForDate(day).Single();
            service.ToggleCompleted(first);
            var next = service.ForDate(day.AddDays(7)).Single();
            service.EditEvent(next, next.Title, "", next.ScheduledDate.AddDays(1), next.EventImportance, definition.Repeat,
                EditScope.ThisOccurrence, recurringNotes: Notes("旧公告", "换班"));
            f.Clock.Today = day.AddDays(8);
            service.EditEvent(first, first.Title, "", first.ScheduledDate, first.EventImportance, definition.Repeat,
                EditScope.ThisOccurrence, recurringNotes: Notes("新公告", "已交接"));
            var notes = service.EventNotesFor(next)!.Value;
            check(notes.Shared.Text == "新公告" && notes.Occurrence.Text == "换班" && next.ScheduledDate == day.AddDays(8) &&
                next.OccurrenceDate == day.AddDays(7), "今日备注没同步或改期错位");
            check(service.State.Events.Single().Id == definition.Id && service.ForDate(day.AddDays(14)).Single().Notes == "新公告", "更新备注拆分了规则");
            check(first.Notes == "旧公告" && first.OccurrenceNote!.Text == "已交接" && service.State.Activities.Single().Notes == "旧公告", "过去备注或完成记录改变");
            service.ToggleCompleted(next);
            service.EditEvent(first, first.Title, "", first.ScheduledDate, first.EventImportance, definition.Repeat,
                EditScope.ThisOccurrence, recurringNotes: Notes("", "已交接"));
            check(service.EventNotesFor(next)!.Value.Shared.Text == "新公告", "清空系列备注改写了历史");
            service.ToggleCompleted(next);
            check(service.EventNotesFor(next)!.Value.Shared.Text == "" && next.OccurrenceNote!.Text == "换班", "撤销完成未同步最新系列");
        });

        test("旧备注差异、续排、图片和历史都可跨备份恢复", () =>
        {
            using var f = fixture(); var service = f.Service; var day = f.Clock.Today;
            var oldImage = NoteImage.Create("旧公告.png", Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+aN1kAAAAASUVORK5CYII="));
            var localImage = NoteImage.Create("交接.png", [.. oldImage.Data, 1]);
            var nextImage = NoteImage.Create("新公告.png", [.. oldImage.Data, 2]);
            var definition = service.AddEvent("轮值", "旧公告", day, EventImportance.Normal, RepeatRule.Weekly, [oldImage], sessionCount: 1);
            var first = service.ForDate(day).Single();
            service.EditEvent(first, first.Title, "旧单场交接", day, first.EventImportance, definition.Repeat, EditScope.ThisOccurrence, [localImage]);
            var legacy = service.EventNotesFor(first)!.Value;
            check(legacy.Shared.ImageIds.Single() == oldImage.Id && legacy.Occurrence.ImageIds.Single() == localImage.Id, "旧图片未正确归属");
            service.ToggleCompleted(first);
            service.RenewSeries(definition, day.AddDays(7), 2);
            service.EditEvent(first, first.Title, "", day, first.EventImportance, definition.Repeat, EditScope.ThisOccurrence,
                recurringNotes: new(Draft("新公告", nextImage), Draft("旧单场交接", localImage)));
            var current = service.State.Events.Last();
            check(current.Notes == "新公告" && service.ForDate(day.AddDays(7)).Single().OccurrenceNote?.ImageIds.Count is null or 0, "续排继承了单场内容或遗漏新系列");
            var portable = Path.Combine(runRoot, "event-notes-sample.json");
            f.Store.ExportPortableBackup(portable, service.State);
            var normal = Path.Combine(f.Store.DataDirectory, "note-backup.json"); service.ExportBackup(normal);
            using var restored = fixture(); restored.Clock.Today = day; restored.Service.RestoreBackup(normal);
            var completed = restored.Service.State.Activities.Single();
            check(completed.ImageIds.Single() == oldImage.Id && completed.OccurrenceNote!.ImageIds.Single() == localImage.Id &&
                restored.Service.GetNoteImages([oldImage.Id, localImage.Id, nextImage.Id]).Count == 3, "备份遗漏系列、本次或历史图片");
        });

        test("不限次数的后续规则编辑仍与旧场次共享系列备注", () =>
        {
            using var f = fixture(); var service = f.Service; var day = f.Clock.Today;
            var definition = service.AddEvent("排练", "旧说明", day, EventImportance.Normal, RepeatRule.Weekly);
            var first = service.ForDate(day).Single();
            var second = service.ForDate(day.AddDays(7)).Single();
            service.EditEvent(second, "排练调整", "", second.ScheduledDate, second.EventImportance, definition.Repeat,
                EditScope.ThisAndFuture, recurringNotes: Notes("旧说明", "第二场"));
            service.EditEvent(first, first.Title, "", first.ScheduledDate, first.EventImportance, definition.Repeat,
                EditScope.ThisOccurrence, recurringNotes: Notes("新说明", ""));
            check(service.State.Events.Count == 2 && second.Notes == "新说明" && second.OccurrenceNote!.Text == "第二场", "分段后系列备注断开");
        });
    }
}
