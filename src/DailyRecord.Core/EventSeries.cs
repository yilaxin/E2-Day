namespace DailyRecord.Core;

// Count covers this definition. Offset preserves the displayed number after editing a series from one occurrence onward.
public sealed record EventSeries(int Count, int Offset, int NominalDay, string? PreviousId = null, bool Closed = false);

public static class EventSessions
{
    public static bool Repeats(RepeatRule repeat) => repeat is RepeatRule.Weekly or RepeatRule.Monthly or RepeatRule.Yearly or RepeatRule.LunarYearly;

    public static int Index(EventDefinition ev, DateOnly day) => ev.Repeat switch
    {
        RepeatRule.Weekly => (day.DayNumber - ev.StartDate.DayNumber) / 7,
        RepeatRule.Monthly => (day.Year - ev.StartDate.Year) * 12 + day.Month - ev.StartDate.Month,
        RepeatRule.Yearly => day.Year - ev.StartDate.Year,
        RepeatRule.LunarYearly => LunarYear(day) - LunarYear(ev.StartDate),
        _ => throw new ArgumentException("请选择循环事件。")
    };

    private static int LunarYear(DateOnly date) => LunarDates.FromSolar(date)?.Year ?? throw new ArgumentException("日期超出农历支持范围。");

    public static DateOnly DateAt(EventDefinition ev, int index, int nominalDay)
    {
        if (index < 0 || index > 11000) throw new ArgumentException("场次超出日历支持范围。");
        var start = ev.StartDate;
        DateOnly day;
        if (ev.Repeat == RepeatRule.Weekly) day = start.AddDays(index * 7);
        else if (ev.Repeat == RepeatRule.LunarYearly)
            day = LunarDates.ToSolar(LunarYear(start) + index, ev.LunarMonth, ev.LunarDay) ?? throw new ArgumentException("末场超出农历支持范围。");
        else if (ev.Repeat is RepeatRule.Monthly or RepeatRule.Yearly)
        {
            var month = ev.Repeat == RepeatRule.Monthly ? start.AddMonths(index) : start.AddYears(index);
            day = new(month.Year, month.Month, Math.Min(nominalDay, DateTime.DaysInMonth(month.Year, month.Month)));
        }
        else throw new ArgumentException("请选择循环事件。");
        if (day.Year is < 1901 or > 2100) throw new ArgumentException("场次日期须在 1901 至 2100 年之间。");
        return day;
    }

    public static void SetCount(EventDefinition ev, int? count, int offset = 0, string? previousId = null, int? nominalDay = null)
    {
        if (count is null) return;
        if (count < 1 || count > 11000 || offset < 0 || offset > 11000 - count)
            throw new ArgumentException("请输入有效的正整数场次，末场须在 2100 年内。");
        var nominal = nominalDay ?? ev.StartDate.Day;
        var end = DateAt(ev, count.Value - 1, nominal);
        ev.Series = new(count.Value, offset, nominal, previousId);
        ev.EndDate = end;
    }

    public static string? Label(EventDefinition? ev, DateOnly? occurrence)
    {
        if (ev?.Series is not { } series || occurrence is not { } day) return null;
        var n = Index(ev, day) + 1;
        return $"第 {series.Offset + n}/{series.Offset + series.Count} 次" + (n == series.Count ? " · 最后一场" : "");
    }
}

public sealed partial class TaskService
{
    public static EventDefinition PreviewSeries(DateOnly date, RepeatRule repeat, int count, EventDefinition? previous = null, DateOnly? occurrence = null)
    {
        var ev = CreateDefinition("预览", "", date, EventImportance.Normal, repeat);
        if (previous?.Repeat == repeat && occurrence == date)
        {
            ev.LunarMonth = previous.LunarMonth; ev.LunarDay = previous.LunarDay;
            ev.StartDate = date;
            EventSessions.SetCount(ev, count, nominalDay: previous.Series?.NominalDay ?? previous.StartDate.Day);
        }
        else EventSessions.SetCount(ev, count);
        return ev;
    }

    public string? SessionLabel(TaskItem task) => task.EventId is null ? null : EventSessions.Label(Definition(task), task.OccurrenceDate);

    public DateOnly DecisionDay(EventDefinition ev) => State.Tasks.FirstOrDefault(t => t.EventId == ev.Id && t.OccurrenceDate == ev.EndDate)?.ScheduledDate ?? ev.EndDate!.Value;

    public bool CanDecideSeries(EventDefinition ev) => ev.Series is { Closed: false } && ev.EndDate is not null && DecisionDay(ev) <= Today;
    public IEnumerable<EventDefinition> SeriesDecisions() => State.Events.Where(CanDecideSeries);

    public DateOnly NextSeriesStart(EventDefinition ev)
    {
        var from = EarliestRenewal(ev);
        var index = Math.Max(ev.Series!.Count, EventSessions.Index(ev, from));
        var next = EventSessions.DateAt(ev, index, ev.Series.NominalDay);
        return next >= from ? next : EventSessions.DateAt(ev, index + 1, ev.Series.NominalDay);
    }

    private DateOnly EarliestRenewal(EventDefinition ev)
    {
        var end = ev.EndDate!.Value;
        var actual = DecisionDay(ev);
        var afterLast = (actual > end ? actual : end).AddDays(1);
        return Today > afterLast ? Today : afterLast;
    }

    public EventDefinition PreviewRenewal(EventDefinition ev, DateOnly start, int count)
    {
        if (!CanDecideSeries(ev) || start < EarliestRenewal(ev)) throw new ArgumentException("续排须从今天或之后开始，并晚于原末场。");
        var regular = EventSessions.DateAt(ev, EventSessions.Index(ev, start), ev.Series!.NominalDay) == start;
        var next = PreviewSeries(start, ev.Repeat, count, regular ? ev : null, start);
        if (next.StartDate != start) throw new ArgumentException("请选择对应农历日的常规月份。");
        var notes = SharedNoteForEditor(ev);
        next.Title = ev.Title; next.Notes = notes.Text; next.ImageIds = [.. notes.ImageIds];
        next.Importance = ev.Importance; next.IsImportant = ev.IsImportant; next.Color = ev.Color;
        next.Series = next.Series! with { PreviousId = ev.Id };
        return next;
    }

    public void RenewSeries(EventDefinition ev, DateOnly start, int count)
    {
        var next = PreviewRenewal(ev, start, count);
        ev.Series = ev.Series! with { Closed = true };
        State.Events.Add(next); EnsureUpcoming(); EnsureOccurrence(next, next.StartDate); Save();
    }

    private static void AppendSessionCore(EventDefinition ev, TaskItem task, EventSeries series)
    {
        if (task.ReplacementAppended) throw new ArgumentException("这场已追加过补场。");
        EventSessions.SetCount(ev, series.Count + 1, series.Offset, series.PreviousId, series.NominalDay);
        task.ReplacementAppended = true;
    }

    public void AppendCancelledSession(TaskItem task)
    {
        if (task.State != TaskState.Cancelled || Definition(task) is not { Series: { Closed: false } series } ev)
            throw new ArgumentException("只能给当前系列中已取消的场次补场。");
        AppendSessionCore(ev, task, series); EnsureUpcoming(); Save();
    }

    public void FinishSeries(EventDefinition ev)
    {
        if (!CanDecideSeries(ev)) throw new ArgumentException("该系列当前无需处理。");
        ev.Series = ev.Series! with { Closed = true }; Save();
    }
}
