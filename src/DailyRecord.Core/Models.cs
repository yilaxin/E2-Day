using System.Text.Json;
using System.Text.Json.Serialization;

namespace DailyRecord.Core;

public enum EventImportance { Normal, Important, VeryImportant }
public enum RepeatRule { None, Weekly, Monthly, Yearly, LunarYearly, Daily }
public enum TaskState { Open, Completed, Cancelled }
public enum EditScope { ThisOccurrence, ThisAndFuture }
public enum ItemKind { Task, Event, LongTerm }
public enum TaskColor { None, Blue, Purple, Teal, Pink, Gray }
public enum CalendarViewMode { All, HideLongTerm, Plain }
public enum ActivityKind { Viewed, Completed, Cancelled, Ended }

public interface IClock
{
    DateOnly Today { get; }
    DateTimeOffset Now { get; }
}

public sealed class SystemClock : IClock
{
    public DateOnly Today => DateOnly.FromDateTime(DateTime.Now);
    public DateTimeOffset Now => DateTimeOffset.Now;
}

public sealed class EventDefinition
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public EventSeries? Series { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? NoteSeriesId { get; set; }
    public List<LongTermPeriod> LongTermPeriods { get; set; } = [];
    public TaskColor Color { get; set; }
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Title { get; set; } = "";
    public string Notes { get; set; } = "";
    public List<string> ImageIds { get; set; } = [];
    public DateOnly StartDate { get; set; }
    public bool IsImportant { get; set; }
    public DateOnly? EndDate { get; set; }
    public EventImportance Importance { get; set; }
    public RepeatRule Repeat { get; set; }
    public int LunarMonth { get; set; }
    public int LunarDay { get; set; }
}

public sealed class TaskItem
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public EventNote? OccurrenceNote { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public bool ReplacementAppended { get; set; }
    public TaskColor Color { get; set; }
    public bool ColorOverride { get; set; }
    public QuickColorRestore? QuickColorRestore { get; set; }
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string? EventId { get; set; }
    public DateOnly? OccurrenceDate { get; set; }
    public DateOnly ScheduledDate { get; set; }
    public DateOnly OriginalScheduledDate { get; set; }
    public string Title { get; set; } = "";
    public string Notes { get; set; } = "";
    public List<string> ImageIds { get; set; } = [];
    public EventImportance EventImportance { get; set; }
    public bool IsImportant { get; set; }
    public bool HasOverride { get; set; }
    public TaskState State { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateOnly? CompletedOn { get; set; }
    public string ArchiveReason { get; set; } = "";
    public List<OccurrenceLink> ConversionSources { get; set; } = [];
    public CompletionOrigin? CompletedOrigin { get; set; }
    [JsonIgnore] public bool IsEvent => EventId is not null;
}

public sealed record OccurrenceLink(string EventId, DateOnly Day);
public sealed record CompletionOrigin(string? EventId, DateOnly? Day, RepeatRule Repeat);
public sealed record QuickColorRestore(TaskColor AppliedColor, TaskColor PreviousColor, bool PreviousOverride);
public sealed record LongTermPeriod(DateOnly Start, DateOnly? End, bool EndConfirmed = false);

public sealed class ActivityRecord
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public EventNote? OccurrenceNote { get; set; }
    public TaskColor Color { get; set; }
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string TaskId { get; set; } = "";
    public ActivityKind Kind { get; set; }
    public DateOnly Day { get; set; }
    public DateTimeOffset At { get; set; }
    public string Title { get; set; } = "";
    public string Notes { get; set; } = "";
    public List<string> ImageIds { get; set; } = [];
    public DateOnly ScheduledDate { get; set; }
    public bool IsImportant { get; set; }
    public bool Reverted { get; set; }
}

public sealed class UserSettings
{
    public TodayExecutionPlan? ExecutionPlan { get; set; }
    public CalendarViewMode CalendarView { get; set; }
    public CalendarViewMode PreviousCalendarView { get; set; }
    public TaskColor QuickTaskColor { get; set; } = TaskColor.Blue;
    public List<string> TaskColorNames { get; set; } = [.. TaskColors.DefaultNames];
    public int NormalDays { get; set; }
    public int ImportantDays { get; set; } = 3;
    public int VeryImportantDays { get; set; } = 7;
    public int HeatmapLightMax { get; set; } = 1;
    public int HeatmapMediumMax { get; set; } = 3;
    public int HeatmapDarkMax { get; set; } = 6;
    public HeatmapScale CompletionHeatmapScale() => new(HeatmapLightMax, HeatmapMediumMax, HeatmapDarkMax);
    public int LeadDays(EventImportance importance) => importance switch
    {
        EventImportance.Important => ImportantDays,
        EventImportance.VeryImportant => VeryImportantDays,
        _ => NormalDays
    };
    public int MaxLeadDays => Math.Max(NormalDays, Math.Max(ImportantDays, VeryImportantDays));
}

