using System.Text.RegularExpressions;
using Xunit;

namespace Warehouse3PL.UnitTests.Security;

public class DevLoginAccountConsistencyTests
{
    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "Warehouse3PL.slnx")))
            {
                return dir.FullName;
            }
            dir = dir.Parent;
        }
        throw new DirectoryNotFoundException("Could not locate repository root (Warehouse3PL.slnx).");
    }

    [Fact]
    public void FrontendDevLoginShortcuts_MatchBackendSeededEmails_AndEmbedNoPasswords()
    {
        var root = FindRepoRoot();
        var devAccountsPath = Path.Combine(root, "src", "UI", "Nexus3PLFrontend", "src", "config", "devLoginAccounts.ts");
        var loginPagePath = Path.Combine(root, "src", "UI", "Nexus3PLFrontend", "src", "pages", "auth", "LoginPage.tsx");
        var dbInitializerPath = Path.Combine(root, "src", "Infrastructure", "Warehouse3PL.Infrastructure", "Persistence", "Seed", "DbInitializer.cs");

        Assert.True(File.Exists(devAccountsPath), $"Missing {devAccountsPath}");
        var devAccountsSource = File.ReadAllText(devAccountsPath);
        var loginPageSource = File.ReadAllText(loginPagePath);
        var dbInitializerSource = File.ReadAllText(dbInitializerPath);

        // 1. Every email in DEV_LOGIN_ACCOUNTS must exist in DbInitializer.cs
        var emailMatches = Regex.Matches(devAccountsSource, @"email:\s*'([^']+)'");
        Assert.NotEmpty(emailMatches);

        foreach (Match match in emailMatches)
        {
            var email = match.Groups[1].Value;
            Assert.Contains($"\"{email}\"", dbInitializerSource);
        }

        // 2. Forbidden stale synthetic accounts and embedded privileged passwords must never appear in LoginPage or devLoginAccounts.ts
        string[] forbiddenTokens =
        [
            "superadmin@3pl.local",
            "ops@3pl.local",
            "client@tenant.local",
            "SuperAdmin123!",
            "OpsStaff123!",
            "ClientTenant123!",
            "Admin123!",
            "Client123!"
        ];

        foreach (var token in forbiddenTokens)
        {
            Assert.DoesNotContain(token, devAccountsSource, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(token, loginPageSource, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public void DevLoginShortcuts_AreDisabledOutsideDevMode()
    {
        var root = FindRepoRoot();
        var devAccountsPath = Path.Combine(root, "src", "UI", "Nexus3PLFrontend", "src", "config", "devLoginAccounts.ts");
        var loginPagePath = Path.Combine(root, "src", "UI", "Nexus3PLFrontend", "src", "pages", "auth", "LoginPage.tsx");

        var devAccountsSource = File.ReadAllText(devAccountsPath);
        var loginPageSource = File.ReadAllText(loginPagePath);

        Assert.Contains("return Boolean(import.meta.env.DEV);", devAccountsSource);
        Assert.DoesNotContain("VITE_APP_MODE", loginPageSource);
    }
}
