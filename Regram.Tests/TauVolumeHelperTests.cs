using Telegram.Tau.Core;
using Xunit;

namespace Regram.Tests;

public class TauVolumeHelperTests
{
    [Theory]
    [InlineData(double.NaN, 0)]
    [InlineData(double.NegativeInfinity, 0)]
    [InlineData(-0.2, 0)]
    [InlineData(0, 0)]
    [InlineData(0.25, 0.015625)]
    [InlineData(0.5, 0.125)]
    [InlineData(0.75, 0.421875)]
    [InlineData(1, 1)]
    [InlineData(1.2, 1)]
    [InlineData(double.PositiveInfinity, 1)]
    public void GainUsesClampedCubicCurve(double position, double expected)
    {
        Assert.Equal(expected, TauVolumeHelper.ToPerceptualGain(position), 12);
    }
}
