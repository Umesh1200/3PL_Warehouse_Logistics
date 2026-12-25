using System.Text.Json.Serialization;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using Serilog;
using Warehouse3PL.Application;
using Warehouse3PL.Application.Common.Interfaces;
using Warehouse3PL.Infrastructure;
using Warehouse3PL.Infrastructure.Authentication;
using Warehouse3PL.Infrastructure.BackgroundJobs;
using Warehouse3PL.Infrastructure.Persistence;
using Warehouse3PL.Infrastructure.Persistence.Interceptors;
using Warehouse3PL.Infrastructure.Persistence.Seed;
using Warehouse3PL.Infrastructure.Services;
using Warehouse3PL.Infrastructure.Services.Reference;
using Warehouse3PL.WebApi.Extensions;
using Warehouse3PL.WebApi.Middleware;

// Supported database connectivity & authentication verification entry point (no passwords logged or passed via CLI):
//   dotnet run --project src/Presentation/Warehouse3PL.WebApi -- --check-db
if (args.Any(a => string.Equals(a, "--check-db", StringComparison.OrdinalIgnoreCase)))
{
    var checkHostArgs = args.Where(a => !string.Equals(a, "--check-db", StringComparison.OrdinalIgnoreCase)).ToArray();
    var checkBuilder = Host.CreateApplicationBuilder(checkHostArgs);
    var checkConnStr = checkBuilder.Configuration.GetConnectionString("DefaultConnection")
        ?? "Host=127.0.0.1;Port=5432;Database=warehouse3pl_db;Username=postgres;Password=postgrespassword";

    var csb = new Npgsql.NpgsqlConnectionStringBuilder(checkConnStr) { Timeout = 5, CommandTimeout = 5 };
    try
    {
        await using var conn = new Npgsql.NpgsqlConnection(csb.ConnectionString);
        await conn.OpenAsync();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT 1;";
        var result = await cmd.ExecuteScalarAsync();
        if (result is null || Convert.ToInt32(result) != 1)
        {
            Console.Error.WriteLine($"DB_CHECK_FAILED: Unexpected SELECT 1 result on {csb.Host}:{csb.Port}/{csb.Database}.");
            Environment.ExitCode = 13;
            return;
        }
        Console.WriteLine($"DB_AUTH_OK: Authenticated to PostgreSQL {csb.Host}:{csb.Port}/{csb.Database} as '{csb.Username}' (SELECT 1 = 1).");
        return;
    }
    catch (Npgsql.PostgresException pgEx) when (pgEx.SqlState == "28P01")
    {
        Console.Error.WriteLine($"DB_AUTH_FAILED (28P01): Password authentication failed for user '{csb.Username}' on {csb.Host}:{csb.Port}/{csb.Database}. Verify ConnectionStrings:DefaultConnection (env var, User Secrets, or appsettings.json).");
        Environment.ExitCode = 10;
        return;
    }
    catch (Npgsql.PostgresException pgEx) when (pgEx.SqlState == "3D000")
    {
        Console.Error.WriteLine($"DB_NOT_FOUND (3D000): Target database '{csb.Database}' does not exist on {csb.Host}:{csb.Port}.");
        Environment.ExitCode = 11;
        return;
    }
    catch (Exception ex)
    {
        Console.Error.WriteLine($"DB_UNREACHABLE: Could not authenticate/query PostgreSQL at {csb.Host}:{csb.Port}/{csb.Database} ({ex.GetType().Name}).");
        Environment.ExitCode = 12;
        return;
    }
}

