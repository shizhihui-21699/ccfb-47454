using SarDrift.Core.Domain;
using SarDrift.Core.Drift;
using SarDrift.Core.Geo;
using Xunit;

namespace SarDrift.Core.Tests;

public class DriftCalculatorTests
{
    private static readonly GeoPoint Lkp = new(28.0, 122.0);
    private static readonly DateTimeOffset T0 = new(2026, 12, 5, 8, 0, 0, TimeSpan.FromHours(8));

    private static DriftRequest Req(
        DistressTargetType target, double hours,
        double windKn = 24, double currentKn = 0,
        double posErr = 0.5, double timeErr = 0.25) =>
        new(Lkp, T0, T0.AddHours(hours), target,
            new WindInput(315, windKn),          // 西北风 → 正下风 135°
            new CurrentInput(120, currentKn),
            posErr, timeErr);

    [Fact]
    public void ZeroWindAndCurrent_StaysAtLkp()
    {
        var r = DriftCalculator.Compute(Req(DistressTargetType.PersonInWater, 3, windKn: 0, currentKn: 0));
        // 仅剩风致漂移常数项 0.07 节 × 3h ≈ 0.21 海里
        Assert.Equal(0.21, r.LeftBranch.DriftDistanceNm, 3);
        Assert.Equal(0.21, r.RightBranch.DriftDistanceNm, 3);
        // 基准中心位于两分支之间, 距落水点不超过分支漂移距离
        Assert.True(Lkp.DistanceTo(r.DatumCenter) < r.LeftBranch.DriftDistanceNm);
    }

    [Fact]
    public void DriftGrowsLinearlyWithDuration()
    {
        var r1 = DriftCalculator.Compute(Req(DistressTargetType.LifeRaft, 2));
        var r2 = DriftCalculator.Compute(Req(DistressTargetType.LifeRaft, 4));
        Assert.Equal(r1.LeftBranch.DriftDistanceNm * 2, r2.LeftBranch.DriftDistanceNm, 3);
    }

    [Fact]
    public void ErrorGrowsWithDriftDuration()
    {
        var short_ = DriftCalculator.Compute(Req(DistressTargetType.PersonInWater, 1));
        var long_ = DriftCalculator.Compute(Req(DistressTargetType.PersonInWater, 8));
        Assert.True(long_.SearchRadiusNm > short_.SearchRadiusNm);
        // 误差下限不小于初始定位误差
        Assert.True(short_.LeftBranch.TotalErrorNm >= 0.5);
    }

    [Fact]
    public void LifeRaftDriftsFasterThanPersonInWater()
    {
        var raft = DriftCalculator.Compute(Req(DistressTargetType.LifeRaft, 3));
        var piw = DriftCalculator.Compute(Req(DistressTargetType.PersonInWater, 3));
        Assert.True(raft.LeewayVelocityKnots.Magnitude > piw.LeewayVelocityKnots.Magnitude);
    }

    [Fact]
    public void DivergenceBranchesStraddleDownwind()
    {
        var r = DriftCalculator.Compute(Req(DistressTargetType.SmallFishingBoat, 3));
        // 无流时两分支漂移方向应分居正下风(135°)两侧
        double leftHdg = r.LeftBranch.DriftVectorNm.HeadingDeg;
        double rightHdg = r.RightBranch.DriftVectorNm.HeadingDeg;
        Assert.True(leftHdg < 135 && rightHdg > 135);
        // 渔船偏转角 45°: 分离明显
        Assert.True(r.LeftBranch.Datum.DistanceTo(r.RightBranch.Datum) > 1.0);
    }

    [Fact]
    public void SeaCurrentAddsVectorially()
    {
        var noCurrent = DriftCalculator.Compute(Req(DistressTargetType.PersonInWater, 2, currentKn: 0));
        var withCurrent = DriftCalculator.Compute(Req(DistressTargetType.PersonInWater, 2, currentKn: 1.5));
        double shift = noCurrent.DatumCenter.DistanceTo(withCurrent.DatumCenter);
        Assert.Equal(1.5 * 2, shift, 1); // 1.5节 × 2小时 ≈ 3海里位移差
    }

    [Fact]
    public void LargerInputErrorsGiveLargerSearchRadius()
    {
        var tight = DriftCalculator.Compute(Req(DistressTargetType.PersonInWater, 2, posErr: 0.2, timeErr: 0.1));
        var loose = DriftCalculator.Compute(Req(DistressTargetType.PersonInWater, 2, posErr: 2.0, timeErr: 1.0));
        Assert.True(loose.SearchRadiusNm > tight.SearchRadiusNm);
    }
}
