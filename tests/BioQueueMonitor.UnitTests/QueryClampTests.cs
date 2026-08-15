using BioQueueMonitor.Web.Api;
using Xunit;

namespace BioQueueMonitor.UnitTests;

public sealed class QueryClampTests
{
    [Theory]
    [InlineData(99999, 1, 500, 500)]
    [InlineData(0, 1, 500, 1)]
    [InlineData(-50, 1, 500, 1)]
    [InlineData(250, 1, 500, 250)]
    [InlineData(9999, 1, 90, 90)]
    public void ClampBoundsValueBetweenMinimumAndMaximum(int value, int minimum, int maximum, int expected)
    {
        Assert.Equal(expected, QueryClamp.Clamp(value, minimum, maximum));
    }
}
