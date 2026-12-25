using Microsoft.AspNetCore.Http;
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

    [Fact]
    public void StartupReadinessState_Returns503UntilMarkedReadyAnd200AfterMarkReady()
    {
        var state = new StartupReadinessState();

        Assert.False(state.IsReady);
        var initialResult = Assert.IsAssignableFrom<IStatusCodeHttpResult>(state.ToHttpResult());
        Assert.Equal(StatusCodes.Status503ServiceUnavailable, initialResult.StatusCode);

        state.MarkFailed("DATABASE_INITIALIZATION_FAILED");
        Assert.False(state.IsReady);
        Assert.Equal("DATABASE_INITIALIZATION_FAILED", state.SanitizedReason);
        var failedResult = Assert.IsAssignableFrom<IStatusCodeHttpResult>(state.ToHttpResult());
        Assert.Equal(StatusCodes.Status503ServiceUnavailable, failedResult.StatusCode);

        state.MarkReady();
        Assert.True(state.IsReady);
        Assert.Equal("READY", state.SanitizedReason);
        var readyResult = Assert.IsAssignableFrom<IStatusCodeHttpResult>(state.ToHttpResult());
        Assert.Equal(StatusCodes.Status200OK, readyResult.StatusCode);
    }
}
