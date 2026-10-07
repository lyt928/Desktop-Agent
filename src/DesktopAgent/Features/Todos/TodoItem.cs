using System;

namespace DesktopAgent.Features.Todos;

internal sealed class TodoItem
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Title { get; set; } = "";
    public DateTime? DueDate { get; set; }
    public bool Completed { get; set; }
    public bool Archived { get; set; }
    public bool Deleted { get; set; }
}
