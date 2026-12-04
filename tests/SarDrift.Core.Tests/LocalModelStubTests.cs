using SarDrift.Core.Parsing;
using Xunit;

namespace SarDrift.Core.Tests;

public class LocalModelStubTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 5, 18, 0, 0, TimeSpan.FromHours(8));
    private readonly LocalModelStub _stub = new(Now);

    [Fact]
    public void ParsesFullIncidentUtterance()
    {
        var turn = _stub.Respond("14时30分, 北纬28度15分东经122度30分, 一名落水人员, 西北风6级, 流向120度流速1.5节");
        Assert.True(turn.IsToolCall);
        Assert.Equal("ComputeDrift", turn.ToolName);
        var a = turn.ToolArgs!;
        Assert.Equal(28.25, (double)a["lat"]!, 4);
        Assert.Equal(122.5, (double)a["lon"]!, 4);
        Assert.Equal("PersonInWater", a["target"]);
        Assert.Equal(315.0, (double)a["windFromDeg"]!);
        Assert.Equal(24.0, (double)a["windKnots"]!);   // 6级 ≈ 24节
        Assert.Equal(120.0, (double)a["currentSetDeg"]!);
        Assert.Equal(1.5, (double)a["currentDriftKnots"]!);
    }

    [Fact]
    public void DistinguishesTargetTypes()
    {
        Assert.Equal("LifeRaft", _stub.Respond("10时, 28.1N 122.1E, 救生筏一只, 东风3级").ToolArgs!["target"]);
        Assert.Equal("SmallFishingBoat", _stub.Respond("10时, 28.1N 122.1E, 小渔船失联, 东风3级").ToolArgs!["target"]);
        Assert.Equal("PersonInWater", _stub.Respond("10时, 28.1N 122.1E, 有人落水, 东风3级").ToolArgs!["target"]);
    }

    [Fact]
    public void ParsesSightingWithReliability()
    {
        var turn = _stub.Respond("15时20分在北纬28度12分东经122度31分发现疑似目标");
        Assert.Equal("AddSighting", turn.ToolName);
        Assert.Equal(0.4, (double)turn.ToolArgs!["reliability"]!); // “疑似” → 低可信
        Assert.Equal(28.2, (double)turn.ToolArgs["lat"]!, 4);
    }

    [Fact]
    public void ParsesUnitsAndDefersPlan()
    {
        var turn = _stub.Respond("海巡01扫海宽度0.5海里速度18节, 渔政02扫海宽度0.3海里速度12节, 制定搜寻方案");
        Assert.Equal("RegisterUnits", turn.ToolName);
        Assert.NotNull(_stub.ConsumePendingPlan());
        Assert.Null(_stub.ConsumePendingPlan()); // 只能消费一次
    }

    [Fact]
    public void ExplicitPatternPassesThrough()
    {
        var turn = _stub.Respond("制定扇形搜寻方案");
        Assert.Equal("PlanSearch", turn.ToolName);
        Assert.Equal("SectorSearch", turn.ToolArgs!["pattern"]);
    }

    [Fact]
    public void MissingPosition_GivesGuidanceNotToolCall()
    {
        var turn = _stub.Respond("14时有人落水, 西北风6级");
        Assert.False(turn.IsToolCall);
        Assert.Contains("位置", turn.Narrative);
    }

    [Fact]
    public void AfternoonTime_ConvertedTo24Hour()
    {
        var turn = _stub.Respond("下午3时, 28.1N 122.1E, 有人落水, 东风3级");
        var lkp = DateTimeOffset.Parse((string)turn.ToolArgs!["lkpTime"]!);
        Assert.Equal(15, lkp.Hour);
    }
}
