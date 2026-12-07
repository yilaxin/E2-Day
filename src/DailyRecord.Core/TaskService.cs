namespace DailyRecord.Core;

public sealed partial class TaskService
{
    private readonly SqliteStore _store;
    private readonly IClock _clock;
    public AppState State { get; private set; }
    public string SaveStatus { get; private set; } = "已保存到本地";
    public long Revision { get; private set; }
    public event Action? Changed;
    public DateOnly Today => _clock.Today;

    public TaskService(SqliteStore store, IClock clock)
    {
        _store = store;
        _clock = clock;
        State = store.Load();
        EnsureUpcoming();
        Save();
    }

    public void Save(IEnumerable<NoteImage>? images = null)
    {
        ReconcileExecutionPlan();
        // Also invalidate readers if validation fails and State is reloaded.
        Revision++;
        try { _store.Save(State, images); }
        catch { State = _store.Load(); throw; }
        try
        {
            _store.DailyBackup(State, Today);
            SaveStatus = $"已保存 · {_clock.Now:HH:mm}";
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException)
        { SaveStatus = "记录已保存，自动备份失败，请检查存储空间或权限"; }
        Changed?.Invoke();
    }

    public void RefreshDay()
    {
        EnsureUpcoming();
        Save();
    }

    private void EnsureUpcoming()
    {
        foreach (var ev in State.Events)
            foreach (var day in Occurrences(ev, ev.Repeat == RepeatRule.Daily ? Today : ev.StartDate,
                         ev.Repeat == RepeatRule.Daily ? Today : Today.AddDays(State.Settings.LeadDays(ev.Importance))))
                EnsureOccurrence(ev, day);
    }

    public TaskItem EnsureOccurrence(EventDefinition ev, DateOnly occurrence)
    {
        var converted = State.Tasks.FirstOrDefault(t => t.ConversionSources.Contains(new OccurrenceLink(ev.Id, occurrence)));
        if (converted is not null) return converted;
        var existing = State.Tasks.FirstOrDefault(t => t.EventId == ev.Id &&
            (ev.Repeat == RepeatRule.None || t.OccurrenceDate == occurrence));
        if (existing is not null) return existing;
        var id = OccurrenceId(ev.Id, occurrence);
        var reserved = State.Tasks.FirstOrDefault(t => t.Id == id);
        if (reserved is not null && reserved.EventId != ev.Id)
        {
            // An older exporter may omit the new conversion metadata while keeping the original identity.
            reserved.ConversionSources.Add(new(ev.Id, occurrence)); Revision++; return reserved;
        }
        var task = new TaskItem
        {
            Id = reserved is null ? id : Guid.NewGuid().ToString("N"),
            EventId = ev.Id, OccurrenceDate = occurrence, ScheduledDate = occurrence,
            OriginalScheduledDate = occurrence, Title = ev.Title, Notes = ev.Notes,
            ImageIds = [.. ev.ImageIds], IsImportant = ev.IsImportant, Color = ev.Color,
            EventImportance = ev.Importance, CreatedAt = _clock.Now
        };
        State.Tasks.Add(task);
        Revision++;
        return task;
    }

    public TaskItem AddTask(string title, string notes, DateOnly date, bool important = false, IReadOnlyList<NoteImage>? images = null, TaskColor color = TaskColor.None)
    {
        ValidateTitle(title);
        if (!Enum.IsDefined(color)) throw new ArgumentException("分类颜色无效。");
        var ids = PrepareImages(images);
        var task = new TaskItem
        {
            Title = title.Trim(), Notes = notes.Trim(), ScheduledDate = date,
            OriginalScheduledDate = date, IsImportant = important, CreatedAt = _clock.Now, ImageIds = ids, Color = color
        };
        State.Tasks.Add(task);
        Save(images);
        return task;
    }

