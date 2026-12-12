using System.Globalization;

static class DailyRefresh
{
    internal static bool Valid(string value) => TimeOnly.TryParseExact(value, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out _);
    internal static DateTime? Next(string? value, DateTime now)
    {
        if (value == null) return null;
        var time = TimeOnly.ParseExact(value, "HH:mm", CultureInfo.InvariantCulture);
        var next = now.Date.Add(time.ToTimeSpan());
        return next <= now ? next.AddDays(1) : next;
    }
}