public sealed class NewsArticle
{
    public string Title { get; set; } = "";
    public string Summary { get; set; } = "";
    public string Url { get; set; } = "";
    public string Source { get; set; } = "";
    public string Language { get; set; } = "";
    public DateTimeOffset PublishedAt { get; set; }
}

public sealed class NewsCache
{
    public DateTimeOffset? FetchedAt { get; set; }
    public List<NewsArticle> Articles { get; set; } = [];
}

public sealed class AppState
{
    public int SchemaVersion { get; set; } = 2;
    public List<EventDefinition> Events { get; set; } = [];
    public List<TaskItem> Tasks { get; set; } = [];
    public List<ActivityRecord> Activities { get; set; } = [];
    public UserSettings Settings { get; set; } = new();
    public NewsCache News { get; set; } = new();
}

public static class StateJson
{
    public static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() }
    };
    public static string Serialize(AppState state) => JsonSerializer.Serialize(state, Options);
    public static AppState Deserialize(string json)
    {
        var state = JsonSerializer.Deserialize<AppState>(json, Options)
            ?? throw new InvalidDataException("文件没有有效的数据。");
        Validate(state);
        state.SchemaVersion = 2;
        return state;
    }
    public static void Validate(AppState state)
    {
        if (state.SchemaVersion is not (1 or 2)) throw new InvalidDataException("此数据版本不受支持。");
        if (state.Events is null || state.Tasks is null || state.Activities is null ||
            state.Settings is null || state.News is null || state.News.Articles is null)
            throw new InvalidDataException("数据缺少必要字段。");
        if (state.Events.Any(e => e is null) || state.Tasks.Any(t => t is null) ||
            state.Activities.Any(a => a is null) || state.News.Articles.Any(a => a is null))
            throw new InvalidDataException("数据含有空记录。");
        static void ValidateOccurrenceNote(EventNote? note)
        {
            if (note is null) return;
            if (note.Text is null) throw new InvalidDataException("本次备注文字无效。");
            NoteImage.ValidateIds(note.ImageIds);
        }

        static bool ValidDate(DateOnly date) => date >= new DateOnly(1901, 1, 1) && date <= new DateOnly(2100, 12, 31);
        if (state.Tasks.Select(t => t.Id).Distinct().Count() != state.Tasks.Count ||
            state.Events.Select(e => e.Id).Distinct().Count() != state.Events.Count ||
            state.Activities.Select(a => a.Id).Distinct().Count() != state.Activities.Count)
            throw new InvalidDataException("数据含有重复记录。");
        var events = state.Events.Select(e => e.Id).ToHashSet();
        var tasks = state.Tasks.Select(t => t.Id).ToHashSet();
        foreach (var task in state.Tasks)
        {
            if (!Enum.IsDefined(task.Color) || task.QuickColorRestore is { } restore &&
                (!Enum.IsDefined(restore.AppliedColor) || restore.AppliedColor == TaskColor.None || !Enum.IsDefined(restore.PreviousColor)))
                throw new InvalidDataException("任务分类颜色或恢复信息无效。");
            NoteImage.ValidateIds(task.ImageIds);
            ValidateOccurrenceNote(task.OccurrenceNote);
            if (task.ConversionSources is null || task.ConversionSources.Any(s => s is null || !events.Contains(s.EventId) || !ValidDate(s.Day)) ||
                task.ConversionSources.Distinct().Count() != task.ConversionSources.Count ||
                task.CompletedOrigin is { } origin && (!Enum.IsDefined(origin.Repeat) || origin.EventId is not null && !events.Contains(origin.EventId) ||
                    origin.Day is { } originDay && !ValidDate(originDay) || origin.Repeat == RepeatRule.Daily && (origin.EventId is null || origin.Day is null)))
                throw new InvalidDataException("事项转换来源或完成归属无效。");
            if (string.IsNullOrWhiteSpace(task.Id) || string.IsNullOrWhiteSpace(task.Title) || task.Notes is null ||
                !ValidDate(task.ScheduledDate) || !ValidDate(task.OriginalScheduledDate) ||
                task.OccurrenceDate is { } occurrence && !ValidDate(occurrence) ||
                task.CompletedOn is { } completed && !ValidDate(completed) ||
                !Enum.IsDefined(task.State) || !Enum.IsDefined(task.EventImportance) ||
                task.EventId is not null && (!events.Contains(task.EventId) || task.OccurrenceDate is null) ||
                task.State == TaskState.Completed && task.CompletedOn is null)
                throw new InvalidDataException("任务数据不完整。");
        }
        var sources = state.Tasks.SelectMany(t => t.ConversionSources).ToArray();
        if (sources.Distinct().Count() != sources.Length || sources.Any(s => state.Tasks.Any(t => t.EventId == s.EventId && t.OccurrenceDate == s.Day)))
            throw new InvalidDataException("已转换的安排与原重复安排冲突，请使用新版客户端交换并保留一致的事项版本。");
        foreach (var ev in state.Events)
        {
            if (ev.LongTermPeriods is null || ev.LongTermPeriods.Count > 2000 || ev.Repeat != RepeatRule.Daily && ev.LongTermPeriods.Count > 0)
                throw new InvalidDataException("长期任务阶段数据无效。");
            if (ev.Series is { } series)
            {
                if (!EventSessions.Repeats(ev.Repeat) || series.Count is < 1 or > 11000 || series.Offset < 0 ||
                    series.Offset > 11000 - series.Count || series.NominalDay is < 1 or > 31 || ev.EndDate is null)
                    throw new InvalidDataException("事件场次设置无效。");
                try
                {
                    var last = EventSessions.DateAt(ev, series.Count - 1, series.NominalDay);
                    if (series.Closed ? ev.EndDate > last : ev.EndDate != last) throw new InvalidDataException("场次与结束日期不一致。");
                }
                catch (ArgumentException ex) { throw new InvalidDataException("事件日期无效。", ex); }
            }
            LongTermPeriod? previous = null;
            foreach (var period in ev.LongTermPeriods)
            {
                if (period is null || !ValidDate(period.Start) || period.Start < ev.StartDate ||
                    period.End is { } periodEnd && (!ValidDate(periodEnd) || periodEnd < period.Start && !period.EndConfirmed) ||
                    previous is not null && (previous.End is null || previous.End >= period.Start))
                    throw new InvalidDataException("长期任务阶段日期重叠或无效。");
                previous = period;
            }
            if (ev.NoteSeriesId is { } key && (!EventSessions.Repeats(ev.Repeat) || !events.Contains(key)))
                throw new InvalidDataException("系列备注缺少对应事件。");
            if (!Enum.IsDefined(ev.Color)) throw new InvalidDataException("事件分类颜色无效。");
            NoteImage.ValidateIds(ev.ImageIds);
            if (string.IsNullOrWhiteSpace(ev.Id) || string.IsNullOrWhiteSpace(ev.Title) || ev.Notes is null || !ValidDate(ev.StartDate) ||
                !Enum.IsDefined(ev.Repeat) || !Enum.IsDefined(ev.Importance) ||
                ev.Repeat == RepeatRule.LunarYearly && (LunarDates.FromSolar(ev.StartDate) is null || ev.LunarMonth is < 1 or > 12 || ev.LunarDay is < 1 or > 30))
                throw new InvalidDataException("事件数据不完整。");
        }
        if (state.Tasks.Where(t => t.IsEvent).GroupBy(t => (t.EventId, t.OccurrenceDate)).Any(g => g.Count() > 1))
            throw new InvalidDataException("同一事件出现了重复任务。");
        if (state.Activities.Any(a => !tasks.Contains(a.TaskId) || !Enum.IsDefined(a.Kind) ||
            string.IsNullOrWhiteSpace(a.Title) || a.Notes is null || !ValidDate(a.Day) || !ValidDate(a.ScheduledDate)))
            throw new InvalidDataException("历史记录缺少对应任务。");
        foreach (var activity in state.Activities)
        {
            NoteImage.ValidateIds(activity.ImageIds);
            ValidateOccurrenceNote(activity.OccurrenceNote);
            if (!Enum.IsDefined(activity.Color)) throw new InvalidDataException("历史分类颜色无效。");
        }
        TaskColors.ValidateNames(state.Settings.TaskColorNames);
        if (state.Settings.ExecutionPlan is { } plan && (!ValidDate(plan.Day) || plan.TaskIds is null ||
            plan.TaskIds.Any(string.IsNullOrWhiteSpace) || plan.TaskIds.Distinct(StringComparer.Ordinal).Count() != plan.TaskIds.Count))
            throw new InvalidDataException("今日执行顺序数据无效。");
        if (!Enum.IsDefined(state.Settings.CalendarView) || !Enum.IsDefined(state.Settings.PreviousCalendarView) || state.Settings.PreviousCalendarView == CalendarViewMode.Plain)
            throw new InvalidDataException("日历显示设置无效。");
        if (!Enum.IsDefined(state.Settings.QuickTaskColor) || state.Settings.QuickTaskColor == TaskColor.None)
            throw new InvalidDataException("快捷颜色必须是五种分类颜色之一。");
        if (state.News.Articles.Any(a => string.IsNullOrWhiteSpace(a.Title) || a.Summary is null ||
            a.Url is null || a.Source is null || a.Language is null))
            throw new InvalidDataException("资讯缓存数据无效。");
        if (new[] { state.Settings.NormalDays, state.Settings.ImportantDays, state.Settings.VeryImportantDays }.Any(d => d is < 0 or > 365))
            throw new InvalidDataException("提醒天数必须在 0 到 365 之间。");
        if (!state.Settings.CompletionHeatmapScale().IsValid)
            throw new InvalidDataException(HeatmapScale.ValidationMessage);
    }
}
