using System.Text;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.IdentityModel.Tokens;
using Warehouse3PL.Application.Common.Interfaces;
using Warehouse3PL.Infrastructure.Authentication;
using Warehouse3PL.Infrastructure.Authorization;
using Warehouse3PL.Infrastructure.BackgroundJobs;
using Warehouse3PL.Infrastructure.Caching;
using Warehouse3PL.Infrastructure.Configuration;
using Warehouse3PL.Infrastructure.Persistence;
using Warehouse3PL.Infrastructure.Persistence.Interceptors;
using Warehouse3PL.Infrastructure.Persistence.Seed;
using Warehouse3PL.Infrastructure.Services;
using Warehouse3PL.Infrastructure.Services.Allocation;
using Warehouse3PL.Infrastructure.Services.Picking;
using Warehouse3PL.Infrastructure.Services.Packing;
using Warehouse3PL.Infrastructure.Services.Reference;
using Warehouse3PL.Infrastructure.Services.Shipping;

namespace Warehouse3PL.Infrastructure;

public static class DependencyInjection
{
    public static IServiceCollection AddInfrastructureServices(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        // 1. Core Services & Contexts
        var cacheSection = configuration.GetSection(CacheOptions.SectionName);
        services.Configure<CacheOptions>(cacheSection);
        var cacheOptions = cacheSection.Get<CacheOptions>() ?? new CacheOptions();

        services.AddHttpContextAccessor();
        services.AddMemoryCache(opts =>
        {
            opts.SizeLimit = Math.Max(100, cacheOptions.LocalCacheSizeLimit);
            opts.CompactionPercentage = 0.25;
        });
        services.AddSingleton<IDateTimeProvider, DateTimeProvider>();
        services.AddSingleton<IPasswordHasher, PasswordHasher>();
        services.AddScoped<ICurrentUserContext, CurrentUserContext>();
        services.AddScoped<ITenantProvider, TenantProvider>();
        services.AddSingleton<ITimeZoneOffsetResolver, TimeZoneOffsetResolver>();
        services.AddScoped<ICountryComplianceEvaluator, CountryComplianceEvaluator>();
        services.AddScoped<IUomConversionService, UomConversionService>();
        services.AddScoped<IFxConversionService, FxConversionService>();
        services.AddSingleton<IOfficialFxBulletinVerifier, OfficialFxBulletinVerifier>();
        services.AddScoped<IBikramSambatCalendarService, BikramSambatCalendarService>();
        services.AddScoped<IWorkingCalendarService, WorkingCalendarService>();
        services.AddScoped<ILegacyCountryNormalizationService, LegacyCountryNormalizationService>();
        services.AddScoped<IPutawayLocationSelector, PutawayLocationSelector>();
        services.AddScoped<IPutawayRecommendationService, PutawayLocationSelector>();
        services.AddScoped<ICrossDockEngine, CrossDockEngine>();
        services.AddScoped<IAllocationCandidateFilter, AllocationCandidateFilter>();
        services.AddScoped<IAllocationStrategy, FifoAllocationStrategy>();
        services.AddScoped<IAllocationStrategy, FefoAllocationStrategy>();
        services.AddScoped<IAllocationStrategy, ManualAllocationStrategy>();
        services.AddScoped<IAllocationStrategyResolver, AllocationStrategyResolver>();
        services.AddScoped<IAllocationEngine, AllocationEngine>();
        services.AddScoped<IAllocationExecutionService, AllocationExecutionService>();
        services.AddScoped<IPickRouteOptimizer, SerpentineRouteOptimizer>();
        services.AddScoped<IPickTaskGenerator, PickTaskGenerator>();
        services.AddScoped<IPickWaveGenerator, PickWaveGenerator>();
        services.AddScoped<IPickExecutionService, PickExecutionService>();
        services.AddScoped<IReplenishmentService, Warehouse3PL.Infrastructure.Services.Inventory.ReplenishmentService>();
        services.AddScoped<ICartonizationService, CartonizationService>();
        services.AddScoped<IPackingExecutionService, PackingExecutionService>();
        services.AddScoped<Warehouse3PL.Application.Common.Security.CarrierMasterAuthorization>();
        services.AddScoped<ICarrierMasterService, Warehouse3PL.Infrastructure.Services.Shipping.CarrierMasterService>();
        services.AddScoped<Warehouse3PL.Application.Common.Security.FleetDispatchAuthorization>();
        services.AddScoped<IFleetDispatchService, Warehouse3PL.Infrastructure.Services.Shipping.FleetDispatchService>();
        services.AddScoped<ICarrierAdapterFactory, Warehouse3PL.Infrastructure.Services.Shipping.CarrierAdapterFactory>();
        services.AddScoped<IShippingCarrierService, SimulatedCarrierService>();
        services.AddScoped<IShippingLabelService, ShippingLabelService>();
        services.AddScoped<IShipmentConsolidationService, ShipmentConsolidationService>();
        services.AddScoped<IShipmentTrackingService, ShipmentTrackingService>();
        services.AddScoped<IProofOfDeliveryService, Warehouse3PL.Infrastructure.Services.Shipping.ProofOfDeliveryService>();
        services.AddScoped<IDeliveryConfirmationService, Warehouse3PL.Infrastructure.Services.Shipping.DeliveryConfirmationService>();
        services.AddScoped<ICarrierExceptionClassificationService, Warehouse3PL.Infrastructure.Services.Shipping.CarrierExceptionClassificationService>();
        services.AddScoped<IDeliveryExceptionService, Warehouse3PL.Infrastructure.Services.Shipping.DeliveryExceptionService>();
        services.AddScoped<IReturnAuthorizationService, Warehouse3PL.Infrastructure.Services.Shipping.ReturnAuthorizationService>();
        services.AddScoped<IReturnShipmentService, ReturnShipmentService>();
        services.AddScoped<IReturnTrackingService, ReturnTrackingService>();
        services.AddScoped<IReturnReceivingService, ReturnReceivingService>();

        // Commercial Billing & Costing Foundation (Phase 5.0, 5.1, 5.2, 5.3, 5.4 & 5.5)
        services.AddScoped<IBillableActivityService, Warehouse3PL.Infrastructure.Services.Billing.BillableActivityService>();
        services.AddScoped<IRateCardService, Warehouse3PL.Infrastructure.Services.Billing.RateCardService>();
        services.AddScoped<IRatingEngineService, Warehouse3PL.Infrastructure.Services.Billing.RatingEngineService>();
        services.AddScoped<IInventorySnapshotService, Warehouse3PL.Infrastructure.Services.Billing.InventorySnapshotService>();
        services.AddScoped<IStorageBillingService, Warehouse3PL.Infrastructure.Services.Billing.StorageBillingService>();
        services.AddScoped<IHandlingActivityIngestionService, Warehouse3PL.Infrastructure.Services.Billing.HandlingActivityIngestionService>();
        services.AddScoped<IFreightMarginEngineService, Warehouse3PL.Infrastructure.Services.Billing.FreightMarginEngineService>();
        services.AddScoped<IBillingRunService, Warehouse3PL.Infrastructure.Services.Billing.BillingRunService>();
        services.AddScoped<IFinancialConfigurationResolver, Warehouse3PL.Infrastructure.Services.Billing.FinancialConfigurationResolver>();
        services.AddScoped<IInvoiceService, Warehouse3PL.Infrastructure.Services.Billing.InvoiceService>();
        services.AddScoped<IAccountsReceivableService, Warehouse3PL.Infrastructure.Services.Billing.AccountsReceivableService>();
        services.AddScoped<IDisputeManagementService, Warehouse3PL.Infrastructure.Services.Billing.DisputeManagementService>();
        services.AddScoped<ICbmsQueueService, Warehouse3PL.Infrastructure.Services.Billing.CbmsQueueService>();

        // Analytics Foundation & Read Models (Phase 6.0 & Phase 6.3)
        services.AddScoped<IAnalyticsProjectionService, Warehouse3PL.Infrastructure.Services.Analytics.AnalyticsProjectionService>();
        services.AddScoped<IAnalyticsQueryService, Warehouse3PL.Infrastructure.Services.Analytics.AnalyticsQueryService>();
        services.AddScoped<ISlottingOptimizationService, Warehouse3PL.Infrastructure.Services.Analytics.SlottingOptimizationService>();
        services.AddScoped<IProductAffinityMiningService, Warehouse3PL.Infrastructure.Services.Analytics.ProductAffinityMiningService>();
        services.AddScoped<IRelocationRecommendationService, Warehouse3PL.Infrastructure.Services.Analytics.RelocationRecommendationService>();
        services.AddScoped<ITransportationProjectionService, Warehouse3PL.Infrastructure.Services.Analytics.TransportationProjectionService>();
        services.AddScoped<IDelayAttributionService, Warehouse3PL.Infrastructure.Services.Analytics.DelayAttributionService>();
        services.AddScoped<Warehouse3PL.Application.Common.Security.AnalyticsAuthorization>();
        services.AddScoped<Warehouse3PL.Infrastructure.Services.Analytics.TransportationAnalyticsAuthorization>();
        services.AddScoped<IClaimsReadinessService, Warehouse3PL.Infrastructure.Services.Analytics.ClaimsReadinessService>();
        services.AddScoped<ICarrierScorecardService, Warehouse3PL.Infrastructure.Services.Analytics.CarrierScorecardService>();
        services.AddScoped<ITransportationIntelligenceService, Warehouse3PL.Infrastructure.Services.Analytics.TransportationIntelligenceService>();
        services.AddSingleton<IFxRateProvider>(sp =>
            new Warehouse3PL.Infrastructure.Services.Analytics.FxRateProvider(
                sp.GetService<IServiceScopeFactory>()));
        services.AddScoped<IFreightReconciliationService, Warehouse3PL.Infrastructure.Services.Analytics.FreightReconciliationService>();
        services.AddScoped<Warehouse3PL.Infrastructure.Services.Analytics.MonitoringService>();
        services.AddScoped<IMonitoringService>(sp => sp.GetRequiredService<Warehouse3PL.Infrastructure.Services.Analytics.MonitoringService>());
        if (configuration.GetValue<bool>("Monitoring:Enabled")) services.AddHostedService<Warehouse3PL.Infrastructure.BackgroundJobs.MonitoringEvaluationWorker>();
        services.AddScoped<IDecisionIntelligenceService, Warehouse3PL.Infrastructure.Services.Analytics.DecisionIntelligenceService>();
        services.AddScoped<IProfitabilityIntelligenceService, Warehouse3PL.Infrastructure.Services.Analytics.ProfitabilityIntelligenceService>();
        services.AddScoped<IProfitabilityAnalyticsService, Warehouse3PL.Infrastructure.Services.Analytics.ProfitabilityAnalyticsService>();
        services.AddScoped<IFreightCostVarianceService, Warehouse3PL.Infrastructure.Services.Analytics.FreightCostVarianceService>();

        // Private Object Storage & Carrier Webhook Config
        services.AddOptions<Warehouse3PL.Infrastructure.Services.Storage.ObjectStorageOptions>()
            .Bind(configuration.GetSection(Warehouse3PL.Infrastructure.Services.Storage.ObjectStorageOptions.SectionName))
            .Validate<IServiceProvider>((opts, sp) =>
            {
                if (string.Equals(opts.SigningSecretKey?.Trim(),
                        Warehouse3PL.Infrastructure.Services.Storage.ObjectStorageOptions.RetiredLegacyDefaultKey,
                        StringComparison.Ordinal))
                {
                    return false;
                }

                var env = sp.GetService<IHostEnvironment>();
                bool isDevelopment = env != null && env.IsDevelopment();
                if (!isDevelopment)
                {
                    return Warehouse3PL.Infrastructure.Services.Storage.ObjectStorageOptions.IsStrongSigningKey(opts.SigningSecretKey);
                }

                return string.IsNullOrWhiteSpace(opts.SigningSecretKey) ||
                       Warehouse3PL.Infrastructure.Services.Storage.ObjectStorageOptions.IsStrongSigningKey(opts.SigningSecretKey);
            }, "ObjectStorage:SigningSecretKey must be configured with a strong non-default key (minimum 32 characters) in non-Development environments.")
            .ValidateOnStart();
        services.Configure<CarrierWebhookOptions>(
            configuration.GetSection(CarrierWebhookOptions.SectionName));
        services.AddOptions<CredentialVaultOptions>()
            .Bind(configuration.GetSection(CredentialVaultOptions.SectionName))
            .Validate<IServiceProvider>((opts, sp) =>
            {
                var env = sp.GetService<IHostEnvironment>();
                var isDevelopment = env != null && env.IsDevelopment();
                var (isValid, _) = opts.ValidateForEnvironment(isDevelopment);
                return isValid;
            }, "CredentialVault configuration is invalid for the current environment. Non-Development environments require HashiCorpVault with HTTPS ExternalVaultEndpoint, KmsKeyIdentifier, and approved workload identity auth mode.")
            .ValidateOnStart();
        services.AddSingleton<ISecretVaultBackend>(sp =>
        {
            var opts = sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<CredentialVaultOptions>>();
            var env = sp.GetRequiredService<IHostEnvironment>();
            if (opts.Value.Provider == Warehouse3PL.Domain.Enums.CredentialVaultProvider.LocalEncryptedDev)
            {
                return new Warehouse3PL.Infrastructure.Services.Integrations.LocalEncryptedCredentialVaultBackend(opts, env);
            }
            if (opts.Value.Provider == Warehouse3PL.Domain.Enums.CredentialVaultProvider.HashiCorpVault)
            {
                var handler = new SocketsHttpHandler { PooledConnectionLifetime = TimeSpan.FromMinutes(2) };
                var httpClient = new HttpClient(handler);
                return new Warehouse3PL.Infrastructure.Services.Integrations.HashiCorpVaultCredentialVaultBackend(opts, httpClient);
            }
            throw new InvalidOperationException(
                $"CredentialVault provider '{opts.Value.Provider}' is not implemented. Supported production provider: HashiCorpVault.");
        });
        services.Configure<ExternalConnectorOptions>(
            configuration.GetSection(ExternalConnectorOptions.SectionName));
        services.AddSingleton<Warehouse3PL.Infrastructure.Services.Integrations.SandboxIntegrationEventDispatcher>();
        services.AddSingleton<Warehouse3PL.Infrastructure.Services.Integrations.IExternalConnectorHttpClientFactory>(sp =>
        {
            var extOpts = sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<ExternalConnectorOptions>>().Value;
            return new Warehouse3PL.Infrastructure.Services.Integrations.ExternalConnectorHttpClientFactory(extOpts);
        });
        services.AddScoped<Warehouse3PL.Infrastructure.Services.Integrations.StatutoryDispatchValidator>();
        services.AddSingleton<Warehouse3PL.Infrastructure.Services.Integrations.IrdCbmsConnector>();
        services.AddSingleton<Warehouse3PL.Infrastructure.Services.Integrations.DriVctsConnector>();
        services.AddSingleton<Warehouse3PL.Infrastructure.Services.Integrations.NrbFxPollingConnector>();
        services.AddSingleton<IExternalConnectorRegistry>(sp =>
        {
            var httpFactory = sp.GetRequiredService<Warehouse3PL.Infrastructure.Services.Integrations.IExternalConnectorHttpClientFactory>();
            var extOpts = sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<ExternalConnectorOptions>>();
            var connectors = new IExternalIntegrationConnector[]
            {
                sp.GetRequiredService<Warehouse3PL.Infrastructure.Services.Integrations.IrdCbmsConnector>(),
                sp.GetRequiredService<Warehouse3PL.Infrastructure.Services.Integrations.DriVctsConnector>(),
                sp.GetRequiredService<Warehouse3PL.Infrastructure.Services.Integrations.NrbFxPollingConnector>(),
                new Warehouse3PL.Infrastructure.Services.Integrations.GenericHttpExternalConnector(httpFactory, extOpts, Warehouse3PL.Domain.Enums.IntegrationCategory.Carrier),
                new Warehouse3PL.Infrastructure.Services.Integrations.GenericHttpExternalConnector(httpFactory, extOpts, Warehouse3PL.Domain.Enums.IntegrationCategory.Erp),
                new Warehouse3PL.Infrastructure.Services.Integrations.GenericHttpExternalConnector(httpFactory, extOpts, Warehouse3PL.Domain.Enums.IntegrationCategory.Ecommerce),
                new Warehouse3PL.Infrastructure.Services.Integrations.GenericHttpExternalConnector(httpFactory, extOpts, Warehouse3PL.Domain.Enums.IntegrationCategory.Webhook),
                new Warehouse3PL.Infrastructure.Services.Integrations.GenericHttpExternalConnector(httpFactory, extOpts, Warehouse3PL.Domain.Enums.IntegrationCategory.Custom),
            };
            return new Warehouse3PL.Infrastructure.Services.Integrations.ExternalConnectorRegistry(connectors);
        });
        services.AddScoped<ICredentialVaultService, Warehouse3PL.Infrastructure.Services.Integrations.CredentialVaultService>();
        services.AddScoped<IIntegrationEventDispatcher, Warehouse3PL.Infrastructure.Services.Integrations.ExternalConnectorEventDispatcher>();
        services.AddScoped<IIntegrationHubService, Warehouse3PL.Infrastructure.Services.Integrations.IntegrationHubService>();
        services.AddScoped<IExternalConnectorService, Warehouse3PL.Infrastructure.Services.Integrations.ExternalConnectorService>();
        if (configuration.GetValue<bool>("IntegrationOutbox:EnableWorker", false))
        {
            services.AddHostedService<Warehouse3PL.Infrastructure.BackgroundJobs.IntegrationOutboxWorker>();
        }
        services.AddSingleton<IObjectStorageService, Warehouse3PL.Infrastructure.Services.Storage.PrivateObjectStorageService>();

        // 2. Persistence (PostgreSQL + EF Core)
        services.AddScoped<AuditableEntityInterceptor>();

        var connectionString = configuration.GetConnectionString("DefaultConnection")
            ?? "Host=127.0.0.1;Port=5432;Database=warehouse3pl_db;Username=postgres;Password=postgrespassword";

        services.AddDbContext<ApplicationDbContext>((sp, options) =>
        {
            options.UseNpgsql(connectionString, npgsqlOptions =>
            {
                npgsqlOptions.MigrationsAssembly(typeof(ApplicationDbContext).Assembly.FullName);
                npgsqlOptions.EnableRetryOnFailure(
                    maxRetryCount: 3,
                    maxRetryDelay: TimeSpan.FromSeconds(5),
                    errorCodesToAdd: null);
            })
            .UseSnakeCaseNamingConvention();
        });

        services.AddScoped<IApplicationDbContext>(sp => sp.GetRequiredService<ApplicationDbContext>());
        services.AddScoped<DbInitializer>();

        // 3. JWT & Keycloak Authentication
        var jwtSection = configuration.GetSection(JwtOptions.SectionName);
        services.Configure<JwtOptions>(jwtSection);
        var jwtOptions = jwtSection.Get<JwtOptions>() ?? new JwtOptions();

        services.AddSingleton<ITokenService, JwtTokenService>();

        services.AddAuthentication(options =>
        {
            options.DefaultAuthenticateScheme = JwtBearerDefaults.AuthenticationScheme;
            options.DefaultChallengeScheme = JwtBearerDefaults.AuthenticationScheme;
        })
        .AddJwtBearer(options =>
        {
            if (jwtOptions.UseKeycloak && !string.IsNullOrWhiteSpace(jwtOptions.KeycloakAuthority))
            {
                options.Authority = jwtOptions.KeycloakAuthority;
                options.RequireHttpsMetadata = jwtOptions.RequireHttpsMetadata;
                options.Audience = jwtOptions.Audience;
            }
            else
            {
                options.TokenValidationParameters = new TokenValidationParameters
                {
                    ValidateIssuer = true,
                    ValidateAudience = true,
                    ValidateLifetime = true,
                    ValidateIssuerSigningKey = true,
                    ValidIssuer = jwtOptions.Issuer,
                    ValidAudience = jwtOptions.Audience,
                    IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwtOptions.SecretKey)),
                    ClockSkew = TimeSpan.Zero
                };
            }

            options.Events = new JwtBearerEvents
            {
                OnTokenValidated = JwtStaffFacilityValidator.ValidateAsync
            };
        });

        // 4. RBAC & Dynamic Permission Authorization
        services.AddSingleton<IAuthorizationPolicyProvider, PermissionPolicyProvider>();
        services.AddScoped<IAuthorizationHandler, PermissionAuthorizationHandler>();

        // 5. Caching (Redis + resilient MemoryCache fallback + DB-authoritative consistency)
        if (cacheOptions.EnableRedis && !string.IsNullOrWhiteSpace(cacheOptions.ConnectionString))
        {
            var redisConnStr = cacheOptions.ConnectionString;
            services.AddStackExchangeRedisCache(options =>
            {
                options.Configuration = redisConnStr;
                options.InstanceName = cacheOptions.InstanceName;
            });

            services.AddSingleton<StackExchange.Redis.IConnectionMultiplexer>(_ =>
            {
                var config = StackExchange.Redis.ConfigurationOptions.Parse(redisConnStr, ignoreUnknown: true);
                config.AbortOnConnectFail = false; // Never fail startup or authoritative DB operations if Redis is temporarily unavailable
                return StackExchange.Redis.ConnectionMultiplexer.Connect(config);
            });

            services.AddSingleton<RedisConfigurationInvalidationSubscriber>();
            services.AddHostedService(sp => sp.GetRequiredService<RedisConfigurationInvalidationSubscriber>());
        }

        services.AddSingleton<ICacheService, RedisCacheService>();
        services.AddSingleton<IConfigurationInvalidationTransport, RedisConfigurationInvalidationTransport>();
        services.AddScoped<IConfigurationConsistencyService, ConfigurationConsistencyService>();
        services.AddScoped<ConfigurationInvalidationProcessor>();
        if (configuration.GetValue("ConfigurationConsistency:EnableDispatcher", true))
        {
            services.AddHostedService<ConfigurationInvalidationDispatcher>();
        }

        // 6. Background Jobs (Hangfire)
        services.AddWarehouseHangfire(configuration);
        services.AddSingleton<IBackgroundJobService, BackgroundJobService>();

        return services;
    }
}
