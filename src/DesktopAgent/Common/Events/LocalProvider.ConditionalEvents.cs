using System;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Data.Sqlite;

namespace DesktopAgent.Common.Events;

public sealed partial class LocalProvider : IConditionalWorkItemProvider
{
    public async Task<bool> UpdateIfUnchangedAsync(WorkItem expected, WorkItem replacement, CancellationToken cancellationToken = default)
    {
        if (expected.Id != replacement.Id || expected.Type != WorkItemType.Event || replacement.Type != WorkItemType.Event)
            throw new ArgumentException("일정 대상이 일치하지 않습니다.");
        WorkItem next = (replacement with { UpdatedAt = DateTimeOffset.UtcNow }).NormalizeAndValidate();
        await InitializeAsync(cancellationToken).ConfigureAwait(false);
        return await Task.Run(() => ChangeIfUnchanged(expected, next, cancellationToken), cancellationToken).ConfigureAwait(false);
    }

    public async Task<bool> DeleteIfUnchangedAsync(WorkItem expected, CancellationToken cancellationToken = default)
    {
        if (expected.Type != WorkItemType.Event) throw new ArgumentException("일정만 삭제할 수 있습니다.");
        await InitializeAsync(cancellationToken).ConfigureAwait(false);
        return await Task.Run(() => ChangeIfUnchanged(expected, null, cancellationToken), cancellationToken).ConfigureAwait(false);
    }

    private bool ChangeIfUnchanged(WorkItem expected, WorkItem? next, CancellationToken stop)
    {
        stop.ThrowIfCancellationRequested();
        using var connection = OpenConnection();
        using var transaction = connection.BeginTransaction(deferred: false);
        WorkItem? current;
        using (var read = connection.CreateCommand())
        {
            read.Transaction = transaction;
            read.CommandText = SelectAll + " WHERE id = $id";
            read.Parameters.AddWithValue("$id", expected.Id.ToString("D", CultureInfo.InvariantCulture));
            using var reader = read.ExecuteReader();
            current = reader.Read() ? ReadWorkItem(reader) : null;
        }
        if (current != expected) return false;
        stop.ThrowIfCancellationRequested();
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = next is null ? "DELETE FROM work_items WHERE id = $id" : ConditionalEventUpdateSql;
        if (next is null) command.Parameters.AddWithValue("$id", expected.Id.ToString("D", CultureInfo.InvariantCulture));
        else AddItemParameters(command, next);
        bool changed = command.ExecuteNonQuery() == 1;
        transaction.Commit();
        return changed;
    }

    private const string ConditionalEventUpdateSql = """
        UPDATE work_items SET
            type=$type, title=$title, body=$body, start_at_utc=$start_at,
            end_at_utc=$end_at, all_day=$all_day, start_date=$start_date,
            end_date_exclusive=$end_date_exclusive, time_zone_id=$time_zone_id,
            due_at_utc=$due_at, due_date=$due_date, location=$location,
            recurrence_rule=$recurrence_rule, status=$status, source=$source,
            remind_at_utc=$remind_at, created_at_utc=$created_at, updated_at_utc=$updated_at
        WHERE id=$id;
        """;
}