    public EventDefinition AddEvent(string title, string notes, DateOnly date, EventImportance importance, RepeatRule repeat, IReadOnlyList<NoteImage>? images = null, bool important = false, TaskColor color = TaskColor.None, int? sessionCount = null, NoteDraft? occurrenceNote = null)
    {
        var ev = CreateDefinition(title, notes, date, importance, repeat);
        if (!Enum.IsDefined(color)) throw new ArgumentException("分类颜色无效。");
        EventSessions.SetCount(ev, sessionCount);
        ev.IsImportant = important; ev.Color = color;
        ev.ImageIds = PrepareImages(images);
        var local = occurrenceNote is null ? null : CaptureNote(occurrenceNote);
        State.Events.Add(ev);
        EnsureUpcoming();
        EnsureOccurrence(ev, ev.StartDate).OccurrenceNote = local;
        Save((images ?? []).Concat(occurrenceNote?.Images ?? []));
        return ev;
    }

    private static EventDefinition CreateDefinition(string title, string notes, DateOnly date, EventImportance importance, RepeatRule repeat)
    {
        ValidateTitle(title);
        var lunar = repeat == RepeatRule.LunarYearly
            ? LunarDates.FromSolar(date) ?? throw new ArgumentException("农历年度事件支持 1901 至 2100 年。") : null;
        return new EventDefinition
        {
            Title = title.Trim(), Notes = notes.Trim(), Importance = importance, Repeat = repeat,
            StartDate = lunar is null ? date : LunarDates.NormalizeRegularMonth(date),
            LunarMonth = lunar?.Month ?? 0, LunarDay = lunar?.Day ?? 0
        };
    }

    public void ToggleImportant(TaskItem task)
    {
        task.IsImportant = !task.IsImportant;
        if (IsLongTerm(task) && task.ScheduledDate == Today) SetLongTermImportance(task);
        Save();
    }

    public bool IsViewed(TaskItem task, DateOnly day) => task.IsEvent && !IsLongTerm(task) && State.Activities.Any(a =>
        a.TaskId == task.Id && a.Kind == ActivityKind.Viewed && a.Day == day && !a.Reverted);

    public void ToggleViewed(TaskItem task)
    {
        if (!task.IsEvent || task.State != TaskState.Open) return;
        var existing = State.Activities.LastOrDefault(a => a.TaskId == task.Id &&
            a.Kind == ActivityKind.Viewed && a.Day == Today && !a.Reverted);
        if (existing is not null) existing.Reverted = true;
        else State.Activities.Add(Snapshot(task, ActivityKind.Viewed));
        Save();
    }

    public void ToggleCompleted(TaskItem task)
    {
        if (task.State == TaskState.Cancelled) return;
        if (task.State == TaskState.Completed)
        {
            if (Definition(task) is { } definition && EventSessions.Repeats(definition.Repeat))
            {
                task.OccurrenceNote = ResolveEventNotes(task, definition).Occurrence;
                task.Notes = definition.Notes; task.ImageIds = [.. definition.ImageIds];
            }
            task.State = TaskState.Open;
            task.CompletedOn = null;
            task.CompletedOrigin = null;
            foreach (var activity in State.Activities.Where(a => a.TaskId == task.Id && a.Kind == ActivityKind.Completed && !a.Reverted))
                activity.Reverted = true;
        }
        else
        {
            State.Activities.Add(Snapshot(task, ActivityKind.Completed));
            task.State = TaskState.Completed;
            task.CompletedOn = Today;
            task.CompletedOrigin = CaptureCompletionOrigin(task);
        }
        Save();
    }

    public void CancelTask(TaskItem task)
    {
        if (task.State != TaskState.Open) return;
        CancelWithoutSave(task, "已取消");
        Save();
    }

    private void CancelWithoutSave(TaskItem task, string reason)
    {
        State.Activities.Add(Snapshot(task, ActivityKind.Cancelled));
        task.State = TaskState.Cancelled;
        task.ArchiveReason = reason;
    }

