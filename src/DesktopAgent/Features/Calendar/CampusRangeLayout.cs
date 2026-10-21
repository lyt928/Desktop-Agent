using System;
using System.Collections.Generic;
using System.Linq;

namespace DesktopAgent.Features.Calendar;

internal readonly record struct CampusRange(Guid Id, DateOnly Start, DateOnly End);
internal readonly record struct CampusWeekBar(Guid Id, int FirstColumn, int LastColumn, int Lane, int ColorIndex);

internal static class CampusRangeLayout
{
    public static IReadOnlyDictionary<Guid, int> AssignColors(IEnumerable<CampusRange> ranges)
    {
        var assigned = new List<(CampusRange Range, int Color)>();
        var colors = new Dictionary<Guid, int>();
        foreach (var range in ranges.OrderBy(value => value.Start).ThenBy(value => value.End).ThenBy(value => value.Id))
        {
            var used = assigned.Where(value => value.Range.Start <= range.End && range.Start <= value.Range.End)
                .Select(value => value.Color).ToHashSet();
            int color = 0;
            while (used.Contains(color)) color++;
            assigned.Add((range, color));
            colors.Add(range.Id, color);
        }
        return colors;
    }

    public static IReadOnlyList<CampusWeekBar> PlaceWeek(DateOnly weekStart, IEnumerable<CampusRange> ranges,
        IReadOnlyDictionary<Guid, int> colors)
    {
        var laneEnds = new List<int>();
        var bars = new List<CampusWeekBar>();
        foreach (var range in ranges.Where(value => value.Start <= weekStart.AddDays(6) && value.End >= weekStart)
            .OrderBy(value => value.Start).ThenBy(value => value.End).ThenBy(value => value.Id))
        {
            int first = Math.Max(0, range.Start.DayNumber - weekStart.DayNumber);
            int last = Math.Min(6, range.End.DayNumber - weekStart.DayNumber);
            int lane = laneEnds.FindIndex(end => end < first);
            if (lane < 0) { lane = laneEnds.Count; laneEnds.Add(last); }
            else laneEnds[lane] = last;
            bars.Add(new CampusWeekBar(range.Id, first, last, lane, colors[range.Id]));
        }
        return bars;
    }
}
