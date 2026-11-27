namespace Island.Lab.Auto;

/// <summary>
/// "Every day": when a skill is next due. A run that was missed because the PC was off or asleep is still done when
/// it comes back soon after; one that is hours late is not sprung on you (it is skipped until its next time, and
/// he says so).
/// </summary>
public static class Schedule
{
    /// <summary>How late a run may still start by itself.</summary>
    public static readonly TimeSpan Grace = TimeSpan.FromHours(2);

    public enum State { NotYet, Due, Missed }

    static bool Time(string at, out TimeSpan t)
    {
        t = default;
        var p = at.Trim().Split(':');
        if (p.Length != 2 || !int.TryParse(p[0], out int h) || !int.TryParse(p[1], out int m) || h is < 0 or > 23 || m is < 0 or > 59) return false;
        t = new TimeSpan(h, m, 0);
        return true;
    }

    /// <summary>The moment a skill should next run (it may already be past: then it is due). Null: it has no schedule.</summary>
    public static DateTime? Next(ScheduleSpec s, DateTime now)
    {
        switch (s.Kind)
        {
            case "daily":
            {
                if (!Time(s.At, out var at)) return null;
                var today = now.Date + at;
                // (a schedule that was just made does not fire for a time of day that has already gone by)
                if (s.LastRun == default) return today > now ? today : today.AddDays(1);
                return s.LastRun < today ? today : today.AddDays(1);
            }
            case "every":
                if (s.Minutes <= 0) return null;
                return (s.LastRun == default ? now : s.LastRun).AddMinutes(s.Minutes);
        }
        return null;
    }

    public static State Check(ScheduleSpec s, DateTime now)
    {
        if (Next(s, now) is not { } due || due > now) return State.NotYet;
        // (a job that repeats every so often is never "missed": it simply runs again)
        return s.Kind == "daily" && now - due > Grace ? State.Missed : State.Due;
    }

    /// <summary>"Every day at 07:30", "Every 30 minutes", "".</summary>
    public static string Words(ScheduleSpec s) => s.Kind switch
    {
        "daily" => Time(s.At, out _) ? $"Every day at {s.At}" : "",
        "every" => s.Minutes <= 0 ? "" : s.Minutes % 60 == 0 ? (s.Minutes == 60 ? "Every hour" : $"Every {s.Minutes / 60} hours") : $"Every {s.Minutes} minutes",
        _ => "",
    };
}
