using MyAsset.Models;
using Xunit;

namespace MyAsset.Tests;

public class SmokeTests
{
    [Fact]
    public void Smoke_Builds()
    {
        var p = new Position();
        Assert.Equal(Position.StatusOpen, p.Status);
        Assert.Equal(Position.PlanNone, p.PlanStatus);
    }
}
