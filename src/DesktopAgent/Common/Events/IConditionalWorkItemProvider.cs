using System.Threading;
using System.Threading.Tasks;

namespace DesktopAgent.Common.Events;

public interface IConditionalWorkItemProvider
{
    Task<bool> UpdateIfUnchangedAsync(WorkItem expected, WorkItem replacement, CancellationToken cancellationToken = default);
    Task<bool> DeleteIfUnchangedAsync(WorkItem expected, CancellationToken cancellationToken = default);
}
