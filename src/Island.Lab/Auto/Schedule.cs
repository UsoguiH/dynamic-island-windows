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
            case "days":
            {
                if (!Time(s.At, out var at)) return null;
                int mask = s.Kind == "daily" ? 127 : s.Days & 127;
                if (mask == 0) return null;
                // the first of its days, from today on, whose time has not had its turn
                // (a schedule that was just made does not fire for a time of day that has already gone by)
                for (int d = 0; d <= 7; d++)
                {
                    var day = now.Date.AddDays(d) + at;
                    if ((mask & (1 << Day(day))) == 0) continue;
                    if (s.LastRun == default ? day > now : s.LastRun < day) return day;
                }
                return null;
            }
            case "every":
                if (s.Minutes <= 0) return null;
                return (s.LastRun == default ? now : s.LastRun).AddMinutes(s.Minutes);
        }
        return null;
    }

    /// <summary>The day of the week, Monday 0 to Sunday 6.</summary>
    public static int Day(DateTime d) => ((int)d.DayOfWeek + 6) % 7;

    public static readonly string[] DayNames = ["Mon", "Tue", "Wed", "Thu", "Fri", "Sat", "Sun"];

    public static State Check(ScheduleSpec s, DateTime now)
    {
        if (Next(s, now) is not { } due || due > now) return State.NotYet;
        // (a job that repeats every so often is never "missed": it simply runs again)
        return s.Kind is "daily" or "days" && now - due > Grace ? State.Missed : State.Due;
    }

    /// <summary>"Mon, Wed, Fri", "Weekdays", "Weekends", "Every day".</summary>
    public static string DaysWords(int mask) => (mask & 127) switch
    {
        127 => "Every day",
        31 => "Weekdays",
        96 => "Weekends",
        0 => "No day",
        var m => string.Join(", ", Enumerable.Range(0, 7).Where(d => (m & (1 << d)) != 0).Select(d => DayNames[d])),
    };

    /// <summary>When it next runs, in words: "today at 21:00", "tomorrow at 09:00", "Monday at 09:00", "in 25 min"; "" when it has no schedule.</summary>
    public static string NextWords(ScheduleSpec s, DateTime now)
    {
        if (Next(s, now) is not { } due) return "";
        if (s.Kind == "every")
        {
            double min = Math.Max(0, (due - now).TotalMinutes);
            return min < 1 ? "in a moment" : min < 90 ? $"in {Math.Round(min):0} min" : $"in {Math.Round(min / 60):0} h";
        }
        if (due <= now) return "now";
        int days = (due.Date - now.Date).Days;
        return (days == 0 ? "today" : days == 1 ? "tomorrow" : due.DayOfWeek.ToString()) + $" at {due:HH:mm}";
    }

    /// <summary>"Every day at 07:30", "Weekdays at 07:30", "Every 30 minutes", "".</summary>
    public static string Words(ScheduleSpec s) => s.Kind switch
    {
        "daily" => Time(s.At, out _) ? $"Every day at {s.At}" : "",
        "days" => Time(s.At, out _) && (s.Days & 127) != 0 ? $"{DaysWords(s.Days)} at {s.At}" : "",
        "every" => s.Minutes <= 0 ? "" : s.Minutes % 60 == 0 ? (s.Minutes == 60 ? "Every hour" : $"Every {s.Minutes / 60} hours") : $"Every {s.Minutes} minutes",
        _ => "",
    };
}
