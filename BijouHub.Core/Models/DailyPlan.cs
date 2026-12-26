using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace BijouHub.Models;

// One day's goals and notes. A new day takes over what the last one left unfinished, so the days
// behind it are a record of what got done.
public class DailyPlan
{
    // Local calendar date, yyyy-MM-dd — a plain string so it never shifts with time zones.
    public string Date { get; set; } = "";
    public List<DailyGoal> Goals { get; set; } = new();
    public string? Notes { get; set; }

    // Set once the day has taken over the unfinished goals from the one before.
    public bool CarryOverHandled { get; set; }

    // The day was planned (see Services.MorningPlan), so nothing asks about it again.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public bool Planned { get; set; }

    // How many changes each computer has made to it (see Services.Edits).
    public Dictionary<string, int>? Edits { get; set; }

    // What a later version saved with it, so an older one doesn't drop it.
    [JsonExtensionData] public Dictionary<string, JsonElement>? Extra { get; set; }
}

// Observable so the home checklist updates in place as goals are ticked, starred or linked.
public class DailyGoal : INotifyPropertyChanged
{
    private string _text = "";
    private bool _done;
    private bool _starred;
    private string? _projectId;
    private string? _projectName;

    public string Id { get; set; } = Guid.NewGuid().ToString();
    public DateTime CreatedAt { get; set; } = DateTime.Now;
    public DateTime? CompletedAt { get; set; }

    // Id of the earlier day's goal this was carried over from, if any.
    public string? CarriedFromId { get; set; }

    // Google Tasks ids when goals sync there (null for a goal not yet created on Google).
    public string? TaskId { get; set; }
    public string? ListId { get; set; }

    // What identifies this task from one day to the next: its Google Tasks id, or its own id when it
    // isn't on Google. (Goals fetched from Google get a fresh Id each day.)
    [JsonIgnore] public string StableKey => TaskId ?? Id;

    private double _paceFraction;
    private bool _hasPace;
    private string? _paceText;

    // UI-only: how far along the task's pace is (0-1), whether it has one, and the words for it.
    [JsonIgnore] public double PaceFraction { get => _paceFraction; set => Set(ref _paceFraction, value); }
    [JsonIgnore] public bool HasPace { get => _hasPace; set => Set(ref _hasPace, value); }
    [JsonIgnore] public string? PaceText { get => _paceText; set => Set(ref _paceText, value); }

    private string? _group;
    private string? _chipText;

    // List group from the "GROUP - Name" naming convention (EDITING, STUDY, LIFE…; "" for lists
    // without a prefix). Null means EDITING — BijouHub's own goals.
    public string? Group { get => _group; set => Set(ref _group, value); }

    // UI-only: the list label shown on the goal (adds the group on the All tab).
    [JsonIgnore]
    public string? ChipText
    {
        get => _chipText;
        set
        {
            if (!Set(ref _chipText, value)) return;
            OnPropertyChanged(nameof(ProjectChip));
            OnPropertyChanged(nameof(NoProject));
        }
    }

    // UI-only: what the clickable project chip says. A task with no project invites one.
    [JsonIgnore] public string ProjectChip => string.IsNullOrEmpty(_chipText) ? "＋ Project" : _chipText;
    [JsonIgnore] public bool NoProject => string.IsNullOrEmpty(_chipText);

    private string? _channelColor;

    // UI-only: the color of the channel the goal's project belongs to (#RRGGBB), if any.
    [JsonIgnore] public string? ChannelColor { get => _channelColor; set => Set(ref _channelColor, value); }

    private bool _isEditing;

    // UI-only: the goal's text is open for inline editing.
    [JsonIgnore] public bool IsEditing { get => _isEditing; set => Set(ref _isEditing, value); }

    public string Text { get => _text; set => Set(ref _text, value); }

    // What screen readers announce for the goal's row.
    public override string ToString() => Text;

    public bool Done
    {
        get => _done;
        set
        {
            if (!Set(ref _done, value)) return;
            // Loading from disk sets CompletedAt first — keep it rather than stamping "now".
            if (!value) CompletedAt = null;
            else CompletedAt ??= DateTime.Now;
        }
    }