    public void RestoreTask(TaskItem task)
    {
        if (task.State != TaskState.Cancelled) return;
        if (Definition(task) is { } definition && EventSessions.Repeats(definition.Repeat))
        {
            task.OccurrenceNote = ResolveEventNotes(task, definition).Occurrence;
            task.Notes = definition.Notes; task.ImageIds = [.. definition.ImageIds];
        }
        task.State = TaskState.Open;
        task.ArchiveReason = "";
        task.HasOverride = true;
        foreach (var activity in State.Activities.Where(a => a.TaskId == task.Id && a.Kind == ActivityKind.Cancelled && !a.Reverted))
            activity.Reverted = true;
        Save();
    }

    public void EditTask(TaskItem task, string title, string notes, DateOnly date, bool important, IReadOnlyList<NoteImage>? images = null, NoteDraft? occurrenceNote = null)
    {
        ValidateTitle(title);
        var ids = images is null ? task.ImageIds : PrepareImages(images);
        if (occurrenceNote is not null) task.OccurrenceNote = CaptureNote(occurrenceNote);
        task.Title = title.Trim();
        task.Notes = notes.Trim();
        task.ImageIds = [.. ids];
        task.ScheduledDate = date;
        task.IsImportant = important;
        task.HasOverride = task.IsEvent;
        Save((images ?? []).Concat(occurrenceNote?.Images ?? []));
    }

