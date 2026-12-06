namespace FixtureManagement.Shared.Allocation;

/// <summary>
/// Sunset times, for pitches without floodlights. NOAA's simplified solar equations (accurate to a minute or two –
/// plenty for a kick-off), converted to UK time (GMT / BST).
/// </summary>
public static class Sunset
{
    private static readonly TimeZoneInfo UkTime = FindUkTime();

    /// <summary>Sunset on the date at the place, in UK time. Null if the sun doesn't set that day (not in the UK).</summary>
    public static TimeOnly? On(DateOnly date, double latitude, double longitude)
    {
        var utcMinutes = UtcMinutes(date, latitude, longitude);
        if (utcMinutes is null) return null;
        var utc = DateTime.SpecifyKind(date.ToDateTime(TimeOnly.MinValue).AddMinutes(utcMinutes.Value), DateTimeKind.Utc);
        var local = TimeZoneInfo.ConvertTimeFromUtc(utc, UkTime);
        return TimeOnly.FromDateTime(local);
    }

    /// <summary>Minutes after midnight UTC. Worked out at noon, then again with the sun's position at that time.</summary>
    private static double? UtcMinutes(DateOnly date, double latitude, double longitude)
    {
        var first = UtcMinutes(date, latitude, longitude, 720);
        return first is null ? null : UtcMinutes(date, latitude, longitude, first.Value);
    }

    private static double? UtcMinutes(DateOnly date, double latitude, double longitude, double atMinutes)
    {
        var gamma = 2 * Math.PI / (DateTime.IsLeapYear(date.Year) ? 366 : 365) * (date.DayOfYear - 1 + (atMinutes / 60 - 12) / 24);
        var equationOfTime = 229.18 * (0.000075 + 0.001868 * Math.Cos(gamma) - 0.032077 * Math.Sin(gamma)
                                       - 0.014615 * Math.Cos(2 * gamma) - 0.040849 * Math.Sin(2 * gamma));
        var declination = 0.006918 - 0.399912 * Math.Cos(gamma) + 0.070257 * Math.Sin(gamma)
                          - 0.006758 * Math.Cos(2 * gamma) + 0.000907 * Math.Sin(2 * gamma)
                          - 0.002697 * Math.Cos(3 * gamma) + 0.00148 * Math.Sin(3 * gamma);
        var lat = latitude * Math.PI / 180;
        // 90.833°: the sun's centre just below the horizon, allowing for refraction and the sun's size.
        var cosHourAngle = Math.Cos(90.833 * Math.PI / 180) / (Math.Cos(lat) * Math.Cos(declination)) - Math.Tan(lat) * Math.Tan(declination);
        if (cosHourAngle is < -1 or > 1) return null;
        var hourAngle = Math.Acos(cosHourAngle) * 180 / Math.PI;
        return 720 - 4 * (longitude - hourAngle) - equationOfTime;
    }

    private static TimeZoneInfo FindUkTime()
    {
        foreach (var id in new[] { "Europe/London", "GMT Standard Time" })
            if (TimeZoneInfo.TryFindSystemTimeZoneById(id, out var zone)) return zone;
        return TimeZoneInfo.Utc;
    }
}
