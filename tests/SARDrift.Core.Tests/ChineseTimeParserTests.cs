using SARDrift.Core.Agent;
using Xunit;

namespace SARDrift.Core.Tests;

public class ChineseTimeParserTests
{
    private static readonly DateTimeOffset Now =
        new(2026, 12, 4, 10, 0, 0, TimeSpan.FromHours(8));

    [Fact]
    public void Parses_MonthDay_Clock_WithPeriod()
    {
        var t = ChineseTimeParser.TryParse("落水时间是12月4日早上6点05分", Now);
        Assert.NotNull(t);
        Assert.Equal(new DateTimeOffset(2026, 12, 4, 6, 5, 0, TimeSpan.FromHours(8)), t);
    }

    [Fact]
    public void Parses_HourMinute_WithShi()
    {
        var t = ChineseTimeParser.TryParse("08时40分收到报告", Now);
        Assert.NotNull(t);
        Assert.Equal(8, t!.Value.Hour);
        Assert.Equal(40, t.Value.Minute);
        Assert.Equal(2026, t.Value.Year);
    }

    [Fact]
    public void Parses_ChineseNumeral_Clock()
    {
        var t = ChineseTimeParser.TryParse("上午八点二十分", Now);
        Assert.NotNull(t);
        Assert.Equal(8, t!.Value.Hour);
        Assert.Equal(20, t.Value.Minute);
    }

    [Fact]
    public void Parses_Relative_HoursAgo()
    {
        var t = ChineseTimeParser.TryParse("3小时前落水", Now);
        Assert.NotNull(t);
        Assert.Equal(new DateTimeOffset(2026, 12, 4, 7, 0, 0, TimeSpan.FromHours(8)), t);
    }

    [Fact]
    public void Afternoon_PM_AdjustsHour()
    {
        var t = ChineseTimeParser.TryParse("昨天下午3点半", Now);
        Assert.NotNull(t);
        Assert.Equal(2026, t!.Value.Year);
        Assert.Equal(12, t.Value.Month);
        Assert.Equal(3, t.Value.Day);
        Assert.Equal(15, t.Value.Hour);
        Assert.Equal(30, t.Value.Minute);
    }
}
