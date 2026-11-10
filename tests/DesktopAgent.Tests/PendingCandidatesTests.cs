using DesktopAgent.Features.Dashboard;
using Xunit;

namespace DesktopAgent.Tests;

public class PendingCandidatesTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 11, 10, 0, 0, TimeSpan.FromHours(9));

    private static PendingCandidate Added(string title, TimeSpan ago) =>
        new(title, "b", title, "deadline", "2026-11-20", null, "공지.pdf", 1, Now - ago);

    [Fact]
    public void Kept_for_less_than_seven_days_and_dropped_at_seven()
    {
        var kept = PendingCandidates.Prune(new[]
        {
            Added("방금", TimeSpan.Zero),
            Added("6일 23시간 59분", TimeSpan.FromDays(7) - TimeSpan.FromMinutes(1)),
            Added("정확히 7일", TimeSpan.FromDays(7)),
            Added("8일", TimeSpan.FromDays(8)),
        }, Now);

        Assert.Equal(new[] { "방금", "6일 23시간 59분" }, kept.Select(c => c.Title));
    }

    [Fact]
    public void Only_the_newest_fifty_are_kept()
    {
        var many = Enumerable.Range(0, 60).Select(i => Added($"#{i}", TimeSpan.FromMinutes(i)));
        var kept = PendingCandidates.Prune(many, Now);
        Assert.Equal(PendingCandidates.MaxItems, kept.Count);
        Assert.Equal("#0", kept[0].Title);
        Assert.Equal("#49", kept[^1].Title);
    }
}
