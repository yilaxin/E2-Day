namespace DailyRecord.Core;

public sealed record EventNote(string Text, List<string> ImageIds);
public sealed record NoteDraft(string Text, IReadOnlyList<NoteImage> Images);
public sealed record RecurringNoteDraft(NoteDraft Series, NoteDraft Occurrence);

public sealed partial class TaskService
{
    private string NoteSeriesKey(EventDefinition definition)
    {
        var seen = new HashSet<string>();
        while (seen.Add(definition.Id))
        {
            if (definition.NoteSeriesId is { } key) return key;
            if (definition.Series?.PreviousId is not { } previous ||
                State.Events.FirstOrDefault(e => e.Id == previous) is not { } parent) break;
            definition = parent;
        }
        return definition.Id;
    }

    public EventNote SharedNoteForEditor(EventDefinition definition)
    {
        var key = NoteSeriesKey(definition);
        var latest = State.Events.LastOrDefault(e => EventSessions.Repeats(e.Repeat) && NoteSeriesKey(e) == key) ?? definition;
        return new(latest.Notes, latest.ImageIds);
    }

    public (EventNote Shared, EventNote Occurrence)? EventNotesFor(TaskItem task)
    {
        return Definition(task) is { } ev && EventSessions.Repeats(ev.Repeat)
            ? ResolveEventNotes(task, ev)
            : task.OccurrenceNote is { } occurrence ? (new(task.Notes, task.ImageIds), occurrence) : null;
    }

    private static (EventNote Shared, EventNote Occurrence) ResolveEventNotes(TaskItem task, EventDefinition ev)
    {
        if (task.OccurrenceNote is { } occurrence)
            return (task.State == TaskState.Open ? new(ev.Notes, ev.ImageIds) : new(task.Notes, task.ImageIds), occurrence);

        // Legacy occurrences had one field. Values matching the rule are inherited, while
        // differing text and extra images belong to the occurrence. Keep a closed task's
        // original content even when the current rule contains additional information.
        var inherited = task.Notes == ev.Notes;
        var shared = task.State == TaskState.Open ? new EventNote(ev.Notes, ev.ImageIds) :
            new EventNote(inherited ? task.Notes : "", task.ImageIds.Intersect(ev.ImageIds).ToList());
        return (shared, new(inherited ? "" : task.Notes, task.ImageIds.Except(ev.ImageIds).ToList()));
    }

    private static EventNote CaptureNote(NoteDraft draft) => new(draft.Text.Trim(), PrepareImages(draft.Images));

    private static bool SameNote(EventNote left, EventNote right) =>
        left.Text == right.Text && left.ImageIds.SequenceEqual(right.ImageIds);

    private void UpdateSharedNote(EventDefinition definition, EventNote note)
    {
        var key = NoteSeriesKey(definition);
        var related = State.Events.Where(e => EventSessions.Repeats(e.Repeat) && NoteSeriesKey(e) == key).ToDictionary(e => e.Id);
        foreach (var task in State.Tasks)
        {
            if (task.EventId is not { } id || !related.TryGetValue(id, out var ev)) continue;
            var current = ResolveEventNotes(task, ev);
            task.OccurrenceNote = current.Occurrence;
            var shared = task.State == TaskState.Open ? note : current.Shared;
            task.Notes = shared.Text; task.ImageIds = [.. shared.ImageIds];
        }
        foreach (var ev in related.Values)
        {
            ev.Notes = note.Text; ev.ImageIds = [.. note.ImageIds];
        }
    }

    public void EditArchivedEventNotes(TaskItem task, string title, DateOnly date, bool important, RecurringNoteDraft notes)
    {
        ValidateTitle(title);
        var shared = CaptureNote(notes.Series);
        var occurrence = CaptureNote(notes.Occurrence);
        var ev = Definition(task) ?? throw new ArgumentException("未找到对应的循环事件。");
        var historical = ResolveEventNotes(task, ev).Shared;
        if (!SameNote(shared, SharedNoteForEditor(ev))) UpdateSharedNote(ev, shared);
        task.Title = title.Trim(); task.ScheduledDate = date; task.IsImportant = important; task.HasOverride = true;
        task.Notes = historical.Text; task.ImageIds = [.. historical.ImageIds]; task.OccurrenceNote = occurrence;
        Save(notes.Series.Images.Concat(notes.Occurrence.Images));
    }
}