// Supported executable database migration entry point (enforces MDM-1.6 preflight & maintenance lock):
//   dotnet run --project src/Presentation/Warehouse3PL.WebApi -- --migrate-db [--target <MigrationId>] [--seed-catalogs] [--connection <ConnStr>]
if (args.Any(a => string.Equals(a, "--migrate-db", StringComparison.OrdinalIgnoreCase)))
{
    string? targetMigration = null;
    string? cliConnStr = null;
    bool seedCatalogs = args.Any(a => string.Equals(a, "--seed-catalogs", StringComparison.OrdinalIgnoreCase));
    var hostArgs = new List<string>();
    for (int i = 0; i < args.Length; i++)
    {
        if (string.Equals(args[i], "--migrate-db", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(args[i], "--seed-catalogs", StringComparison.OrdinalIgnoreCase))
        {
            continue;
        }
        if (string.Equals(args[i], "--target", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
        {
            targetMigration = args[++i];
            continue;
        }
        if (string.Equals(args[i], "--connection", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
        {
            cliConnStr = args[++i];
            continue;
        }
        hostArgs.Add(args[i]);
    }

    var migBuilder = Host.CreateApplicationBuilder(hostArgs.ToArray());
    var connStr = cliConnStr
        ?? migBuilder.Configuration.GetConnectionString("DefaultConnection")
        ?? "Host=127.0.0.1;Port=5432;Database=warehouse3pl_db;Username=postgres;Password=postgrespassword";

    migBuilder.Services.AddHttpContextAccessor();
    migBuilder.Services.AddSingleton<IDateTimeProvider, DateTimeProvider>();
    migBuilder.Services.AddScoped<ICurrentUserContext, CurrentUserContext>();
    migBuilder.Services.AddScoped<ITenantProvider, TenantProvider>();
    migBuilder.Services.AddScoped<AuditableEntityInterceptor>();
    migBuilder.Services.AddDbContext<ApplicationDbContext>(options =>
    {
        options.UseNpgsql(connStr, npgsqlOptions =>
        {
            npgsqlOptions.MigrationsAssembly(typeof(ApplicationDbContext).Assembly.FullName);
            npgsqlOptions.EnableRetryOnFailure(3, TimeSpan.FromSeconds(5), null);
        }).UseSnakeCaseNamingConvention();
    });

    using var migHost = migBuilder.Build();
    try
    {
        using var scope = migHost.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        await Mdm16UpgradePreflightService.ExecuteSafeUpgradeAsync(db, targetMigration, seedCatalogs);
        Console.WriteLine("Database migration completed cleanly via supported --migrate-db entry point.");
        return;
    }
    catch (Exception ex)
    {
        Console.Error.WriteLine($"Database migration via --migrate-db failed: {ex.Message}");
        Environment.ExitCode = 1;
        return;
    }
}

var builder = WebApplication.CreateBuilder(args);

var isVsDevBootstrap = VsDevBootstrapGuard.ShouldRun(
    builder.Environment.IsDevelopment(),
    builder.Configuration["NEXUS_VS_BOOTSTRAP"]);

if (isVsDevBootstrap)
{
    static async Task<bool> AreLocalDependenciesReadyAsync(IConfiguration configuration)
    {
        var connStr = configuration.GetConnectionString("DefaultConnection")
            ?? "Host=127.0.0.1;Port=5432;Database=warehouse3pl_db;Username=postgres;Password=postgrespassword";
        try
        {
            var csb = new Npgsql.NpgsqlConnectionStringBuilder(connStr) { Timeout = 2, CommandTimeout = 2 };
            await using var conn = new Npgsql.NpgsqlConnection(csb.ConnectionString);
            await conn.OpenAsync();
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT 1;";
            var result = await cmd.ExecuteScalarAsync();
            if (result is null || Convert.ToInt32(result) != 1)
            {
                return false;
            }
        }
        catch
        {
            return false;
        }

        if (configuration.GetValue("Redis:EnableRedis", false))
        {
            var redisConn = configuration["Redis:ConnectionString"] ?? "127.0.0.1:6379";
            var endpoint = redisConn.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .FirstOrDefault() ?? "127.0.0.1:6379";
            var host = "127.0.0.1";
            var port = 6379;
            var lastColon = endpoint.LastIndexOf(':');
            if (lastColon > 0 && lastColon < endpoint.Length - 1 && int.TryParse(endpoint[(lastColon + 1)..], out var parsedPort))
            {
                host = endpoint[..lastColon].Trim('[', ']');
                port = parsedPort;
            }
            else if (!string.IsNullOrWhiteSpace(endpoint))
            {
                host = endpoint.Trim('[', ']');
            }
            if (string.Equals(host, "localhost", StringComparison.OrdinalIgnoreCase))
            {
                host = "127.0.0.1";
            }

            try
            {
                using var tcp = new System.Net.Sockets.TcpClient();
                var connectTask = tcp.ConnectAsync(host, port);
                if (!connectTask.Wait(TimeSpan.FromMilliseconds(500)) || !tcp.Connected)
                {
                    return false;
                }
            }
            catch
            {
                return false;
            }
        }

        return true;
    }

    static string? FindBootstrapScript()
    {
        foreach (var start in new[] { Directory.GetCurrentDirectory(), AppContext.BaseDirectory })
        {
            var dir = new DirectoryInfo(start);
            while (dir != null)
            {
                var candidate = Path.Combine(dir.FullName, "scripts", "dev", "bootstrap-local-stack.ps1");
                if (File.Exists(candidate)) return candidate;
                dir = dir.Parent;
            }
        }
        return null;
    }

    if (await AreLocalDependenciesReadyAsync(builder.Configuration))
    {
        Console.WriteLine("[Nexus 3PL Dev Bootstrap] PostgreSQL & Redis already reachable — skipping PowerShell bootstrap.");
    }
    else
    {
        var bootstrapScript = FindBootstrapScript();
        if (bootstrapScript == null)
        {
            Console.Error.WriteLine("[Nexus 3PL Dev Bootstrap] Could not locate scripts/dev/bootstrap-local-stack.ps1.");
            Environment.Exit(1);
        }

        var psi = new System.Diagnostics.ProcessStartInfo
        {
            FileName = OperatingSystem.IsWindows() ? "powershell.exe" : "pwsh",
            Arguments = $"-NoProfile -ExecutionPolicy Bypass -File \"{bootstrapScript}\" -SkipMigrate",
            UseShellExecute = false
        };
        using var proc = System.Diagnostics.Process.Start(psi);
        if (proc == null)
        {
            Console.Error.WriteLine("[Nexus 3PL Dev Bootstrap] Failed to launch PowerShell bootstrap process.");
            Environment.Exit(1);
        }
        proc.WaitForExit();
        if (proc.ExitCode != 0)
        {
            Console.Error.WriteLine($"[Nexus 3PL Dev Bootstrap] Local infrastructure bootstrap failed (exit code {proc.ExitCode}). Startup halted.");
            Environment.Exit(proc.ExitCode);
        }
    }
}

// 1. Serilog Structured Logging
builder.ConfigureSerilog();

// 2. Application & Infrastructure Layers
builder.Services.AddApplicationServices();
builder.Services.AddInfrastructureServices(builder.Configuration);

// 3. API Controllers & JSON Formatting
builder.Services.AddControllers()
    .AddJsonOptions(options =>
    {
        options.JsonSerializerOptions.Converters.Add(new JsonStringEnumConverter());
        options.JsonSerializerOptions.DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull;
    });

builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    options.AddPolicy("PublicTrackingPolicy", httpContext =>
        RateLimitPartition.GetFixedWindowLimiter(
            partitionKey: httpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown",
            factory: _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = 60,
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 0,
                AutoReplenishment = true
            }));
});

// 4. Swagger / OpenAPI Documentation
builder.Services.AddSwaggerDocumentation();

// 5. OpenTelemetry Observability
builder.Services.AddObservability(builder.Configuration);

// 6. CORS for Next.js App Router & Client Frontends
builder.Services.AddCors(options =>
{
    options.AddPolicy("AllowFrontend", policy =>
    {
        var origins = builder.Configuration.GetSection("Cors:AllowedOrigins").Get<string[]>()
            ?? ["http://localhost:3000", "http://127.0.0.1:3000"];

        policy.WithOrigins(origins)
            .AllowAnyHeader()
            .AllowAnyMethod()
            .AllowCredentials();
    });
});

var app = builder.Build();
var startupReadiness = new StartupReadinessState();

// 7. Validate Shipped ADR-007 v2 Schemas & Automatic Database Seeding on Startup
using (var scope = app.Services.CreateScope())
{
    var schemaEngine = scope.ServiceProvider.GetRequiredService<Warehouse3PL.Application.Features.Schemas.ISchemaEngineService>();
    schemaEngine.ValidateAllShippedSchemasAndOverlays();

    var logger = scope.ServiceProvider.GetRequiredService<ILogger<Program>>();
    if (isVsDevBootstrap && app.Environment.IsDevelopment())
    {
        try
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var pendingMigrations = await db.Database.GetPendingMigrationsAsync();
            if (pendingMigrations.Any())
            {
                await Mdm16UpgradePreflightService.ExecuteSafeUpgradeAsync(db, null, false);
                logger.LogInformation("[Nexus 3PL Dev Bootstrap] Pending EF Core migrations verified and applied cleanly via --migrate-db engine.");
            }
            else
            {
                logger.LogInformation("[Nexus 3PL Dev Bootstrap] No pending EF Core migrations — skipping preflight upgrade.");
            }
        }
        catch (Exception ex)
        {
            startupReadiness.MarkFailed("DATABASE_MIGRATION_FAILED");
            logger.LogError(ex, "[Nexus 3PL Dev Bootstrap] Database migration failed. Halting startup to protect data integrity.");
            throw;
        }
    }

    try
    {
        var tenantProvider = scope.ServiceProvider.GetRequiredService<Warehouse3PL.Application.Common.Interfaces.ITenantProvider>();
        var previousBypass = tenantProvider.BypassTenantFilter;
        tenantProvider.BypassTenantFilter = true;
        try
        {
            var dbInitializer = scope.ServiceProvider.GetRequiredService<DbInitializer>();
            await dbInitializer.SeedAsync();
        }
        finally
        {
            tenantProvider.BypassTenantFilter = previousBypass;
        }
        startupReadiness.MarkReady();
    }
    catch (Exception ex)
    {
        startupReadiness.MarkFailed("DATABASE_INITIALIZATION_FAILED");
        if (isVsDevBootstrap && app.Environment.IsDevelopment())
        {
            logger.LogError(ex, "[Nexus 3PL Dev Bootstrap] Database initialization/seeding failed. Halting startup.");
            throw;
        }
        logger.LogWarning(ex, "Database initialization/seeding could not connect to PostgreSQL. Ensure PostgreSQL service is started.");
    }
}

// 8. HTTP Pipeline & Middleware Ordering
app.UseMiddleware<ExceptionHandlingMiddleware>();

app.UseSerilogRequestLogging(options =>
{
    options.EnrichDiagnosticContext = (diagnosticContext, httpContext) =>
    {
        if (httpContext.Request.Path.StartsWithSegments("/api/v1/public-tracking", StringComparison.OrdinalIgnoreCase))
        {
            diagnosticContext.Set("RequestPath", "/api/v1/public-tracking/[REDACTED]");
        }
    };
});

app.UseCors("AllowFrontend");

app.UseSwagger();
app.UseSwaggerUI(options =>
{
    options.SwaggerEndpoint("/swagger/v1/swagger.json", "3PL Warehouse Logistics Engine v1");
    options.RoutePrefix = string.Empty; // Serve Swagger at application root '/'
    options.DisplayRequestDuration();
});

app.UseRouting();
app.UseRateLimiter();

app.UseAuthenticatedTenantResolution();
app.UseAuthorization();

app.UseWarehouseHangfireDashboard(app.Configuration);

app.MapGet("/api/v1/health/ready", () => startupReadiness.ToHttpResult()).AllowAnonymous();
app.MapControllers();

try
{
    Log.Information("Starting 3PL Warehouse & Logistics Engine API (Phase 1)...");
    app.Run();
}
catch (Exception ex)
{
    Log.Fatal(ex, "Application terminated unexpectedly.");
}
finally
{
    Log.CloseAndFlush();
}