    public void EditEvent(TaskItem selected, string title, string notes, DateOnly date,
        EventImportance importance, RepeatRule repeat, EditScope scope, IReadOnlyList<NoteImage>? images = null, int? sessionCount = null, RecurringNoteDraft? recurringNotes = null)
    {
        var old = State.Events.Single(e => e.Id == selected.EventId);
        if (old.Series is { Closed: true } && scope == EditScope.ThisAndFuture)
            throw new ArgumentException("这一轮已结束，可单独编辑本场。");
        var local = recurringNotes is null ? null : CaptureNote(recurringNotes.Occurrence);
        var shared = recurringNotes is null ? null : CaptureNote(recurringNotes.Series);
        var wasRecurring = EventSessions.Repeats(old.Repeat);
        var historical = wasRecurring && recurringNotes is not null && selected.State != TaskState.Open
            ? ResolveEventNotes(selected, old).Shared : null;
        if (selected.State == TaskState.Completed) selected.CompletedOrigin ??= CaptureCompletionOrigin(selected);
        var replacement = CreateDefinition(title, notes, date, importance,
            old.Repeat != RepeatRule.None && scope == EditScope.ThisOccurrence ? RepeatRule.None : repeat);
        replacement.ImageIds = images is null ? [.. selected.ImageIds] : PrepareImages(images);
        if (sessionCount is { } count && EventSessions.Repeats(replacement.Repeat))
        {
            var preview = PreviewSeries(date, repeat, count, old, selected.OccurrenceDate);
            replacement.StartDate = preview.StartDate; replacement.LunarMonth = preview.LunarMonth; replacement.LunarDay = preview.LunarDay;
            var offset = old.Series is { } prior ? prior.Offset + EventSessions.Index(old, selected.OccurrenceDate!.Value) : 0;
            EventSessions.SetCount(replacement, count, offset, old.Repeat == RepeatRule.None ? null : old.Id, preview.Series!.NominalDay);
        }
        if (wasRecurring && EventSessions.Repeats(replacement.Repeat)) replacement.NoteSeriesId = NoteSeriesKey(old);
        // Editing just the two notes uses the existing occurrence and schedule.
        var remaining = old.Series is { } priorSeries && selected.OccurrenceDate is { } originalDate
            ? priorSeries.Count - EventSessions.Index(old, originalDate) : (int?)null;
        var noteOnly = recurringNotes is not null && wasRecurring && date == selected.ScheduledDate &&
            title.Trim() == selected.Title && importance == selected.EventImportance &&
            (scope == EditScope.ThisOccurrence || repeat == old.Repeat && sessionCount == remaining);
        if (shared is not null && wasRecurring && !SameNote(shared, SharedNoteForEditor(old))) UpdateSharedNote(old, shared);
        if (shared is not null)
        {
            replacement.Notes = shared.Text; replacement.ImageIds = [.. shared.ImageIds];
        }
        if (noteOnly)
        {
            var effective = historical ?? new EventNote(old.Notes, old.ImageIds);
            selected.Notes = effective.Text; selected.ImageIds = [.. effective.ImageIds];
            selected.OccurrenceNote = local;
            Save(recurringNotes!.Series.Images.Concat(recurringNotes.Occurrence.Images));
            return;
        }
        replacement.IsImportant = old.IsImportant;
        replacement.Color = old.Color;
        if (replacement.Repeat == RepeatRule.Daily) replacement.IsImportant = selected.IsImportant;
        if (old.Repeat == RepeatRule.None)
        {
            old.Title = replacement.Title;
            old.Notes = replacement.Notes;
            old.ImageIds = [.. replacement.ImageIds];
            old.StartDate = replacement.StartDate;
            old.Importance = replacement.Importance;
            old.Repeat = replacement.Repeat;
            old.IsImportant = replacement.IsImportant;
            old.LunarMonth = replacement.LunarMonth;
            old.LunarDay = replacement.LunarDay;
            old.EndDate = replacement.EndDate; old.Series = replacement.Series; old.NoteSeriesId = replacement.NoteSeriesId;
            selected.OccurrenceDate = replacement.StartDate;
            ApplyDefinition(selected, old, replacement.StartDate);
        }
        else if (scope == EditScope.ThisOccurrence)
        {
            if (selected.State == TaskState.Open)
            {
                ApplyDefinition(selected, replacement, date);
                selected.HasOverride = true;
            }
        }
        else
        {
            var anchor = selected.OccurrenceDate!.Value;
            if (old.Series is { } original) old.Series = original with { Closed = true };
            old.EndDate = anchor.AddDays(-1);
            State.Events.Add(replacement);
            if (replacement.Series is not null)
            {
                foreach (var kept in State.Tasks.Where(t => t.Id != selected.Id && t.EventId == old.Id &&
                    t.State != TaskState.Open && t.OccurrenceDate >= anchor && t.OccurrenceDate >= replacement.StartDate))
                {
                    var day = kept.OccurrenceDate!.Value;
                    if (Recurrence.Between(replacement, day, day).Any()) kept.ConversionSources.Add(new(replacement.Id, day));
                }
            }
            foreach (var task in State.Tasks.Where(t => t.EventId == old.Id && t.Id != selected.Id &&
                t.OccurrenceDate >= anchor && t.State == TaskState.Open))
            {
                if (recurringNotes is not null && EventSessions.Repeats(replacement.Repeat) &&
                    task.OccurrenceDate is { } occurrence && occurrence != replacement.StartDate &&
                    Recurrence.Between(replacement, occurrence, occurrence).Any())
                {
                    var notesForTask = ResolveEventNotes(task, old);
                    task.EventId = replacement.Id;
                    task.OccurrenceNote = notesForTask.Occurrence;
                    if (!task.HasOverride) ApplyDefinition(task, replacement, occurrence);
                }
                else CancelWithoutSave(task, "重复安排已更新");
            }
            selected.EventId = replacement.Id;
            selected.OccurrenceDate = replacement.StartDate;
            selected.HasOverride = false;
            ApplyDefinition(selected, replacement, replacement.StartDate);
        }
        if (recurringNotes is not null)
        {
            selected.OccurrenceNote = local;
            if (historical is not null)
            {
                selected.Notes = historical.Text; selected.ImageIds = [.. historical.ImageIds];
            }
        }
        else if (selected.State != TaskState.Open && images is not null)
        {
            // The task's current notes can change; activity snapshots keep the original images.
            selected.Notes = notes.Trim(); selected.ImageIds = [.. replacement.ImageIds];
        }
        EnsureUpcoming();
        Save(recurringNotes is null ? images : recurringNotes.Series.Images.Concat(recurringNotes.Occurrence.Images));
    }