    // Starred goals are pinned above the rest.
    public bool Starred { get => _starred; set => Set(ref _starred, value); }

    private string? _due;
    private string? _dueTime;
    private string? _dueChip;
    private bool _dueOverdue;

    // The day it's due (yyyy-MM-dd). A later day keeps it off today's list until then (planning
    // tomorrow); null means today's list with no date. Synced as the Google task's due date.
    public string? Due { get => _due; set => Set(ref _due, value); }

    // Time of day it's due (HH:mm), with a reminder. Google Tasks keeps only the date, so the
    // time lives in BijouHub's own copy.
    public string? DueTime { get => _dueTime; set => Set(ref _dueTime, value); }

    // UI-only: the date/time label shown on the goal ("Tomorrow 3:00 PM", "Oct 9"), and whether
    // it's past due.
    [JsonIgnore] public string? DueChip { get => _dueChip; set => Set(ref _dueChip, value); }
    [JsonIgnore] public bool DueOverdue { get => _dueOverdue; set => Set(ref _dueOverdue, value); }

    // When it's due, if it has a time.
    [JsonIgnore]
    public DateTime? DueAt =>
        _dueTime != null && TimeOnly.TryParse(_dueTime, System.Globalization.CultureInfo.InvariantCulture, out var time)
            ? (_due != null && DateOnly.TryParse(_due, System.Globalization.CultureInfo.InvariantCulture, out var day) ? day : DateOnly.FromDateTime(DateTime.Today)).ToDateTime(time)
            : null;

    private string? _myDay;
    private string? _notMyDay;

    // The day (yyyy-MM-dd) it was put on My Day, and the day it was taken off again (see Services.MyDay).
    // Dates rather than a flag, so My Day clears itself overnight with nothing to reset.
    public string? MyDay { get => _myDay; set => Set(ref _myDay, value); }
    public string? NotMyDay { get => _notMyDay; set => Set(ref _notMyDay, value); }

    private bool _isMyDay;

    // UI-only: on My Day today.
    [JsonIgnore] public bool IsMyDay { get => _isMyDay; set => Set(ref _isMyDay, value); }

    private bool _isLeaving;

    // UI-only: just ticked, and still shown for a moment before it goes to Completed.
    [JsonIgnore] public bool IsLeaving { get => _isLeaving; set => Set(ref _isLeaving, value); }

    // Planned for a day after `today` (a yyyy-MM-dd key), so not on that day's list yet.
    public bool IsPlannedAfter(string today) => _due != null && string.CompareOrdinal(_due, today) > 0;

    public string? ProjectId { get => _projectId; set => Set(ref _projectId, value); }

    // Copied at link time so the chip still reads right if the project is later deleted.
    public string? ProjectName
    {
        get => _projectName;
        set
        {
            if (Set(ref _projectName, value)) OnPropertyChanged(nameof(HasProject));
        }
    }

    [JsonIgnore] public bool HasProject => !string.IsNullOrEmpty(_projectName);

    // What a later version saved with it, so an older one doesn't drop it.
    [JsonExtensionData] public Dictionary<string, JsonElement>? Extra { get; set; }

    // Becomes what the same task is elsewhere, but stays itself: its row on screen and a session hold on to it.
    public void Take(DailyGoal other)
    {
        TaskId = other.TaskId;
        ListId = other.ListId;
        CarriedFromId = other.CarriedFromId;
        Group = other.Group;
        if (!IsEditing) Text = other.Text;
        CompletedAt = other.CompletedAt; // first, or ticking it stamps the time now
        Done = other.Done;
        Starred = other.Starred;
        Due = other.Due;
        DueTime = other.DueTime;
        MyDay = other.MyDay;
        NotMyDay = other.NotMyDay;
        ProjectName = other.ProjectName;
        ProjectId = other.ProjectId;
        Extra = other.Extra;
    }

    // The same task on its own, with nothing on screen listening to it.
    public DailyGoal Copy()
    {
        var copy = (DailyGoal)MemberwiseClone();
        copy.PropertyChanged = null;
        return copy;
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

    private bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        OnPropertyChanged(name);
        return true;
    }
}
