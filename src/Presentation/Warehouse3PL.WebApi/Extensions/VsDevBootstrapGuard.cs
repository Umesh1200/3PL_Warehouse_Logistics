using Microsoft.AspNetCore.Http;

namespace Warehouse3PL.WebApi.Extensions;

/// <summary>
/// VS-F03: Guards Visual Studio one-click local infrastructure bootstrap and automatic
/// EF Core migration execution so they run ONLY when the effective ASP.NET Core host
/// environment is Development AND NEXUS_VS_BOOTSTRAP=true is explicitly opted in.
/// Production, Staging, and ordinary CLI runs remain strictly unchanged.
/// </summary>
public static class VsDevBootstrapGuard
{
    public static bool ShouldRun(bool isEffectiveDevelopmentEnvironment, string? vsBootstrapOptInValue)
    {
        return isEffectiveDevelopmentEnvironment &&
               string.Equals(vsBootstrapOptInValue?.Trim(), "true", StringComparison.OrdinalIgnoreCase);
    }
}

/// <summary>
/// VS-F01-R01: Tracks authoritative application startup readiness so /api/v1/health/ready
/// returns HTTP 200 {"status":"ready"} only after required initialization and seeding succeed,
/// and HTTP 503 with a sanitized payload otherwise.
/// </summary>
public sealed class StartupReadinessState
{
    private volatile bool _isReady;
    private volatile string _sanitizedReason = "INITIALIZING";

    public bool IsReady => _isReady;
    public string SanitizedReason => _sanitizedReason;

    public void MarkReady()
    {
        _isReady = true;
        _sanitizedReason = "READY";
    }

    public void MarkFailed(string sanitizedReason = "INITIALIZATION_FAILED")
    {
        _isReady = false;
        _sanitizedReason = string.IsNullOrWhiteSpace(sanitizedReason)
            ? "INITIALIZATION_FAILED"
            : sanitizedReason.Trim();
    }

    public IResult ToHttpResult()
    {
        if (_isReady)
        {
            return Results.Ok(new { status = "ready" });
        }

        return Results.Json(
            new { status = "unavailable", reason = _sanitizedReason },
            statusCode: StatusCodes.Status503ServiceUnavailable);
    }
}