    private static void ApplyDefinition(TaskItem task, EventDefinition ev, DateOnly date)
    {
        if (task.State != TaskState.Open) return;
        task.Title = ev.Title;
        task.Notes = ev.Notes;
        task.ImageIds = [.. ev.ImageIds];
        task.ScheduledDate = date;
        task.EventImportance = ev.Importance;
    }

    public void CancelEvent(TaskItem selected, EditScope scope, bool append = false)
    {
        var ev = State.Events.Single(e => e.Id == selected.EventId);
        if (append)
        {
            if (scope != EditScope.ThisOccurrence || ev.Series is not { Closed: false } series || selected.State != TaskState.Open)
                throw new ArgumentException("仅能为仍在安排中的系列取消本场并追加一次。");
            AppendSessionCore(ev, selected, series);
        }
        if (ev.Repeat == RepeatRule.None || scope == EditScope.ThisAndFuture)
        {
            var anchor = selected.OccurrenceDate!.Value;
            if (ev.Series is { } original) ev.Series = original with { Closed = true };
            ev.EndDate = anchor.AddDays(-1);
            foreach (var task in State.Tasks.Where(t => t.EventId == ev.Id && t.OccurrenceDate >= anchor && t.State == TaskState.Open))
                CancelWithoutSave(task, "事件已取消");
        }
        else if (selected.State == TaskState.Open) CancelWithoutSave(selected, "本次事件已取消");
        if (append) EnsureUpcoming();
        Save();
    }

    public DateOnly ReminderStart(TaskItem task) => task.IsEvent && !IsLongTerm(task)
        ? task.ScheduledDate.AddDays(-State.Settings.LeadDays(task.EventImportance)) : task.ScheduledDate;

    public IEnumerable<TaskItem> VisibleOpen(DateOnly day) => Sort(State.Tasks.Where(t =>
        t.State == TaskState.Open && (IsLongTerm(t) ? t.ScheduledDate == day && IsLongTermActive(t, day) : ReminderStart(t) <= day)));

    public static IEnumerable<TaskItem> Sort(IEnumerable<TaskItem> tasks) => tasks
        .OrderByDescending(t => t.IsImportant).ThenByDescending(t => t.EventImportance)
        .ThenBy(t => t.ScheduledDate).ThenBy(t => t.CreatedAt);

    public List<TaskItem> ForDate(DateOnly day)
    {
        foreach (var ev in State.Events)
            foreach (var occurrence in Occurrences(ev, day, day)) EnsureOccurrence(ev, occurrence);
        return Sort(State.Tasks.Where(t => t.ScheduledDate == day || t.OriginalScheduledDate == day ||
            t.CompletedOn == day || State.Activities.Any(a => a.TaskId == t.Id && a.Day == day && !a.Reverted))).ToList();
    }

    public int ScheduledCount(DateOnly day)
    {
        var actual = State.Tasks.Count(t => t.ScheduledDate == day && t.State != TaskState.Cancelled);
        foreach (var ev in State.Events)
            foreach (var occurrence in Occurrences(ev, day, day))
                if (!State.Tasks.Any(t => t.EventId == ev.Id && (ev.Repeat == RepeatRule.None || t.OccurrenceDate == occurrence))) actual++;
        return actual;
    }

