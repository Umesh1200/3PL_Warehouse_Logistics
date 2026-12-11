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
