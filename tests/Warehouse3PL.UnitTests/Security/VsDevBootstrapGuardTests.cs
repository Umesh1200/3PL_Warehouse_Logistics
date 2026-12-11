using Warehouse3PL.WebApi.Extensions;
using Xunit;

namespace Warehouse3PL.UnitTests.Security;

public class VsDevBootstrapGuardTests
{
    [Theory]
    [InlineData(true, "true", true)]
    [InlineData(true, "TRUE", true)]
    [InlineData(true, " true ", true)]
    [InlineData(true, "false", false)]
    [InlineData(true, "", false)]
    [InlineData(true, null, false)]
    [InlineData(false, "true", false)]
    [InlineData(false, "TRUE", false)]
    [InlineData(false, null, false)]
    public void ShouldRun_EnforcesEffectiveDevelopmentAndExplicitOptIn(
        bool isEffectiveDevelopment,
        string? bootstrapOptIn,
        bool expected)
    {
        var actual = VsDevBootstrapGuard.ShouldRun(isEffectiveDevelopment, bootstrapOptIn);
        Assert.Equal(expected, actual);
    }
}