    public IReadOnlyDictionary<DateOnly, CalendarDaySummary> CalendarForYear(int year, CalendarViewMode mode = CalendarViewMode.All)
    {
        if (!Enum.IsDefined(mode)) throw new ArgumentException("日历视图无效。");
        if (mode == CalendarViewMode.Plain) return new Dictionary<DateOnly, CalendarDaySummary>();
        var longTerms = State.Events.Where(e => e.Repeat == RepeatRule.Daily).Select(e => e.Id).ToHashSet();
        var excluded = State.Tasks.SelectMany(t => t.ConversionSources).ToLookup(s => s.EventId, s => s.Day);
        var from = new DateOnly(year, 1, 1);
        var to = new DateOnly(year, 12, 31);
        var days = new Dictionary<DateOnly, CalendarDayBuilder>();
        var seriesById = State.Events.Where(e => e.Series is not null).ToDictionary(e => e.Id);
        var existingEvents = new HashSet<string>();
        var existingOccurrences = new HashSet<(string, DateOnly?)>();
        CalendarDayBuilder Day(DateOnly date)
        {
            if (!days.TryGetValue(date, out var summary)) days[date] = summary = new();
            return summary;
        }
        foreach (var task in State.Tasks)
        {
            // Cancelled and moved occurrences still suppress the original projection.
            if (task.EventId is { } eventId)
            {
                existingEvents.Add(eventId);
                existingOccurrences.Add((eventId, task.OccurrenceDate));
            }
            if (task.ScheduledDate.Year != year || task.State == TaskState.Cancelled ||
                mode == CalendarViewMode.HideLongTerm && task.EventId is { } dailyId && longTerms.Contains(dailyId)) continue;
            var day = Day(task.ScheduledDate);
            day.Count++; day.RecordedCount++; day.Important |= task.IsImportant;
            day.Tasks.Add(new(task.Title, task.IsImportant, task.State, task.IsEvent, task.EventImportance,
                task.EventId is { } id && seriesById.TryGetValue(id, out var series) ? EventSessions.Label(series, task.OccurrenceDate) : null));
            if (task.IsEvent) day.Titles.Add((task.State == TaskState.Completed ? "✓ " + task.Title : task.Title, task.EventImportance));
        }
        foreach (var ev in State.Events)
        {
            if (mode == CalendarViewMode.HideLongTerm && ev.Repeat == RepeatRule.Daily) continue;
            foreach (var occurrence in Occurrences(ev, from, to, excluded))
            {
                if (ev.Repeat == RepeatRule.None ? existingEvents.Contains(ev.Id) : existingOccurrences.Contains((ev.Id, occurrence))) continue;
                var day = Day(occurrence);
                day.Count++; day.Titles.Add((ev.Title, ev.Importance));
                day.Important |= ev.IsImportant;
                day.Tasks.Add(new(ev.Title, ev.IsImportant, TaskState.Open, true, ev.Importance, EventSessions.Label(ev, occurrence)));
            }
        }
        return days.ToDictionary(p => p.Key, p => new CalendarDaySummary(p.Value.Count, p.Value.RecordedCount,
            p.Value.Important, p.Value.Titles.OrderByDescending(t => t.Importance).Select(t => t.Title).ToArray())
        {
            Tasks = p.Value.Tasks.OrderByDescending(t => t.IsImportant).ThenBy(t => t.State == TaskState.Completed)
                .ThenByDescending(t => t.EventImportance).ToArray()
        });
    }

    private sealed class CalendarDayBuilder
    {
        public int Count;
        public int RecordedCount;
        public bool Important;
        public List<(string Title, EventImportance Importance)> Titles { get; } = [];
        public List<CalendarTaskPreview> Tasks { get; } = [];
    }

    public List<string> EventTitles(DateOnly day)
    {
        var titles = State.Tasks.Where(t => t.IsEvent && t.ScheduledDate == day && t.State != TaskState.Cancelled)
            .Select(t => (Title: t.State == TaskState.Completed ? "✓ " + t.Title : t.Title, t.EventImportance)).ToList();
        foreach (var ev in State.Events)
            foreach (var occurrence in Occurrences(ev, day, day))
                if (!State.Tasks.Any(t => t.EventId == ev.Id && (ev.Repeat == RepeatRule.None || t.OccurrenceDate == occurrence)))
                    titles.Add((ev.Title, ev.Importance));
        return titles.OrderByDescending(t => t.Item2).Select(t => t.Title).ToList();
    }

    public List<ActivityRecord> ActivitiesFor(DateOnly day) => State.Activities
        .Where(a => a.Day == day && !a.Reverted).OrderByDescending(a => a.At).ToList();

