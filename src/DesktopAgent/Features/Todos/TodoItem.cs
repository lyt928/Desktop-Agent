using System;

namespace DesktopAgent.Features.Todos;

internal sealed class TodoItem
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Title { get; set; } = "";
    public string? Body { get; set; }
    public DateTime? DueDate { get; set; }
    public DateTimeOffset? DueAt { get; set; }
    public string? TimeZoneId { get; set; }
    public bool ReminderEnabled { get; set; }
    public DateTimeOffset? RemindAt { get; set; }
    public bool Completed { get; set; }
    public bool Archived { get; set; }
    public bool Deleted { get; set; }
    // 7-1c: edited in the shared to-do panel (calendar and to-do tabs).
    public string? Location { get; set; }
    /// <summary>Series start of a repeating to-do (work_items.start_at_utc). Other to-dos keep their start in Body.</summary>
    public DateTimeOffset? StartAt { get; set; }
    /// <summary>Read only here; repeating to-dos come from other sources and keep their rule.</summary>
    public string? RecurrenceRule { get; set; }
}
