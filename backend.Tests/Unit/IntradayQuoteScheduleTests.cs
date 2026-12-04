using FluentAssertions;
using Microsoft.Extensions.Configuration;
using MoneyTracker.Services;
using Xunit;

namespace MoneyTracker.Tests.Unit;

public class IntradayQuoteScheduleTests
{
    private static DateTime T(string s) => DateTime.Parse(s, null, System.Globalization.DateTimeStyles.AdjustToUniversal | System.Globalization.DateTimeStyles.AssumeUniversal);

    [Theory]
    [InlineData("2026-12-04T14:00:00Z", 60, "2026-12-04T15:00:00Z")]   // exactly on the hour -> the next hour
    [InlineData("2026-12-04T14:37:12Z", 60, "2026-12-04T15:00:00Z")]
    [InlineData("2026-12-04T14:37:12Z", 15, "2026-12-04T14:45:00Z")]
    [InlineData("2026-12-04T23:59:30Z", 15, "2026-12-05T00:00:00Z")]
    [InlineData("2026-12-04T14:37:12Z", 1, "2026-12-04T14:38:00Z")]
    public void Next_run_is_lined_up_with_the_clock(string now, int minutes, string expected) =>
        IntradayQuoteService.NextRun(T(now), minutes).Should().Be(T(expected));

    [Theory]
    [InlineData(null, 60)]
    [InlineData("0", 0)]
    [InlineData("-5", 0)]
    [InlineData("1", 1)]
    [InlineData("15", 15)]
    [InlineData("99999", 1440)]
    public void Interval_defaults_to_an_hour_with_no_minimum(string? setting, int expected)
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(setting is null ? [] : [new("Prices:RefreshMinutes", setting)]).Build();
        IntradayQuoteService.Minutes(config).Should().Be(expected);
    }
}