    public void UpdateHeatmapScale(HeatmapScale scale)
    {
        ArgumentNullException.ThrowIfNull(scale);
        if (!scale.IsValid) throw new ArgumentException(HeatmapScale.ValidationMessage);
        State.Settings.HeatmapLightMax = scale.LightMax;
        State.Settings.HeatmapMediumMax = scale.MediumMax;
        State.Settings.HeatmapDarkMax = scale.DarkMax;
        Save();
    }

    public void UpdateSettings(int normal, int important, int veryImportant)
    {
        if (new[] { normal, important, veryImportant }.Any(d => d is < 0 or > 365))
            throw new ArgumentException("提醒天数必须是 0 至 365 的整数。");
        State.Settings.NormalDays = normal;
        State.Settings.ImportantDays = important;
        State.Settings.VeryImportantDays = veryImportant;
        EnsureUpcoming();
        Save();
    }

    public void RestoreBackup(string path)
    {
        var restored = SqliteStore.ReadBackupData(path);
        _store.BeforeRestoreBackup(State);
        _store.Save(restored.State, restored.Images);
        State = restored.State;
        EnsureUpcoming();
        Save();
    }

    public string ImportRecords(FileImportPlan plan, IReadOnlyDictionary<int, string> choices, IEnumerable<NoteImage> images)
    {
        if (FileImport.Fingerprint(State) != plan.CurrentFingerprint) throw new InvalidDataException("当前记录已有变化，请重新预览导入文件。");
        var merged = plan.Resolve(choices); merged.News = State.News;
        var preparedImages = images.ToList(); foreach (var image in preparedImages) image.Validate();
        var backup = _store.BeforeRestoreBackup(State);
        try { State = merged; EnsureUpcoming(); Save(preparedImages); }
        catch { State = _store.Load(); throw; }
        return backup;
    }

    public SyncMetadata SyncMetadata => _store.GetSyncMetadata();
    public SyncCommit? GetSyncCommit(string device, string request) => _store.GetSyncCommit(device, request);
    public void ApplySync(AppState state, IEnumerable<NoteImage>? images = null, SyncCommit? commit = null)
    {
        StateJson.Validate(state);
        _store.Save(state, images, commit);
        State = state;
        EnsureUpcoming();
        Save();
    }
    public static string OccurrenceId(string eventId, DateOnly day) => Convert.ToHexString(
        System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(eventId + ":" + day.ToString("yyyy-MM-dd"))))[..32].ToLowerInvariant();

    private ActivityRecord Snapshot(TaskItem task, ActivityKind kind)
    {
        var notes = EventNotesFor(task);
        return new()
        {
            TaskId = task.Id, Kind = kind, Day = Today, At = _clock.Now,
            Title = task.Title, Notes = notes?.Shared.Text ?? task.Notes,
            ImageIds = [.. (notes?.Shared.ImageIds ?? task.ImageIds)],
            OccurrenceNote = notes is { } pair ? new(pair.Occurrence.Text, [.. pair.Occurrence.ImageIds]) : null,
            ScheduledDate = task.ScheduledDate, IsImportant = task.IsImportant, Color = task.Color
        };
    }
    public IReadOnlyList<NoteImage> GetNoteImages(IEnumerable<string> ids) => _store.GetNoteImages(ids);
    public void ExportBackup(string path) => _store.ExportBackup(path, State);

    private static List<string> PrepareImages(IReadOnlyList<NoteImage>? images)
    {
        var list = images ?? [];
        foreach (var image in list) image.Validate();
        var ids = list.Select(i => i.Id).ToList(); NoteImage.ValidateIds(ids); return ids;
    }
    private static void ValidateTitle(string title)
    {
        if (string.IsNullOrWhiteSpace(title)) throw new ArgumentException("请填写标题。");
        if (title.Trim().Length > 500) throw new ArgumentException("标题最多 500 个字符。");
    }
}
