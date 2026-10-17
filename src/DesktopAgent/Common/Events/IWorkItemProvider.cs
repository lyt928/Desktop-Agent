using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace DesktopAgent.Common.Events;

/// <summary>Persistence contract shared by calendar, todos, and sticky notes.</summary>
public interface IWorkItemProvider
{
    Task InitializeAsync(CancellationToken cancellationToken = default);
    Task<IReadOnlyList<WorkItem>> ListAsync(WorkItemQuery? query = null, CancellationToken cancellationToken = default);
    Task<WorkItem?> GetAsync(Guid id, CancellationToken cancellationToken = default);
    Task CreateAsync(WorkItem item, CancellationToken cancellationToken = default);
    Task<bool> UpdateAsync(WorkItem item, CancellationToken cancellationToken = default);
    Task<bool> DeleteAsync(Guid id, CancellationToken cancellationToken = default);
}
