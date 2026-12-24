using System.Globalization;

namespace BonDemo.Services;

/// <summary>The database keeps UTC times; pages show Egypt's.</summary>
public static class CairoTime
{
    private static readonly TimeZoneInfo Zone = TimeZoneInfo.FindSystemTimeZoneById("Africa/Cairo");

    public static string Format(DateTime utc) =>
        TimeZoneInfo.ConvertTimeFromUtc(utc, Zone).ToString("yyyy/MM/dd HH:mm", CultureInfo.InvariantCulture);
}
