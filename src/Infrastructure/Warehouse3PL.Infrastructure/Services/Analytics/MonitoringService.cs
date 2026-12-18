using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Warehouse3PL.Application.Common.Interfaces;
using Warehouse3PL.Application.Common.Security;
using Warehouse3PL.Domain.Constants;
using Warehouse3PL.Domain.Entities.Analytics;
using Warehouse3PL.Domain.Entities.Billing;
using Warehouse3PL.Domain.Enums;
using Warehouse3PL.Domain.Exceptions;

namespace Warehouse3PL.Infrastructure.Services.Analytics;

/// <summary>
/// Phase 7.5.6 — Consolidated Enterprise Monitoring &amp; Alerts service (P756-F01..F07).
/// - P756-F01: Workforce utilization parity with AnalyticsQueryService.ComputeCompatibleUtilization
///             (excludes scheduled/observed breaks, preserves 0-min breaks, overnight continuation ownership,
///             partial facility coverage disclosure, facility-wide scope enforcement, worker privacy).
/// - P756-F02: Authoritative financial evidence — PartialContribution labeling (never upgraded to complete
///             profitability), shipment-matched native-currency freight variance, fail-closed active CurrencyMaster
///             revalidation at evaluation time, VerifiedApproved FX with strict ValuationDateUtc (no next-day FX).
/// - P756-F03: Immutable alert occurrences + append-only MonitoringAlertTransitions history; recurrence after
///             recovery/dismissal creates a new immutable occurrence without wiping prior lifecycle history;
///             rule edits while active never mix v1 threshold with v2 severity/explanation.
/// - P756-F04: Truthful per-rule freshness &amp; completeness (LastSuccessfulEvaluationAtUtc preserved on failure,
///             PartiallyEvaluatedNoAlerts vs EvaluatedNoAlerts, OutOfWindowRuleCount, StaleRuleCount, UnevaluatedRuleCount).
/// - P756-F05: Fail-closed active Client, Facility, and ClientFacilityAccess revalidation at create, update,
///             manual evaluation, and scheduled worker evaluation; strict facility-wide vs client-scoped separation.
/// - P756-F06: Stable business evidence keys across analytical projection recalculations/replacements +
///             metric-specific freshness semantics.
/// </summary>
public sealed class MonitoringService(
    IApplicationDbContext db,
    TransportationAnalyticsAuthorization authorization,
    ICurrentUserContext user,
    ILogger<MonitoringService>? logger = null,
    IConfiguration? configuration = null) : IMonitoringService
{
    private static readonly SemaphoreSlim[] Gates = Enumerable.Range(0, 256).Select(_ => new SemaphoreSlim(1, 1)).ToArray();

    private int FreshnessThresholdMinutes =>
        Math.Clamp(configuration?.GetValue<int?>("Monitoring:FreshnessThresholdMinutes") ?? 60, 1, 10080);

    private int StaleProjectionDays =>
        Math.Clamp(configuration?.GetValue<int?>("Monitoring:StaleProjectionDays") ?? 7, 1, 366);

    private sealed record MetricSpec(
        string Category,
        string Unit,
        bool RequiresCurrency,
        bool AllowsOptionalCurrency,
        decimal MinThreshold,
        decimal MaxThreshold,
        string? RequiredDomainPermission,
        bool AllowClientAccess,
        string ObservationScope);

    private static MetricSpec GetMetricSpec(MonitoringMetric metric) => metric switch
    {
        MonitoringMetric.StockAvailable => new("Inventory", "Units", false, false, 0m, 1_000_000_000m, null, true, "ClientFacility"),
        MonitoringMetric.DamagedStockPercent => new("Inventory", "Percent", false, false, 0m, 100m, null, true, "ClientFacility"),
        MonitoringMetric.ShipmentTransitHours => new("Transportation", "Hours", false, false, 0m, 1_000_000_000m, null, true, "ClientFacility"),
        MonitoringMetric.SlaLateHours => new("Transportation", "Hours", false, false, 0m, 1_000_000_000m, null, true, "ClientFacility"),
        MonitoringMetric.SpaceCubeUtilizationPercent => new("SpaceAndSlotting", "Percent", false, false, 0m, 100m, null, true, "ClientFacility"),
        MonitoringMetric.FreightVariancePercent => new("TransportationFinancial", "Percent", false, true, -1000m, 10000m, Permissions.Analytics.TransportationFinancialView, false, "ClientFacility"),
        MonitoringMetric.WorkforceUtilizationPercent => new("Workforce", "Percent", false, false, 0m, 100m, Permissions.Analytics.WorkforceView, false, "FacilityWide"),
        MonitoringMetric.ProfitabilityContributionMarginPercent => new("ProfitabilityFinancial", "Percent", false, true, -1000m, 1000m, Permissions.Analytics.ProfitabilityView, false, "ClientFacility"),
        MonitoringMetric.ProfitabilityNetContributionAmount => new("ProfitabilityFinancial", "CurrencyAmount", true, true, -1_000_000_000m, 1_000_000_000m, Permissions.Analytics.ProfitabilityView, false, "ClientFacility"),
        _ => throw new ValidationException("metric", "Unsupported monitoring metric.")
    };

    private static bool CanAccessMetric(PartnerMasterAuthorization.VerifiedCaller caller, MonitoringMetric metric)
    {
        if (caller.IsSuperAdmin) return true;
        var spec = GetMetricSpec(metric);
        if (caller.UserType == UserType.Client && !spec.AllowClientAccess) return false;
        // P756-F05: Facility-wide workforce monitoring is restricted to non-client-confined Staff with WorkforceView
        if (spec.ObservationScope == "FacilityWide" && caller.AssignedClientId.HasValue && caller.AssignedClientId.Value != Guid.Empty)
            return false;
        if (!string.IsNullOrWhiteSpace(spec.RequiredDomainPermission) && !caller.Permissions.Contains(spec.RequiredDomainPermission))
            return false;
        return true;
    }

    private static void EnsureMetricDomainAccess(PartnerMasterAuthorization.VerifiedCaller caller, MonitoringMetric metric)
    {
        if (!CanAccessMetric(caller, metric))
        {
            var spec = GetMetricSpec(metric);
            throw new ForbiddenException(
                $"Access to {metric} ({spec.Category}) monitoring requires domain authorization ({spec.RequiredDomainPermission ?? "Staff"}).");
        }
    }

    private static HashSet<MonitoringMetric> GetAllowedMetrics(PartnerMasterAuthorization.VerifiedCaller caller)
    {
        var allowed = new HashSet<MonitoringMetric>();
        foreach (var m in Enum.GetValues<MonitoringMetric>())
        {
            if (CanAccessMetric(caller, m)) allowed.Add(m);
        }
        return allowed;
    }

    private static IReadOnlyList<string> GetHiddenRestrictedDomains(PartnerMasterAuthorization.VerifiedCaller caller)
    {
        if (caller.IsSuperAdmin) return [];
        var hidden = new List<string>();
        if (!CanAccessMetric(caller, MonitoringMetric.WorkforceUtilizationPercent)) hidden.Add("Workforce");
        if (!CanAccessMetric(caller, MonitoringMetric.FreightVariancePercent)) hidden.Add("TransportationFinancial");
        if (!CanAccessMetric(caller, MonitoringMetric.ProfitabilityContributionMarginPercent)) hidden.Add("ProfitabilityFinancial");
        return hidden;
    }

    /// <summary>
    /// Internal test seam for deterministic P756-F05-R01 revocation-before-publication verification.
    /// Invoked immediately prior to the protected pre-publication business-scope fence and revalidation.
    /// </summary>
    internal Func<Guid, Task>? BeforePublishHook { get; set; }

    /// <summary>
    /// P756-F05 &amp; P756-F05-R01: Fail-closed authoritative business-scope validation (active non-deleted Client,
    /// active non-deleted Facility, and active effective non-revoked ClientFacilityAccess where EffectiveDate &lt;= asOfUtc).
    /// When <paramref name="acquirePublicationFence"/> is true on PostgreSQL, acquires shared transaction advisory locks
    /// matching ApplicationDbContext.ExecuteWithClientFacilityAccessLockAsync and row-level FOR SHARE locks on
    /// facilities, clients, and client_facility_access, held until transaction COMMIT so no concurrent revocation or
    /// deactivation can commit between revalidation and alert publication.
    /// </summary>
    private async Task<(bool IsValid, string? FailureReason)> ValidateActiveBusinessScopeAsync(
        Guid clientId,
        Guid facilityId,
        DateTime asOfUtc,
        CancellationToken ct,
        bool acquirePublicationFence = false)
    {
        if (acquirePublicationFence &&
            db is Warehouse3PL.Infrastructure.Persistence.ApplicationDbContext relDb &&
            relDb.Database.ProviderName?.Contains("Npgsql", StringComparison.OrdinalIgnoreCase) == true &&
            relDb.Database.CurrentTransaction != null)
        {
            // Canonical shared lock hierarchy matching ApplicationDbContext.ExecuteWithClientFacilityAccessLockAsync
            var clientLockKey = $"CLIENT_LIFECYCLE:{clientId:N}";
            var facLockKey = $"FACILITY_LIFECYCLE:{facilityId:N}";
            var accessLockKey = $"CLIENT_FACILITY_ACCESS:{clientId:N}:{facilityId:N}";
            await relDb.Database.ExecuteSqlInterpolatedAsync(
                $"SELECT pg_advisory_xact_lock_shared(hashtextextended({clientLockKey}, 0::bigint))", ct);
            await relDb.Database.ExecuteSqlInterpolatedAsync(
                $"SELECT pg_advisory_xact_lock_shared(hashtextextended({facLockKey}, 0::bigint))", ct);
            await relDb.Database.ExecuteSqlInterpolatedAsync(
                $"SELECT pg_advisory_xact_lock_shared(hashtextextended({accessLockKey}, 0::bigint))", ct);

            // Row-level FOR SHARE locks prevent any transaction (even direct SQL outside ExecuteWithClientFacilityAccessLockAsync)
            // from committing a revocation/deactivation between revalidation and transaction COMMIT.
            var lockedFacs = await db.Facilities
                .FromSqlInterpolated($"SELECT * FROM facilities WHERE facility_id = {facilityId} FOR SHARE")
                .IgnoreQueryFilters().AsNoTracking()
                .ToListAsync(ct);
            var fac = lockedFacs.FirstOrDefault();
            if (fac == null || fac.IsDeleted || !fac.IsActive)
                return (false, "Target facility does not exist or is inactive.");

            var lockedClients = await db.Clients
                .FromSqlInterpolated($"SELECT * FROM clients WHERE client_id = {clientId} FOR SHARE")
                .IgnoreQueryFilters().AsNoTracking()
                .ToListAsync(ct);
            var cli = lockedClients.FirstOrDefault();
            if (cli == null || cli.IsDeleted || cli.Status != ClientStatus.Active)
                return (false, "Target client does not exist or is inactive.");

            var lockedAccesses = await db.ClientFacilityAccesses
                .FromSqlInterpolated($"SELECT * FROM client_facility_access WHERE client_id = {clientId} AND facility_id = {facilityId} FOR SHARE")
                .IgnoreQueryFilters().AsNoTracking()
                .ToListAsync(ct);
            var acc = lockedAccesses.FirstOrDefault();
            if (acc == null || acc.Status != FacilityAccessStatus.Active || acc.RevokedAtUtc.HasValue || acc.EffectiveDate > asOfUtc)
                return (false, "Active, effective, non-revoked ClientFacilityAccess relationship is required for this monitoring scope.");

            return (true, null);
        }

        var facilityActive = await db.Facilities.IgnoreQueryFilters().AsNoTracking()
            .AnyAsync(f => f.Id == facilityId && !f.IsDeleted && f.IsActive, ct);
        if (!facilityActive)
            return (false, "Target facility does not exist or is inactive.");

        var clientActive = await db.Clients.IgnoreQueryFilters().AsNoTracking()
            .AnyAsync(c => c.Id == clientId && !c.IsDeleted && c.Status == ClientStatus.Active, ct);
        if (!clientActive)
            return (false, "Target client does not exist or is inactive.");

        var activeAccess = await db.ClientFacilityAccesses.IgnoreQueryFilters().AsNoTracking()
            .AnyAsync(a => a.ClientId == clientId &&
                           a.FacilityId == facilityId &&
                           a.Status == FacilityAccessStatus.Active &&
                           !a.RevokedAtUtc.HasValue &&
                           a.EffectiveDate <= asOfUtc, ct);
        if (!activeAccess)
            return (false, "Active, effective, non-revoked ClientFacilityAccess relationship is required for this monitoring scope.");

        return (true, null);
    }

    private async Task<(string Category, string Unit, string? CurrencyCode, DateTime? EffectiveFromUtc, DateTime? EffectiveToUtc, int WindowDays, int CooldownMinutes)>
        ValidateRuleParametersAsync(MonitoringRuleRequest r, CancellationToken ct)
    {
        if (r.ClientId == Guid.Empty || r.FacilityId == Guid.Empty || string.IsNullOrWhiteSpace(r.Name) || r.Name.Length > 150 ||
            !Enum.IsDefined(r.Metric) || !Enum.IsDefined(r.Comparison) || !Enum.IsDefined(r.Severity))
        {
            throw new ValidationException("rule", "Provide exact scope, valid metric/comparison/severity, and name up to 150 characters.");
        }

        var spec = GetMetricSpec(r.Metric);
        if (r.Threshold < spec.MinThreshold || r.Threshold > spec.MaxThreshold)
        {
            throw new ValidationException("threshold", $"Threshold for {r.Metric} must be between {spec.MinThreshold} and {spec.MaxThreshold} ({spec.Unit}).");
        }

        var unit = string.IsNullOrWhiteSpace(r.ThresholdUnit) ? spec.Unit : r.ThresholdUnit.Trim();
        if (!string.Equals(unit, spec.Unit, StringComparison.OrdinalIgnoreCase))
        {
            throw new ValidationException("thresholdUnit", $"Metric {r.Metric} requires unit '{spec.Unit}', not '{unit}'.");
        }

        string? currencyCode = string.IsNullOrWhiteSpace(r.ThresholdCurrencyCode)
            ? null
            : r.ThresholdCurrencyCode.Trim().ToUpperInvariant();

        if (spec.RequiresCurrency && string.IsNullOrWhiteSpace(currencyCode))
        {
            throw new ValidationException("thresholdCurrencyCode", $"Metric {r.Metric} requires an active ISO 4217 currency code.");
        }
        if (!spec.AllowsOptionalCurrency && !string.IsNullOrWhiteSpace(currencyCode))
        {
            throw new ValidationException("thresholdCurrencyCode", $"Non-monetary metric {r.Metric} cannot specify a currency code.");
        }
        if (!string.IsNullOrWhiteSpace(currencyCode))
        {
            if (currencyCode.Length != 3 || !currencyCode.All(char.IsLetter))
                throw new ValidationException("thresholdCurrencyCode", "Currency code must be a 3-letter ISO 4217 code.");

            var isActiveCurrency = await db.Currencies
                .AsNoTracking()
                .AnyAsync(c => c.CurrencyCode == currencyCode && c.IsActive, ct);
            if (!isActiveCurrency)
                throw new ValidationException("thresholdCurrencyCode", $"Currency '{currencyCode}' is not an active CurrencyMaster record.");
        }

        DateTime? effFrom = r.EffectiveFromUtc.HasValue
            ? DateTime.SpecifyKind(r.EffectiveFromUtc.Value.ToUniversalTime(), DateTimeKind.Utc)
            : null;
        DateTime? effTo = r.EffectiveToUtc.HasValue
            ? DateTime.SpecifyKind(r.EffectiveToUtc.Value.ToUniversalTime(), DateTimeKind.Utc)
            : null;

        if (effFrom.HasValue && effTo.HasValue && effTo.Value < effFrom.Value)
            throw new ValidationException("effectiveDates", "EffectiveToUtc cannot be earlier than EffectiveFromUtc.");

        var windowDays = r.EvaluationWindowDays ?? 366;
        if (windowDays < 1 || windowDays > 366)
            throw new ValidationException("evaluationWindowDays", "EvaluationWindowDays must be between 1 and 366.");

        var cooldown = r.CooldownMinutes ?? 0;
        if (cooldown < 0 || cooldown > 43200)
            throw new ValidationException("cooldownMinutes", "CooldownMinutes must be between 0 and 43200.");

        return (spec.Category, spec.Unit, currencyCode, effFrom, effTo, windowDays, cooldown);
    }

    public async Task<MonitoringRule> CreateRuleAsync(MonitoringRuleRequest r, CancellationToken ct = default)
    {
        var (category, unit, currency, effFrom, effTo, windowDays, cooldown) = await ValidateRuleParametersAsync(r, ct);
        var caller = await authorization.VerifyCallerAsync(ct);
        EnsureMetricDomainAccess(caller, r.Metric);

        var scope = await authorization.ResolveAsync(r.ClientId, r.FacilityId, ct, isMutation: true);
        var effClientId = scope.ClientId ?? r.ClientId;
        var effFacilityId = scope.FacilityId ?? r.FacilityId;

        var (scopeValid, scopeError) = await ValidateActiveBusinessScopeAsync(effClientId, effFacilityId, DateTime.UtcNow, ct);
        if (!scopeValid)
            throw new ForbiddenException(scopeError!);

        var rule = new MonitoringRule
        {
            ClientId = effClientId,
            FacilityId = effFacilityId,
            Name = r.Name.Trim(),
            Metric = r.Metric,
            Comparison = r.Comparison,
            Threshold = r.Threshold,
            Severity = r.Severity,
            Enabled = r.Enabled,
            RuleVersion = 1,
            Category = category,
            ThresholdUnit = unit,
            ThresholdCurrencyCode = currency,
            EffectiveFromUtc = effFrom,
            EffectiveToUtc = effTo,
            EvaluationWindowDays = windowDays,
            CooldownMinutes = cooldown,
            LastEvaluationStatus = "NotEvaluated"
        };

        db.MonitoringRules.Add(rule);
        await db.SaveChangesAsync(ct);
        return rule;
    }

    public async Task<IReadOnlyList<MonitoringRule>> GetRulesAsync(Guid? clientId, Guid? facilityId, CancellationToken ct = default)
    {
        var caller = await authorization.VerifyCallerAsync(ct);
        var scope = await authorization.ResolveAsync(clientId, facilityId, ct);
        var allowedMetrics = GetAllowedMetrics(caller);

        return await scope.Apply(db.MonitoringRules.AsNoTracking())
            .Where(x => allowedMetrics.Contains(x.Metric))
            .OrderBy(x => x.Name)
            .ThenBy(x => x.Id)
            .Take(1000)
            .ToListAsync(ct);
    }

    private async Task<MonitoringRule> Rule(Guid id, CancellationToken ct)
    {
        var caller = await authorization.VerifyCallerAsync(ct);
        var rule = await authorization.RequireMonitoringRuleAsync(id, ct, isMutation: true);
        EnsureMetricDomainAccess(caller, rule.Metric);
        return rule;
    }

    public async Task<MonitoringRule> SetEnabledAsync(Guid id, bool enabled, CancellationToken ct = default)
    {
        var r = await Rule(id, ct);
        return await WithRuleLock(r, async () =>
        {
            r.Enabled = enabled;
            await db.SaveChangesAsync(ct);
            return r;
        }, ct);
    }

    public async Task<MonitoringRule> UpdateRuleAsync(Guid id, MonitoringRuleRequest request, CancellationToken ct = default)
    {
        var r = await Rule(id, ct);
        if (request.ClientId != r.ClientId || request.FacilityId != r.FacilityId || request.Metric != r.Metric)
        {
            throw new ValidationException("rule", "Scope and metric are immutable; supply valid name, comparison, severity and threshold.");
        }

        var (scopeValid, scopeError) = await ValidateActiveBusinessScopeAsync(r.ClientId, r.FacilityId, DateTime.UtcNow, ct);
        if (!scopeValid)
            throw new ForbiddenException(scopeError!);

        var (category, unit, currency, effFrom, effTo, windowDays, cooldown) = await ValidateRuleParametersAsync(request, ct);

        return await WithRuleLock(r, async () =>
        {
            var semanticsChanged =
                r.Comparison != request.Comparison ||
                r.Threshold != request.Threshold ||
                r.Severity != request.Severity ||
                !string.Equals(r.ThresholdCurrencyCode, currency, StringComparison.OrdinalIgnoreCase) ||
                r.EffectiveFromUtc != effFrom ||
                r.EffectiveToUtc != effTo ||
                r.EvaluationWindowDays != windowDays ||
                r.CooldownMinutes != cooldown;

            r.Name = request.Name.Trim();
            r.Comparison = request.Comparison;
            r.Threshold = request.Threshold;
            r.Severity = request.Severity;
            r.Enabled = request.Enabled;
            r.Category = category;
            r.ThresholdUnit = unit;
            r.ThresholdCurrencyCode = currency;
            r.EffectiveFromUtc = effFrom;
            r.EffectiveToUtc = effTo;
            r.EvaluationWindowDays = windowDays;
            r.CooldownMinutes = cooldown;
            if (semanticsChanged)
            {
                r.RuleVersion = Math.Max(1, r.RuleVersion) + 1;
            }

            await db.SaveChangesAsync(ct);
            return r;
        }, ct);
    }

    public async Task<MonitoringEvaluationResult> EvaluateAsync(Guid id, CancellationToken ct = default)
    {
        var rule = await Rule(id, ct);
        return await EvaluateWithFailureRecordingAsync(rule, "Manual", user.UserId, rethrowValidation: true, ct);
    }

    public async Task<MonitoringScopeEvaluationResult> EvaluateScopeAsync(Guid? clientId, Guid? facilityId, CancellationToken ct = default)
    {
        var caller = await authorization.VerifyCallerAsync(ct);
        var scope = await authorization.ResolveAsync(clientId, facilityId, ct, isMutation: true);
        var allowedMetrics = GetAllowedMetrics(caller);
        var startedAt = DateTime.UtcNow;

        var rules = await scope.Apply(db.MonitoringRules.IgnoreQueryFilters())
            .Where(x => x.Enabled && allowedMetrics.Contains(x.Metric))
            .OrderBy(x => x.Id)
            .Take(200)
            .ToListAsync(ct);

        int succeeded = 0, failed = 0, insufficient = 0, skippedOutOfWindow = 0;
        int alertsCreated = 0, alertsUpdated = 0, alertsReopened = 0, alertsAutoResolved = 0, deduplicated = 0;
        var runs = new List<MonitoringEvaluationRun>();

        foreach (var rule in rules)
        {
            var res = await EvaluateWithFailureRecordingAsync(rule, "Manual", user.UserId, rethrowValidation: false, ct);
            if (res.Outcome == "SkippedOutOfEffectiveWindow") skippedOutOfWindow++;
            else if (res.Outcome is "InsufficientEvidence" or "StaleEvidenceOnly") insufficient++;
            else if (res.Outcome == "Failed") failed++;
            else succeeded++;

            alertsCreated += res.Created;
            alertsUpdated += res.Updated;
            alertsReopened += res.Reopened;
            alertsAutoResolved += res.AutoResolved;
            deduplicated += res.Deduplicated;

            var persistedRun = await db.MonitoringEvaluationRuns.AsNoTracking()
                .FirstOrDefaultAsync(x => x.Id == res.EvaluationRunId, ct);
            if (persistedRun != null) runs.Add(persistedRun);
        }

        var completedAt = DateTime.UtcNow;
        var overallOutcome = rules.Count == 0
            ? "NoApplicableRules"
            : failed > 0 && succeeded == 0
                ? "Failed"
                : failed > 0
                    ? "CompletedWithFailures"
                    : insufficient == rules.Count
                        ? "InsufficientEvidence"
                        : "Completed";

        return new MonitoringScopeEvaluationResult(
            scope.FacilityId,
            scope.ClientId,
            startedAt,
            completedAt,
            rules.Count,
            succeeded,
            failed,
            insufficient,
            skippedOutOfWindow,
            alertsCreated,
            alertsUpdated,
            alertsReopened,
            alertsAutoResolved,
            deduplicated,
            overallOutcome,
            runs);
    }

    // Internal worker entry: loads each persisted exact scope itself; never accepts caller-selected bypass scope.
    internal async Task EvaluateScheduledAsync(CancellationToken ct)
    {
        Guid? after = null;
        while (true)
        {
            var query = db.MonitoringRules.IgnoreQueryFilters().Where(x => x.Enabled);
            if (after.HasValue) query = query.Where(x => x.Id.CompareTo(after.Value) > 0);
            var rules = await query.OrderBy(x => x.Id).Take(100).ToListAsync(ct);
            if (rules.Count == 0) break;
            foreach (var rule in rules)
            {
                await EvaluateWithFailureRecordingAsync(rule, "Scheduled", null, rethrowValidation: false, ct);
            }
            after = rules[^1].Id;
            db.ClearChangeTracker();
        }
    }

    /// <summary>
    /// P756-F04: Consistently records genuine execution failures across single-rule, scope-wide, and worker
    /// evaluations while preserving LastSuccessfulEvaluationAtUtc and previously valid active alerts.
    /// </summary>
    private async Task<MonitoringEvaluationResult> EvaluateWithFailureRecordingAsync(
        MonitoringRule rule,
        string triggerSource,
        Guid? evaluatedByUserId,
        bool rethrowValidation,
        CancellationToken ct)
    {
        var startedAt = DateTime.UtcNow;
        try
        {
            return await WithRuleLock(rule, () => EvaluateCoreAsync(rule, triggerSource, evaluatedByUserId, ct), ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (ValidationException) when (rethrowValidation)
        {
            throw;
        }
        catch (ForbiddenException) when (rethrowValidation)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger?.LogError(ex, "Monitoring rule {RuleId} evaluation failed ({Trigger}); preserving existing active alerts.", rule.Id, triggerSource);
            db.ClearChangeTracker();

            var failNow = DateTime.UtcNow;
            var errMsg = SanitizeError(ex.Message);
            var failedRun = new MonitoringEvaluationRun
            {
                ClientId = rule.ClientId,
                FacilityId = rule.FacilityId,
                RuleId = rule.Id,
                RuleNameSnapshot = rule.Name,
                RuleVersionSnapshot = Math.Max(1, rule.RuleVersion),
                MetricSnapshot = rule.Metric.ToString(),
                CategorySnapshot = string.IsNullOrWhiteSpace(rule.Category) ? GetMetricSpec(rule.Metric).Category : rule.Category,
                TriggerSource = triggerSource,
                StartedAtUtc = startedAt,
                CompletedAtUtc = failNow,
                Outcome = "Failed",
                ErrorMessage = errMsg,
                EvidenceBasis = "Evaluation failed; previously valid active alerts and LastSuccessfulEvaluationAtUtc were preserved untouched.",
                EvaluatedByUserId = evaluatedByUserId
            };
            try
            {
                db.MonitoringEvaluationRuns.Add(failedRun);
                var trackedRule = await db.MonitoringRules.IgnoreQueryFilters().FirstOrDefaultAsync(x => x.Id == rule.Id, ct);
                if (trackedRule != null)
                {
                    trackedRule.LastEvaluatedAtUtc = failNow;
                    // P756-F04: DO NOT overwrite trackedRule.LastSuccessfulEvaluationAtUtc on failure!
                    trackedRule.LastEvaluationStatus = "Failed";
                    trackedRule.LastEvaluationError = errMsg;
                }
                await db.SaveChangesAsync(ct);
            }
            catch (Exception persistEx)
            {
                logger?.LogWarning(persistEx, "Could not persist failed MonitoringEvaluationRun for rule {RuleId}.", rule.Id);
                db.ClearChangeTracker();
            }

            if (rethrowValidation)
                throw;

            return new MonitoringEvaluationResult(0, 0, 0, 0, failedRun.EvidenceBasis)
            {
                EvaluationRunId = failedRun.Id,
                Outcome = "Failed",
                StartedAtUtc = startedAt,
                CompletedAtUtc = failNow,
                RuleVersion = Math.Max(1, rule.RuleVersion)
            };
        }
    }

    private async Task<T> WithRuleLock<T>(MonitoringRule rule, Func<Task<T>> action, CancellationToken ct)
    {
        var gate = Gates[(int)((uint)rule.Id.GetHashCode() % 256)];
        await gate.WaitAsync(ct);
        try
        {
            if (db is Warehouse3PL.Infrastructure.Persistence.ApplicationDbContext relational && relational.Database.IsRelational())
            {
                var attempt = 0;
                return await relational.Database.CreateExecutionStrategy().ExecuteAsync(() => db.ExecuteInTransactionAsync(async () =>
                {
                    if (attempt++ > 0)
                    {
                        relational.ChangeTracker.Clear();
                        relational.Attach(rule);
                    }
                    // PostgreSQL transaction advisory locks serialize rule state across API/worker instances.
                    var key = BitConverter.ToInt64(rule.Id.ToByteArray(), 0);
                    await relational.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock({key})", ct);
                    await relational.Entry(rule).ReloadAsync(ct);
                    return await action();
                }, ct));
            }
            return await action();
        }
        finally
        {
            gate.Release();
        }
    }

    private sealed record Observation(
        string Key,
        decimal Value,
        DateTime? EvidenceTimestampUtc,
        string EvidenceAvailabilityStatus,
        string? CurrencyCode = null,
        string? FxProvenance = null,
        string? DetailSuffix = null,
        string? LegacyEvidenceKey = null);

    /// <summary>
    /// P756-F01: Exact parity with AnalyticsQueryService.ComputeCompatibleUtilization.
    /// Excludes scheduled/observed breaks from denominator, preserves explicit 0-minute breaks,
    /// requires HasAuthoritativeSchedule == true, includes OvernightContinuationSplit productive
    /// minutes strictly with their owning (WorkerUserId, FacilityLocalDate) shift, and reports
    /// partial worker coverage transparently.
    /// </summary>
    private static (bool IsUtilAvailable, decimal UtilPercent, int ScheduledRowCount, int UnscheduledRowCount)
        ComputeCompatibleWorkforceUtilization(IReadOnlyList<DailyWorkerProductivitySummary> rows)
    {
        var schedRows = rows
            .Where(s => s.HasAuthoritativeSchedule == true &&
                        Math.Max(0m, s.TotalShiftMinutes - Math.Max(s.ScheduledBreakMinutes, s.ObservedBreakMinutes ?? 0m)) > 0m)
            .ToList();

        var ownedShiftKeys = schedRows
            .Where(s => !string.IsNullOrWhiteSpace(s.FacilityLocalDate))
            .Select(s => (s.WorkerUserId, s.FacilityLocalDate!))
            .ToHashSet();

        var continuationRows = rows
            .Where(s => s.HasAuthoritativeSchedule != true &&
                        string.Equals(s.ShiftMinutesSource, "OvernightContinuationSplit", StringComparison.OrdinalIgnoreCase) &&
                        !string.IsNullOrWhiteSpace(s.FacilityLocalDate) &&
                        ownedShiftKeys.Contains((s.WorkerUserId, s.FacilityLocalDate!)))
            .ToList();

        var unscheduledCount = rows.Count - schedRows.Count - continuationRows.Count;

        if (schedRows.Count == 0)
            return (false, 0m, 0, Math.Max(1, unscheduledCount));

        var availMins = schedRows.Sum(s =>
        {
            var effBreak = Math.Max(s.ScheduledBreakMinutes, s.ObservedBreakMinutes ?? 0m);
            return Math.Max(0m, s.TotalShiftMinutes - effBreak);
        });
        if (availMins <= 0m)
            return (false, 0m, schedRows.Count, unscheduledCount);

        var productiveMins = schedRows.Sum(s => s.ProductiveWorkMinutes) +
                             continuationRows.Sum(s => s.ProductiveWorkMinutes);

        return (true, Math.Round((productiveMins / availMins) * 100m, 2), schedRows.Count, unscheduledCount);
    }

    private async Task<MonitoringEvaluationResult> EvaluateCoreAsync(
        MonitoringRule rule,
        string triggerSource,
        Guid? evaluatedByUserId,
        CancellationToken ct)
    {
        if (!rule.Enabled)
            throw new ValidationException("rule", "Disabled rules cannot be evaluated.");

        var startedAt = DateTime.UtcNow;
        var now = startedAt;
        var spec = GetMetricSpec(rule.Metric);
        var ruleVersion = Math.Max(1, rule.RuleVersion);
        var category = string.IsNullOrWhiteSpace(rule.Category) ? spec.Category : rule.Category;
        var unit = string.IsNullOrWhiteSpace(rule.ThresholdUnit) ? spec.Unit : rule.ThresholdUnit;

        // P756-F05 & P756-F05-R01: Revalidate active, effective Client, Facility, and ClientFacilityAccess at evaluation entry!
        var (scopeValid, scopeError) = await ValidateActiveBusinessScopeAsync(rule.ClientId, rule.FacilityId, startedAt, ct);
        if (!scopeValid)
        {
            var blockedRun = new MonitoringEvaluationRun
            {
                ClientId = rule.ClientId,
                FacilityId = rule.FacilityId,
                RuleId = rule.Id,
                RuleNameSnapshot = rule.Name,
                RuleVersionSnapshot = ruleVersion,
                MetricSnapshot = rule.Metric.ToString(),
                CategorySnapshot = category,
                TriggerSource = triggerSource,
                StartedAtUtc = startedAt,
                CompletedAtUtc = DateTime.UtcNow,
                Outcome = "Failed",
                ErrorMessage = scopeError,
                EvidenceBasis = $"Evaluation blocked: {scopeError}",
                EvaluatedByUserId = evaluatedByUserId
            };
            rule.LastEvaluatedAtUtc = blockedRun.CompletedAtUtc;
            rule.LastEvaluationStatus = "Failed";
            rule.LastEvaluationError = scopeError;
            db.MonitoringEvaluationRuns.Add(blockedRun);
            await db.SaveChangesAsync(ct);

            if (triggerSource == "Manual")
                throw new ForbiddenException(scopeError!);

            return new MonitoringEvaluationResult(0, 0, 0, 0, blockedRun.EvidenceBasis)
            {
                EvaluationRunId = blockedRun.Id,
                Outcome = "Failed",
                StartedAtUtc = startedAt,
                CompletedAtUtc = blockedRun.CompletedAtUtc,
                RuleVersion = ruleVersion
            };
        }

        // Effective-date window check (preserve existing active alerts)
        if ((rule.EffectiveFromUtc.HasValue && now < rule.EffectiveFromUtc.Value) ||
            (rule.EffectiveToUtc.HasValue && now > rule.EffectiveToUtc.Value))
        {
            var skipRun = new MonitoringEvaluationRun
            {
                ClientId = rule.ClientId,
                FacilityId = rule.FacilityId,
                RuleId = rule.Id,
                RuleNameSnapshot = rule.Name,
                RuleVersionSnapshot = ruleVersion,
                MetricSnapshot = rule.Metric.ToString(),
                CategorySnapshot = category,
                TriggerSource = triggerSource,
                StartedAtUtc = startedAt,
                CompletedAtUtc = DateTime.UtcNow,
                Outcome = "SkippedOutOfEffectiveWindow",
                EvidenceBasis = "Rule is outside its configured UTC effective date window; existing active alerts preserved.",
                EvaluatedByUserId = evaluatedByUserId
            };
            rule.LastEvaluatedAtUtc = skipRun.CompletedAtUtc;
            rule.LastEvaluationStatus = "SkippedOutOfEffectiveWindow";
            rule.LastEvaluationError = null;
            db.MonitoringEvaluationRuns.Add(skipRun);
            await db.SaveChangesAsync(ct);

            return new MonitoringEvaluationResult(0, 0, 0, 0, skipRun.EvidenceBasis)
            {
                EvaluationRunId = skipRun.Id,
                Outcome = skipRun.Outcome,
                StartedAtUtc = skipRun.StartedAtUtc,
                CompletedAtUtc = skipRun.CompletedAtUtc,
                RuleVersion = ruleVersion
            };
        }

        // Validate facility timezone strictly when configured (never silently reinterpret invalid TZ as UTC)
        var facility = await db.Facilities.IgnoreQueryFilters().AsNoTracking()
            .FirstOrDefaultAsync(f => f.Id == rule.FacilityId, ct);
        if (facility != null && !string.IsNullOrWhiteSpace(facility.Timezone) && !TryResolveTimeZone(facility.Timezone, out _))
        {
            var tzErr = $"Invalid configured facility timezone '{facility.Timezone}' for facility {facility.FacilityCode}; refusing silent UTC fallback.";
            var failRun = new MonitoringEvaluationRun
            {
                ClientId = rule.ClientId,
                FacilityId = rule.FacilityId,
                RuleId = rule.Id,
                RuleNameSnapshot = rule.Name,
                RuleVersionSnapshot = ruleVersion,
                MetricSnapshot = rule.Metric.ToString(),
                CategorySnapshot = category,
                TriggerSource = triggerSource,
                StartedAtUtc = startedAt,
                CompletedAtUtc = DateTime.UtcNow,
                Outcome = "Failed",
                ErrorMessage = tzErr,
                EvidenceBasis = tzErr,
                EvaluatedByUserId = evaluatedByUserId
            };
            rule.LastEvaluatedAtUtc = failRun.CompletedAtUtc;
            rule.LastEvaluationStatus = "Failed";
            rule.LastEvaluationError = tzErr;
            db.MonitoringEvaluationRuns.Add(failRun);
            await db.SaveChangesAsync(ct);

            return new MonitoringEvaluationResult(0, 0, 0, 0, tzErr)
            {
                EvaluationRunId = failRun.Id,
                Outcome = "Failed",
                StartedAtUtc = failRun.StartedAtUtc,
                CompletedAtUtc = failRun.CompletedAtUtc,
                RuleVersion = ruleVersion
            };
        }

        var windowDays = Math.Clamp(rule.EvaluationWindowDays <= 0 ? 366 : rule.EvaluationWindowDays, 1, 366);
        var cutoff = now.AddDays(-windowDays);
        var staleProjectionCutoff = now.Date.AddDays(-StaleProjectionDays);
        var scope = new TransportationQueryScope(rule.ClientId, rule.FacilityId, null);
        var observations = new List<Observation>();
        var insufficientEvidenceCount = 0;
        var ambiguousLegacyPrefixesForRule = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // Load active CurrencyMaster lookup once for financial metrics (P756-F02 fail-closed evaluation-time revalidation)
        Dictionary<string, int>? activeCurrencies = null;
        if (rule.Metric is MonitoringMetric.FreightVariancePercent or MonitoringMetric.ProfitabilityContributionMarginPercent or MonitoringMetric.ProfitabilityNetContributionAmount)
        {
            activeCurrencies = await db.Currencies.AsNoTracking()
                .Where(c => c.IsActive)
                .ToDictionaryAsync(c => c.CurrencyCode.ToUpperInvariant(), c => c.MinorUnits, StringComparer.OrdinalIgnoreCase, ct);
        }

        switch (rule.Metric)
        {
            case MonitoringMetric.StockAvailable:
            case MonitoringMetric.DamagedStockPercent:
            {
                // P756-F06: Current operational stock state — NEVER discard solely because UpdatedAt is old.
                // Stable business key: (ClientId, FacilityId, ItemId, LocationId)
                var stocks = await scope.Apply(db.StockOnHand.IgnoreQueryFilters().AsNoTracking()).ToListAsync(ct);
                foreach (var grp in stocks.GroupBy(s => (s.ItemId, s.LocationId)))
                {
                    var key = $"stock:{grp.Key.ItemId:N}:{grp.Key.LocationId:N}";
                    var lastTs = grp.Max(s => s.UpdatedAt ?? s.CreatedAt);
                    if (rule.Metric == MonitoringMetric.StockAvailable)
                    {
                        observations.Add(new(key, grp.Sum(s => s.QtyAvailable), lastTs, "AuthoritativeCurrentStock"));
                    }
                    else
                    {
                        var totalQty = grp.Sum(s => s.TotalQuantity);
                        if (totalQty > 0m)
                        {
                            var damagedPct = Math.Round(grp.Sum(s => s.QtyDamaged) / totalQty * 100m, 4);
                            observations.Add(new(key, damagedPct, lastTs, "AuthoritativeCurrentStock"));
                        }
                        else
                        {
                            insufficientEvidenceCount++;
                        }
                    }
                }
                break;
            }
            case MonitoringMetric.ShipmentTransitHours:
            {
                // P756-F06: Elapsed transit time — preserve long-running shipments without artificial business-calendar distortion.
                var shipments = await scope.Apply(db.Shipments.IgnoreQueryFilters().AsNoTracking())
                    .Where(x => !x.IsDeleted && x.Status == ShipmentStatus.Dispatched && x.DeliveredAtUtc == null && x.DispatchedAtUtc != null && x.DispatchedAtUtc <= now)
                    .ToListAsync(ct);
                observations.AddRange(shipments.Select(s => new Observation(
                    $"shipment:{s.Id:N}",
                    Math.Round((decimal)(now - s.DispatchedAtUtc!.Value).TotalHours, 4),
                    s.DispatchedAtUtc,
                    "AuthoritativeElapsedTime")));
                break;
            }
            case MonitoringMetric.SlaLateHours:
            {
                // P756-F06: Keyed by stable ShipmentId (not replaceable CarrierSlaComplianceRecord.Id); unknown SLA never breaches.
                var allCandidateSla = await scope.Apply(db.CarrierSlaComplianceRecords.IgnoreQueryFilters().AsNoTracking())
                    .Where(x => x.DeliveredAtUtc == null &&
                                x.EstimatedDeliveryDateUtc != null &&
                                x.EstimatedDeliveryDateUtc >= cutoff &&
                                x.EstimatedDeliveryDateUtc <= now &&
                                db.Shipments.IgnoreQueryFilters().Any(s =>
                                    s.Id == x.ShipmentId && s.ClientId == x.ClientId && s.FacilityId == x.FacilityId &&
                                    !s.IsDeleted && s.DeliveredAtUtc == null))
                    .ToListAsync(ct);

                foreach (var s in allCandidateSla)
                {
                    if (s.SlaPolicyId == null || s.EvaluationStatus != SlaEvaluationStatus.Evaluated)
                    {
                        insufficientEvidenceCount++;
                        continue;
                    }
                    observations.Add(new(
                        $"sla:{s.ShipmentId:N}",
                        Math.Max(0m, Math.Round((decimal)(now - s.EstimatedDeliveryDateUtc!.Value).TotalHours, 4)),
                        s.EstimatedDeliveryDateUtc,
                        "AuthoritativeBusinessCalendarSla"));
                }
                break;
            }
            case MonitoringMetric.FreightVariancePercent:
            {
                // P756-F02-R01: Cross-date shipment/package-level authoritative CarrierCostRecords matching.
                // 1) Identify candidate ShipmentIds with any CarrierCostRecord in [cutoff, now].
                // 2) Load their COMPLETE cross-period CarrierCostRecords (so Day 1 quote matches Day 3 actual!).
                // 3) Group by (ShipmentId, PackageId ?? Guid.Empty) to preserve independent charge components
                //    and deduplicate lifecycle replacements (Reconciled > ActualConfirmed > Invoiced).
                // 4) Match authoritative Estimated quote against winning actual in the SAME active native currency,
                //    attributed deterministically to actual.CostAssessedAtUtc within [cutoff, now].
                var targetCurrFilter = string.IsNullOrWhiteSpace(rule.ThresholdCurrencyCode)
                    ? null
                    : rule.ThresholdCurrencyCode.Trim().ToUpperInvariant();
                if (targetCurrFilter != null && !activeCurrencies!.ContainsKey(targetCurrFilter))
                {
                    insufficientEvidenceCount++;
                    break;
                }

                var candidateShipmentIds = await scope.Apply(db.CarrierCostRecords.IgnoreQueryFilters().AsNoTracking())
                    .Where(c => c.CostAssessedAtUtc >= cutoff && c.CostAssessedAtUtc <= now)
                    .Select(c => c.ShipmentId)
                    .Distinct()
                    .ToListAsync(ct);

                if (candidateShipmentIds.Count > 0)
                {
                    var allShipmentCosts = await scope.Apply(db.CarrierCostRecords.IgnoreQueryFilters().AsNoTracking())
                        .Where(c => candidateShipmentIds.Contains(c.ShipmentId) && c.CostAssessedAtUtc <= now)
                        .ToListAsync(ct);

                    var activeShipmentIds = (await scope.Apply(db.Shipments.IgnoreQueryFilters().AsNoTracking())
                        .Where(s => candidateShipmentIds.Contains(s.Id) && !s.IsDeleted)
                        .Select(s => s.Id)
                        .ToListAsync(ct))
                        .ToHashSet();

                    var expectedPackagesByShipment = (await scope.Apply(db.Packages.IgnoreQueryFilters().AsNoTracking())
                        .Where(p => p.ShipmentId.HasValue && candidateShipmentIds.Contains(p.ShipmentId.Value) && !p.IsDeleted)
                        .Select(p => new { ShipmentId = p.ShipmentId!.Value, p.Id })
                        .ToListAsync(ct))
                        .GroupBy(p => p.ShipmentId)
                        .ToDictionary(g => g.Key, g => g.Select(x => x.Id).ToHashSet());

                    foreach (var shipGrp in allShipmentCosts.GroupBy(c => c.ShipmentId))
                    {
                        var shipRecords = shipGrp.ToList();
                        var shpOnly = shipRecords.Where(c => !c.PackageId.HasValue || c.PackageId == Guid.Empty).ToList();
                        var pkgOnly = shipRecords.Where(c => c.PackageId.HasValue && c.PackageId != Guid.Empty).ToList();

                        // Establish unambiguous package prefix ownership across BOTH CarrierCostRecords and db.Packages:
                        // automatic legacy 8-char EvidenceKey matching is allowed ONLY when 1 single package maps to that 8-char prefix.
                        expectedPackagesByShipment.TryGetValue(shipGrp.Key, out var expectedPackageIds);
                        var ambiguousPkgPrefixes = (expectedPackageIds ?? Enumerable.Empty<Guid>())
                            .Concat(pkgOnly.Select(c => c.PackageId!.Value))
                            .Distinct()
                            .GroupBy(pid => pid.ToString("N")[..8], StringComparer.OrdinalIgnoreCase)
                            .Where(g => g.Count() > 1)
                            .Select(g => g.Key)
                            .ToHashSet(StringComparer.OrdinalIgnoreCase);

                        foreach (var ambPrefix in ambiguousPkgPrefixes)
                        {
                            ambiguousLegacyPrefixesForRule.Add($"freight:{shipGrp.Key:N}:{ambPrefix}:");
                        }

                        if (shpOnly.Count > 0 && pkgOnly.Count == 0)
                        {
                            // Pure shipment-level records
                            var (obs, isInsuff) = TryResolveFreightUnitObservation(
                                shipGrp.Key, null, shpOnly, cutoff, now, staleProjectionCutoff, activeCurrencies!, targetCurrFilter);
                            if (obs != null) observations.Add(obs);
                            else if (isInsuff) insufficientEvidenceCount++;
                        }
                        else if (pkgOnly.Count > 0 && shpOnly.Count == 0)
                        {
                            // Pure package-level records (each PackageId preserved independently with full 32-char PackageId:N)
                            foreach (var pkgGrp in pkgOnly.GroupBy(c => c.PackageId!.Value))
                            {
                                var allowLegacyCompat = !ambiguousPkgPrefixes.Contains(pkgGrp.Key.ToString("N")[..8]);
                                var (obs, isInsuff) = TryResolveFreightUnitObservation(
                                    shipGrp.Key, pkgGrp.Key, [.. pkgGrp], cutoff, now, staleProjectionCutoff, activeCurrencies!, targetCurrFilter, allowLegacyCompat);
                                if (obs != null) observations.Add(obs);
                                else if (isInsuff) insufficientEvidenceCount++;
                            }
                        }
                        else
                        {
                            // Mixed shipment-level AND package-level records on the SAME shipment:
                            // NEVER double-count redundant levels!
                            var pkgEvaluations = pkgOnly
                                .GroupBy(c => c.PackageId!.Value)
                                .Select(pkgGrp => TryResolveFreightUnitObservation(
                                    shipGrp.Key,
                                    pkgGrp.Key,
                                    [.. pkgGrp],
                                    cutoff,
                                    now,
                                    staleProjectionCutoff,
                                    activeCurrencies!,
                                    targetCurrFilter,
                                    !ambiguousPkgPrefixes.Contains(pkgGrp.Key.ToString("N")[..8])))
                                .ToList();

                            if (pkgEvaluations.Any(e => e.Obs != null))
                            {
                                // Package-level has complete matched pair(s) -> emit package units ONLY; suppress redundant shipment-level aggregate.
                                foreach (var (obs, isInsuff) in pkgEvaluations)
                                {
                                    if (obs != null) observations.Add(obs);
                                    else if (isInsuff) insufficientEvidenceCount++;
                                }
                            }
                            else
                            {
                                var (shpObs, shpInsuff) = TryResolveFreightUnitObservation(
                                    shipGrp.Key, null, shpOnly, cutoff, now, staleProjectionCutoff, activeCurrencies!, targetCurrFilter);
                                if (shpObs != null)
                                {
                                    // Shipment-level has complete matched pair -> emit shipment-level ONLY; suppress redundant/partial package rows.
                                    observations.Add(shpObs);
                                }
                                else
                                {
                                    // Cross-granularity complement check (P756-F02-R02): requires complete authoritative package cohort!
                                    var (compObs, compInsuff) = TryResolveCrossGranularityShipmentObservation(
                                        shipGrp.Key,
                                        activeShipmentIds.Contains(shipGrp.Key),
                                        expectedPackageIds,
                                        shpOnly,
                                        pkgOnly,
                                        cutoff,
                                        now,
                                        staleProjectionCutoff,
                                        activeCurrencies!,
                                        targetCurrFilter);
                                    if (compObs != null) observations.Add(compObs);
                                    else if (compInsuff || shpInsuff || pkgEvaluations.Any(e => e.Insufficient))
                                        insufficientEvidenceCount++;
                                }
                            }
                        }
                    }
                }
                else
                {
                    // Fallback to CarrierFreightCostSummaries when no CarrierCostRecords exist.
                    // P756-F02-R01: Equal quoted/billed shipment counts do NOT prove shipment-level identity;
                    // explicitly classify as UnverifiedProjectedSummaryVariance (NEVER AuthoritativeMatchedFreight).
                    var costQuery = scope.Apply(db.CarrierFreightCostSummaries.IgnoreQueryFilters().AsNoTracking())
                        .Where(x => x.DateUtc >= cutoff && x.DateUtc <= now && x.TimeGrain == TimeGrain.Daily);
                    if (targetCurrFilter != null)
                        costQuery = costQuery.Where(x => x.Currency == targetCurrFilter);

                    var costs = await costQuery.ToListAsync(ct);
                    foreach (var s in costs)
                    {
                        var nativeCurr = s.Currency?.Trim().ToUpperInvariant() ?? "";
                        if (string.IsNullOrWhiteSpace(nativeCurr) || !activeCurrencies!.ContainsKey(nativeCurr) ||
                            s.TotalQuotedAmountUsd <= 0m || s.TotalShipmentsQuotedCount <= 0 || s.TotalShipmentsBilledCount <= 0 ||
                            s.TotalShipmentsQuotedCount != s.TotalShipmentsBilledCount)
                        {
                            insufficientEvidenceCount++;
                            continue;
                        }
                        var variancePct = Math.Round((s.TotalBilledAmountUsd - s.TotalQuotedAmountUsd) / s.TotalQuotedAmountUsd * 100m, 4);
                        var avail = s.DateUtc.Date < staleProjectionCutoff ? "StaleProjection" : "UnverifiedSummaryVariance";
                        var carrierKey = string.IsNullOrWhiteSpace(s.CarrierCode) ? "ALL" : s.CarrierCode.Trim().ToUpperInvariant();
                        observations.Add(new(
                            $"freight:{carrierKey}:{s.DateUtc:yyyyMMdd}:{nativeCurr}",
                            variancePct,
                            s.DateUtc,
                            avail,
                            CurrencyCode: nativeCurr,
                            FxProvenance: "NativeCurrencyUnverifiedSummaryVariance",
                            DetailSuffix: $"[{nativeCurr}, unverified projected summary — equal counts ({s.TotalShipmentsBilledCount}) do not prove shipment-level identity]"));
                    }
                }
                break;
            }
            case MonitoringMetric.WorkforceUtilizationPercent:
            {
                // P756-F01: Exact parity with AnalyticsQueryService.ComputeCompatibleUtilization!
                // Group by FacilityLocalDate (when available) so overnight continuation splits on DateUtc+1
                // share the exact shift bucket with their owning shift denominator.
                var wfRows = await db.DailyWorkerProductivitySummaries.IgnoreQueryFilters().AsNoTracking()
                    .Where(w => w.FacilityId == rule.FacilityId && w.DateUtc >= cutoff.Date && w.DateUtc <= now.Date)
                    .ToListAsync(ct);

                foreach (var dayGroup in wfRows.GroupBy(w => !string.IsNullOrWhiteSpace(w.FacilityLocalDate)
                    ? w.FacilityLocalDate!.Trim()
                    : w.DateUtc.Date.ToString("yyyy-MM-dd")))
                {
                    var groupList = dayGroup.ToList();
                    var (isAvail, utilPct, schedCount, unschedCount) = ComputeCompatibleWorkforceUtilization(groupList);
                    if (!isAvail)
                    {
                        insufficientEvidenceCount++;
                        continue;
                    }

                    var latestDateUtc = groupList.Max(w => w.DateUtc.Date);
                    var isPartial = unschedCount > 0;
                    if (isPartial) insufficientEvidenceCount += unschedCount;
                    var availStatus = latestDateUtc < staleProjectionCutoff
                        ? "StaleProjection"
                        : isPartial
                            ? "PartialFacilityCoverage"
                            : "AuthoritativeFacilityAggregate";

                    observations.Add(new(
                        $"workforce:{dayGroup.Key}",
                        utilPct,
                        latestDateUtc,
                        availStatus,
                        DetailSuffix: $"(facility-wide aggregate, {schedCount}/{schedCount + unschedCount} scheduled records; breaks excluded; not client-specific)"));
                }
                break;
            }
            case MonitoringMetric.ProfitabilityContributionMarginPercent:
            {
                // P756-F02 & P756-F06: Canonical currency-partitioned profitability ONLY; ALWAYS labeled PartialContribution!
                var targetCurrFilter = string.IsNullOrWhiteSpace(rule.ThresholdCurrencyCode)
                    ? null
                    : rule.ThresholdCurrencyCode.Trim().ToUpperInvariant();
                if (targetCurrFilter != null && !activeCurrencies!.ContainsKey(targetCurrFilter))
                {
                    insufficientEvidenceCount++;
                    break;
                }

                var partQuery = scope.Apply(db.DailyClientProfitabilityPartitions.IgnoreQueryFilters().AsNoTracking())
                    .Where(p => p.DateUtc >= cutoff.Date && p.DateUtc <= now.Date);
                if (targetCurrFilter != null)
                    partQuery = partQuery.Where(p => p.CurrencyCode == targetCurrFilter);

                var parts = await partQuery.ToListAsync(ct);
                foreach (var p in parts)
                {
                    var srcCurr = p.CurrencyCode?.Trim().ToUpperInvariant() ?? "";
                    if (string.IsNullOrWhiteSpace(srcCurr) || !activeCurrencies!.ContainsKey(srcCurr) ||
                        !p.HasRevenueEvidence || !p.HasAuthoritativeCostEvidence || !p.AuthoritativeContribution.HasValue ||
                        p.NetOperatingRevenue <= 0m || !p.PartialContributionMarginPercent.HasValue ||
                        p.UnresolvedTaxCreditNotesCount > 0)
                    {
                        insufficientEvidenceCount++;
                        continue;
                    }

                    var avail = p.DateUtc.Date < staleProjectionCutoff ? "StaleProjection" : "PartialContribution";
                    observations.Add(new(
                        $"prof_margin:{p.DateUtc:yyyyMMdd}:{srcCurr}",
                        p.PartialContributionMarginPercent.Value,
                        p.DateUtc,
                        avail,
                        CurrencyCode: srcCurr,
                        FxProvenance: "NativeCurrencyPartialContribution",
                        DetailSuffix: $"[{srcCurr}, PartialContribution — excludes overhead, unallocated shared costs & estimated costs]"));
                }
                break;
            }
            case MonitoringMetric.ProfitabilityNetContributionAmount:
            {
                // P756-F02: Revalidate active target CurrencyMaster, active source CurrencyMaster, and strict
                // ValuationDateUtc FX boundary (NEVER select next-day FX rate for an earlier valuation date!).
                var targetCurrency = rule.ThresholdCurrencyCode?.Trim().ToUpperInvariant();
                if (string.IsNullOrWhiteSpace(targetCurrency) || !activeCurrencies!.TryGetValue(targetCurrency, out var targetMinorUnits))
                {
                    insufficientEvidenceCount++;
                    break;
                }

                var parts = await scope.Apply(db.DailyClientProfitabilityPartitions.IgnoreQueryFilters().AsNoTracking())
                    .Where(p => p.DateUtc >= cutoff.Date && p.DateUtc <= now.Date)
                    .ToListAsync(ct);

                var approvedRates = await db.FxRateRecords.AsNoTracking()
                    .Where(fx => fx.IsActive && fx.ApprovalStatus == FxRateApprovalStatus.VerifiedApproved && fx.QuoteCurrencyCode == targetCurrency)
                    .ToListAsync(ct);

                foreach (var p in parts)
                {
                    var srcCurr = p.CurrencyCode?.Trim().ToUpperInvariant() ?? "";
                    if (string.IsNullOrWhiteSpace(srcCurr) || !activeCurrencies!.ContainsKey(srcCurr) ||
                        !p.HasRevenueEvidence || !p.HasAuthoritativeCostEvidence || !p.AuthoritativeContribution.HasValue ||
                        p.UnresolvedTaxCreditNotesCount > 0)
                    {
                        insufficientEvidenceCount++;
                        continue;
                    }

                    var valuationDateUtc = DateTime.SpecifyKind(p.DateUtc.Date, DateTimeKind.Utc);
                    var avail = valuationDateUtc < staleProjectionCutoff ? "StaleProjection" : "PartialContribution";

                    if (string.Equals(srcCurr, targetCurrency, StringComparison.OrdinalIgnoreCase))
                    {
                        observations.Add(new(
                            $"prof_contrib:{p.DateUtc:yyyyMMdd}:{srcCurr}->{targetCurrency}",
                            Math.Round(p.AuthoritativeContribution.Value, targetMinorUnits, MidpointRounding.AwayFromZero),
                            valuationDateUtc,
                            avail,
                            CurrencyCode: targetCurrency,
                            FxProvenance: "NativeCurrency",
                            DetailSuffix: $"[{targetCurrency}, PartialContribution — excludes overhead & unallocated pools]"));
                    }
                    else
                    {
                        // P756-F02: Strict ValuationDateUtc boundary: EffectiveFromUtc <= valuationDateUtc AND PublishedAtUtc <= valuationDateUtc!
                        var fx = approvedRates
                            .Where(r => string.Equals(r.BaseCurrencyCode, srcCurr, StringComparison.OrdinalIgnoreCase) &&
                                        r.EffectiveFromUtc <= valuationDateUtc &&
                                        r.PublishedAtUtc <= valuationDateUtc &&
                                        (!r.EffectiveToUtc.HasValue || r.EffectiveToUtc.Value >= valuationDateUtc) &&
                                        r.UnitMultiplier > 0 && r.MidRate > 0)
                            .OrderByDescending(r => r.EffectiveFromUtc)
                            .FirstOrDefault();

                        if (fx == null)
                        {
                            insufficientEvidenceCount++;
                            continue;
                        }

                        var converted = Math.Round(p.AuthoritativeContribution.Value * (fx.MidRate / fx.UnitMultiplier), targetMinorUnits, MidpointRounding.AwayFromZero);
                        observations.Add(new(
                            $"prof_contrib:{p.DateUtc:yyyyMMdd}:{srcCurr}->{targetCurrency}",
                            converted,
                            valuationDateUtc,
                            avail,
                            CurrencyCode: targetCurrency,
                            FxProvenance: $"VerifiedApprovedFX:{srcCurr}->{targetCurrency}@{fx.MidRate}/{fx.UnitMultiplier}(eff:{fx.EffectiveFromUtc:yyyy-MM-dd},val:{valuationDateUtc:yyyy-MM-dd})",
                            DetailSuffix: $"[{srcCurr}->{targetCurrency} via VerifiedApproved FX, PartialContribution]"));
                    }
                }
                break;
            }
            case MonitoringMetric.SpaceCubeUtilizationPercent:
            {
                // P756-F05: Strictly client-scoped snapshots (NEVER silently widen to ClientId == null shared capacity!)
                var snaps = await db.DailyInventoryUtilizationSnapshots.IgnoreQueryFilters().AsNoTracking()
                    .Where(s => s.FacilityId == rule.FacilityId &&
                                s.ClientId == rule.ClientId &&
                                s.DateUtc >= cutoff.Date &&
                                s.DateUtc <= now.Date &&
                                s.TimeGrain == TimeGrain.Daily)
                    .ToListAsync(ct);

                foreach (var s in snaps)
                {
                    if (s.TotalCapacityCubicMeters <= 0m)
                    {
                        insufficientEvidenceCount++;
                        continue;
                    }
                    var avail = s.DateUtc.Date < staleProjectionCutoff ? "StaleProjection" : "AuthoritativePhysicalCapacity";
                    observations.Add(new(
                        $"space:{s.DateUtc:yyyyMMdd}",
                        s.VolumetricCubeFillPercent,
                        s.DateUtc,
                        avail,
                        DetailSuffix: "(authoritative client-scoped physical cube fill)"));
                }
                break;
            }
        }

        // P756-F04-R01 & P756-F06-R01: Partition fresh vs stale analytical observations.
        // Stale analytical projections (EvidenceAvailabilityStatus == "StaleProjection") MUST NOT
        // create new alerts, auto-resolve active alerts, reopen closed occurrences, or overwrite
        // ObservedValue / LastObservedAtUtc on existing active alerts.
        var freshObservations = observations.Where(o => o.EvidenceAvailabilityStatus != "StaleProjection").ToList();
        var staleObservations = observations.Where(o => o.EvidenceAvailabilityStatus == "StaleProjection").ToList();
        if (staleObservations.Count > 0)
        {
            insufficientEvidenceCount += staleObservations.Count;
        }

        // Load all occurrences for this rule (active + historical) to compute OccurrenceNumber & enforce cooldown
        var allRuleAlerts = await scope.Apply(db.MonitoringAlerts.IgnoreQueryFilters())
            .Where(x => x.RuleId == rule.Id)
            .ToListAsync(ct);

        // If any active/acknowledged historical alert uses an AMBIGUOUS 8-char package key shared by >=2 packages on the
        // same shipment, preserve it untouched for manual reconciliation and report incomplete coverage truthfully.
        if (ambiguousLegacyPrefixesForRule.Count > 0)
        {
            var ambiguousOpenCount = allRuleAlerts.Count(x =>
                x.IsActiveOccurrence &&
                ambiguousLegacyPrefixesForRule.Any(p => x.EvidenceKey.StartsWith(p, StringComparison.OrdinalIgnoreCase) &&
                    x.EvidenceKey.Length == p.Length + 3));
            if (ambiguousOpenCount > 0)
                insufficientEvidenceCount += ambiguousOpenCount;
        }

        int created = 0, updated = 0, reopened = 0, breaches = 0, autoResolved = 0, deduplicated = 0;
        var consumedLegacyAlertIds = new HashSet<Guid>();

        foreach (var obs in freshObservations)
        {
            bool breach = IsBreach(obs.Value, rule.Comparison, rule.Threshold);
            var exactAlerts = allRuleAlerts.Where(x => x.EvidenceKey == obs.Key).ToList();
            var legacyAlerts = !string.IsNullOrWhiteSpace(obs.LegacyEvidenceKey)
                ? allRuleAlerts.Where(x => x.EvidenceKey == obs.LegacyEvidenceKey && !consumedLegacyAlertIds.Contains(x.Id)).ToList()
                : [];
            var keyAlerts = exactAlerts.Count > 0 && legacyAlerts.Count > 0
                ? exactAlerts.Concat(legacyAlerts).ToList()
                : exactAlerts.Count > 0 ? exactAlerts : legacyAlerts;

            var openAlert = exactAlerts.FirstOrDefault(x => x.IsActiveOccurrence && (x.Status == MonitoringAlertStatus.Active || x.Status == MonitoringAlertStatus.Acknowledged))
                ?? legacyAlerts.FirstOrDefault(x => x.IsActiveOccurrence && (x.Status == MonitoringAlertStatus.Active || x.Status == MonitoringAlertStatus.Acknowledged));
            var latestClosed = keyAlerts
                .Where(x => !x.IsActiveOccurrence || x.Status == MonitoringAlertStatus.Resolved || x.Status == MonitoringAlertStatus.Dismissed)
                .OrderByDescending(x => x.OccurrenceNumber)
                .ThenByDescending(x => x.LastObservedAtUtc)
                .FirstOrDefault();

            if (openAlert != null && openAlert.EvidenceKey == obs.LegacyEvidenceKey)
                consumedLegacyAlertIds.Add(openAlert.Id);
            else if (openAlert == null && latestClosed != null && latestClosed.EvidenceKey == obs.LegacyEvidenceKey)
                consumedLegacyAlertIds.Add(latestClosed.Id);

            if (!breach)
            {
                if (openAlert != null)
                {
                    var fromSt = openAlert.Status.ToString();
                    openAlert.Status = MonitoringAlertStatus.Resolved;
                    openAlert.IsActiveOccurrence = false;
                    openAlert.ResolvedAtUtc = now;
                    openAlert.ResolvedBy = evaluatedByUserId;
                    openAlert.ResolutionNotes = "Threshold no longer breached.";
                    db.MonitoringAlertTransitions.Add(new MonitoringAlertTransition
                    {
                        AlertId = openAlert.Id,
                        RuleId = rule.Id,
                        ClientId = rule.ClientId,
                        FacilityId = rule.FacilityId,
                        OccurrenceNumber = openAlert.OccurrenceNumber,
                        FromStatus = fromSt,
                        ToStatus = MonitoringAlertStatus.Resolved.ToString(),
                        Action = "AutoResolved",
                        RuleVersionSnapshot = openAlert.RuleVersionSnapshot,
                        ThresholdSnapshot = openAlert.ThresholdSnapshot,
                        ObservedValueSnapshot = obs.Value,
                        ActorUserId = evaluatedByUserId,
                        OccurredAtUtc = now,
                        Notes = "Threshold no longer breached."
                    });
                    autoResolved++;
                }
                continue;
            }

            breaches++;
            var explanation = $"{rule.Metric}: {obs.Value} {rule.Comparison} {rule.Threshold} {unit}{(string.IsNullOrWhiteSpace(obs.DetailSuffix) ? "" : " " + obs.DetailSuffix)}. Advisory evidence only.";

            if (openAlert != null)
            {
                if (openAlert.RuleVersionSnapshot == ruleVersion)
                {
                    // Same rule version still active -> deduplicate cleanly while preserving consistent vN snapshot!
                    openAlert.LastObservedAtUtc = now;
                    openAlert.ObservedValue = obs.Value;
                    openAlert.Explanation = explanation;
                    openAlert.EvidenceTimestampUtc = obs.EvidenceTimestampUtc;
                    openAlert.EvidenceAvailabilityStatus = obs.EvidenceAvailabilityStatus;
                    openAlert.OccurrenceCount = Math.Max(1, openAlert.OccurrenceCount) + 1;
                    updated++;
                    deduplicated++;
                }
                else
                {
                    // P756-F03: Rule was edited to a new version (e.g. v1 -> v2) while alert was active!
                    // NEVER mix old v1 threshold snapshot with v2 severity/explanation: close v1 as superseded
                    // (preserving v1 audit history) and create a clean v2 occurrence!
                    var fromSt = openAlert.Status.ToString();
                    openAlert.Status = MonitoringAlertStatus.Resolved;
                    openAlert.IsActiveOccurrence = false;
                    openAlert.ResolvedAtUtc = now;
                    openAlert.ResolvedBy = evaluatedByUserId;
                    openAlert.ResolutionNotes = $"Superseded by rule version v{ruleVersion}.";
                    db.MonitoringAlertTransitions.Add(new MonitoringAlertTransition
                    {
                        AlertId = openAlert.Id,
                        RuleId = rule.Id,
                        ClientId = rule.ClientId,
                        FacilityId = rule.FacilityId,
                        OccurrenceNumber = openAlert.OccurrenceNumber,
                        FromStatus = fromSt,
                        ToStatus = MonitoringAlertStatus.Resolved.ToString(),
                        Action = "RuleVersionSuperseded",
                        RuleVersionSnapshot = openAlert.RuleVersionSnapshot,
                        ThresholdSnapshot = openAlert.ThresholdSnapshot,
                        ObservedValueSnapshot = obs.Value,
                        ActorUserId = evaluatedByUserId,
                        OccurredAtUtc = now,
                        Notes = $"Superseded by rule version v{ruleVersion}."
                    });

                    var nextOcc = keyAlerts.Max(x => x.OccurrenceNumber) + 1;
                    var nextAlert = CreateImmutableAlertOccurrence(rule, ruleVersion, category, unit, spec.ObservationScope, obs, explanation, now, nextOcc);
                    db.MonitoringAlerts.Add(nextAlert);
                    allRuleAlerts.Add(nextAlert);
                    db.MonitoringAlertTransitions.Add(new MonitoringAlertTransition
                    {
                        AlertId = nextAlert.Id,
                        RuleId = rule.Id,
                        ClientId = rule.ClientId,
                        FacilityId = rule.FacilityId,
                        OccurrenceNumber = nextOcc,
                        FromStatus = null,
                        ToStatus = MonitoringAlertStatus.Active.ToString(),
                        Action = "Created",
                        RuleVersionSnapshot = ruleVersion,
                        ThresholdSnapshot = rule.Threshold,
                        ObservedValueSnapshot = obs.Value,
                        ActorUserId = evaluatedByUserId,
                        OccurredAtUtc = now,
                        Notes = $"New occurrence under rule version v{ruleVersion} (superseding v{openAlert.RuleVersionSnapshot})."
                    });
                    created++;
                }
            }
            else if (latestClosed != null)
            {
                // P756-F03: Condition recurred after prior Resolved/Dismissed occurrence!
                // Check cooldown without mutating or deleting the historical occurrence!
                var closedAt = latestClosed.DismissedAtUtc ?? latestClosed.ResolvedAtUtc;
                if (rule.CooldownMinutes > 0 && closedAt.HasValue && (now - closedAt.Value).TotalMinutes < rule.CooldownMinutes)
                {
                    deduplicated++;
                    continue;
                }

                // Create a BRAND-NEW immutable occurrence (preserving historical v1 occurrence & lifecycle untouched!)
                var nextOcc = keyAlerts.Max(x => x.OccurrenceNumber) + 1;
                var newOccurrence = CreateImmutableAlertOccurrence(rule, ruleVersion, category, unit, spec.ObservationScope, obs, explanation, now, nextOcc);
                db.MonitoringAlerts.Add(newOccurrence);
                allRuleAlerts.Add(newOccurrence);
                db.MonitoringAlertTransitions.Add(new MonitoringAlertTransition
                {
                    AlertId = newOccurrence.Id,
                    RuleId = rule.Id,
                    ClientId = rule.ClientId,
                    FacilityId = rule.FacilityId,
                    OccurrenceNumber = nextOcc,
                    FromStatus = null,
                    ToStatus = MonitoringAlertStatus.Active.ToString(),
                    Action = "Created",
                    RuleVersionSnapshot = ruleVersion,
                    ThresholdSnapshot = rule.Threshold,
                    ObservedValueSnapshot = obs.Value,
                    ActorUserId = evaluatedByUserId,
                    OccurredAtUtc = now,
                    Notes = $"Recurrence occurrence #{nextOcc} under rule v{ruleVersion} (prior occurrence #{latestClosed.OccurrenceNumber} preserved)."
                });
                reopened++;
            }
            else
            {
                // Initial occurrence (#1)
                var alert = CreateImmutableAlertOccurrence(rule, ruleVersion, category, unit, spec.ObservationScope, obs, explanation, now, 1);
                db.MonitoringAlerts.Add(alert);
                allRuleAlerts.Add(alert);
                db.MonitoringAlertTransitions.Add(new MonitoringAlertTransition
                {
                    AlertId = alert.Id,
                    RuleId = rule.Id,
                    ClientId = rule.ClientId,
                    FacilityId = rule.FacilityId,
                    OccurrenceNumber = 1,
                    FromStatus = null,
                    ToStatus = MonitoringAlertStatus.Active.ToString(),
                    Action = "Created",
                    RuleVersionSnapshot = ruleVersion,
                    ThresholdSnapshot = rule.Threshold,
                    ObservedValueSnapshot = obs.Value,
                    ActorUserId = evaluatedByUserId,
                    OccurredAtUtc = now,
                    Notes = $"Initial alert occurrence under rule v{ruleVersion}."
                });
                created++;
            }
        }

        // P756-F05-R01: Protected pre-publication boundary revalidation with PostgreSQL publication fence!
        // Shared advisory locks + FOR SHARE row locks eliminate any TOCTOU window between revalidation and COMMIT.
        if (BeforePublishHook != null)
        {
            await BeforePublishHook(rule.Id);
        }

        var (publishScopeValid, publishScopeError) = await ValidateActiveBusinessScopeAsync(
            rule.ClientId, rule.FacilityId, DateTime.UtcNow, ct, acquirePublicationFence: true);
        if (!publishScopeValid)
        {
            // Abort all pending alert and transition mutations so ZERO unauthorized alerts are published!
            if (db is Warehouse3PL.Infrastructure.Persistence.ApplicationDbContext ctx)
            {
                foreach (var entry in ctx.ChangeTracker.Entries().ToList())
                {
                    if (entry.Entity is MonitoringAlert or MonitoringAlertTransition)
                    {
                        if (entry.State == EntityState.Added)
                            entry.State = EntityState.Detached;
                        else if (entry.State is EntityState.Modified or EntityState.Deleted)
                            entry.State = EntityState.Unchanged;
                    }
                }
            }

            var abortedRun = new MonitoringEvaluationRun
            {
                ClientId = rule.ClientId,
                FacilityId = rule.FacilityId,
                RuleId = rule.Id,
                RuleNameSnapshot = rule.Name,
                RuleVersionSnapshot = ruleVersion,
                MetricSnapshot = rule.Metric.ToString(),
                CategorySnapshot = category,
                TriggerSource = triggerSource,
                StartedAtUtc = startedAt,
                CompletedAtUtc = DateTime.UtcNow,
                Outcome = "Failed",
                ErrorMessage = publishScopeError,
                EvidenceBasis = $"Evaluation publication aborted: {publishScopeError}",
                EvaluatedByUserId = evaluatedByUserId
            };
            rule.LastEvaluatedAtUtc = abortedRun.CompletedAtUtc;
            rule.LastEvaluationStatus = "Failed";
            rule.LastEvaluationError = publishScopeError;
            db.MonitoringEvaluationRuns.Add(abortedRun);
            await db.SaveChangesAsync(ct);

            if (triggerSource == "Manual")
                throw new ForbiddenException(publishScopeError!);

            return new MonitoringEvaluationResult(0, 0, 0, 0, abortedRun.EvidenceBasis)
            {
                EvaluationRunId = abortedRun.Id,
                Outcome = "Failed",
                StartedAtUtc = startedAt,
                CompletedAtUtc = abortedRun.CompletedAtUtc,
                RuleVersion = ruleVersion
            };
        }

        var completedAt = DateTime.UtcNow;

        // P756-F04 & P756-F04-R01: Truthful completeness & staleness outcome —
        // NEVER report EvaluatedNoAlerts when insufficientEvidenceCount > 0 or staleObservations > 0!
        var outcome = freshObservations.Count == 0
            ? (staleObservations.Count > 0 ? "StaleEvidenceOnly" : "InsufficientEvidence")
            : breaches > 0
                ? (insufficientEvidenceCount > 0 ? "PartiallyEvaluatedAlertsActive" : "EvaluatedAlertsActive")
                : (insufficientEvidenceCount > 0 ? "PartiallyEvaluatedNoAlerts" : "EvaluatedNoAlerts");

        const string evidenceBasis =
            "Current scoped authoritative source observations; stale analytical projections, missing sources, unknown SLA, unscheduled workforce, incomplete profitability, or unapproved FX never create, reopen, or auto-resolve alerts.";

        var evalRun = new MonitoringEvaluationRun
        {
            ClientId = rule.ClientId,
            FacilityId = rule.FacilityId,
            RuleId = rule.Id,
            RuleNameSnapshot = rule.Name,
            RuleVersionSnapshot = ruleVersion,
            MetricSnapshot = rule.Metric.ToString(),
            CategorySnapshot = category,
            TriggerSource = triggerSource,
            StartedAtUtc = startedAt,
            CompletedAtUtc = completedAt,
            Outcome = outcome,
            ObservationsCount = freshObservations.Count,
            BreachesCount = breaches,
            AlertsCreatedCount = created,
            AlertsUpdatedCount = updated,
            AlertsReopenedCount = reopened,
            AlertsAutoResolvedCount = autoResolved,
            DeduplicatedCount = deduplicated,
            InsufficientEvidenceCount = insufficientEvidenceCount,
            EvidenceBasis = evidenceBasis,
            EvaluatedByUserId = evaluatedByUserId
        };

        rule.LastEvaluatedAtUtc = completedAt;
        if (outcome is "EvaluatedNoAlerts" or "EvaluatedAlertsActive")
        {
            rule.LastSuccessfulEvaluationAtUtc = completedAt;
            rule.LastEvaluationStatus = "Succeeded";
        }
        else if (outcome is "PartiallyEvaluatedNoAlerts" or "PartiallyEvaluatedAlertsActive")
        {
            rule.LastSuccessfulEvaluationAtUtc = completedAt;
            rule.LastEvaluationStatus = "PartiallyEvaluated";
        }
        else if (outcome == "StaleEvidenceOnly")
        {
            // P756-F04-R01: Stale-only evaluation MUST NOT advance LastSuccessfulEvaluationAtUtc!
            rule.LastEvaluationStatus = "StaleEvidenceOnly";
        }
        else
        {
            rule.LastEvaluationStatus = "InsufficientEvidence";
        }
        rule.LastEvaluationError = null;
        db.MonitoringEvaluationRuns.Add(evalRun);

        await db.SaveChangesAsync(ct);

        return new MonitoringEvaluationResult(freshObservations.Count, breaches, created, reopened, evidenceBasis)
        {
            EvaluationRunId = evalRun.Id,
            Updated = updated,
            AutoResolved = autoResolved,
            Deduplicated = deduplicated,
            InsufficientEvidence = insufficientEvidenceCount,
            Outcome = outcome,
            StartedAtUtc = startedAt,
            CompletedAtUtc = completedAt,
            RuleVersion = ruleVersion
        };
    }

    private static MonitoringAlert CreateImmutableAlertOccurrence(
        MonitoringRule rule,
        int ruleVersion,
        string category,
        string unit,
        string observationScope,
        Observation obs,
        string explanation,
        DateTime now,
        int occurrenceNumber) => new()
        {
            RuleId = rule.Id,
            ClientId = rule.ClientId,
            FacilityId = rule.FacilityId,
            EvidenceKey = obs.Key,
            Status = MonitoringAlertStatus.Active,
            Severity = rule.Severity,
            FirstObservedAtUtc = now,
            LastObservedAtUtc = now,
            ObservedValue = obs.Value,
            Explanation = explanation,
            RuleVersionSnapshot = ruleVersion,
            RuleNameSnapshot = rule.Name,
            MetricSnapshot = rule.Metric.ToString(),
            CategorySnapshot = category,
            ComparisonSnapshot = rule.Comparison.ToString(),
            ThresholdSnapshot = rule.Threshold,
            ThresholdUnitSnapshot = unit,
            CurrencyCodeSnapshot = obs.CurrencyCode ?? rule.ThresholdCurrencyCode,
            FxProvenanceSnapshot = obs.FxProvenance,
            EvidenceTimestampUtc = obs.EvidenceTimestampUtc,
            EvidenceAvailabilityStatus = obs.EvidenceAvailabilityStatus,
            OccurrenceCount = 1,
            OccurrenceNumber = occurrenceNumber,
            IsActiveOccurrence = true,
            ObservationScope = observationScope
        };

    public async Task<MonitoringAlertPage> GetAlertsAsync(
        Guid? clientId,
        Guid? facilityId,
        int page,
        int size,
        CancellationToken ct = default,
        MonitoringAlertStatus? status = null,
        MonitoringSeverity? severity = null,
        string? category = null,
        Guid? ruleId = null,
        MonitoringMetric? metric = null)
    {
        if (page < 1 || page > 1_000_000 || size < 1 || size > 200)
            throw new ValidationException("page", "Page must be 1..1,000,000 and size 1..200.");

        var caller = await authorization.VerifyCallerAsync(ct);
        var scope = await authorization.ResolveAsync(clientId, facilityId, ct);
        var allowedMetrics = GetAllowedMetrics(caller);

        if (metric.HasValue && !allowedMetrics.Contains(metric.Value))
            throw new ForbiddenException($"Access to {metric.Value} alerts requires domain authorization.");

        var authorizedRuleIds = scope.Apply(db.MonitoringRules.IgnoreQueryFilters().AsNoTracking())
            .Where(r => allowedMetrics.Contains(r.Metric))
            .Select(r => r.Id);

        var q = scope.Apply(db.MonitoringAlerts.AsNoTracking())
            .Where(a => authorizedRuleIds.Contains(a.RuleId));

        if (status.HasValue) q = q.Where(a => a.Status == status.Value);
        if (severity.HasValue) q = q.Where(a => a.Severity == severity.Value);
        if (ruleId.HasValue) q = q.Where(a => a.RuleId == ruleId.Value);
        if (!string.IsNullOrWhiteSpace(category))
        {
            var cat = category.Trim();
            q = q.Where(a => a.CategorySnapshot == cat);
        }
        if (metric.HasValue)
        {
            var metricRuleIds = scope.Apply(db.MonitoringRules.IgnoreQueryFilters().AsNoTracking())
                .Where(r => r.Metric == metric.Value)
                .Select(r => r.Id);
            q = q.Where(a => metricRuleIds.Contains(a.RuleId));
        }

        var total = await q.CountAsync(ct);
        var items = await q
            .OrderBy(x => x.Status)
            .ThenByDescending(x => x.Severity)
            .ThenByDescending(x => x.LastObservedAtUtc)
            .ThenBy(x => x.Id)
            .Skip((page - 1) * size)
            .Take(size)
            .ToListAsync(ct);

        return new MonitoringAlertPage(items, total, page, size);
    }

    public async Task<MonitoringAlertDetailDto> GetAlertDetailAsync(Guid id, CancellationToken ct = default)
    {
        var caller = await authorization.VerifyCallerAsync(ct);
        var alert = await authorization.RequireMonitoringAlertAsync(id, ct, isMutation: false);
        var rule = await db.MonitoringRules.IgnoreQueryFilters().AsNoTracking()
            .FirstOrDefaultAsync(r => r.Id == alert.RuleId, ct)
            ?? throw new EntityNotFoundException(nameof(MonitoringRule), alert.RuleId);

        EnsureMetricDomainAccess(caller, rule.Metric);

        var facility = await db.Facilities.IgnoreQueryFilters().AsNoTracking()
            .FirstOrDefaultAsync(f => f.Id == alert.FacilityId, ct);
        var client = await db.Clients.IgnoreQueryFilters().AsNoTracking()
            .FirstOrDefaultAsync(c => c.Id == alert.ClientId, ct);

        var transitions = await db.MonitoringAlertTransitions.IgnoreQueryFilters().AsNoTracking()
            .Where(t => t.AlertId == alert.Id)
            .OrderBy(t => t.OccurredAtUtc)
            .ThenBy(t => t.Id)
            .ToListAsync(ct);

        var totalOccurrences = await db.MonitoringAlerts.IgnoreQueryFilters().AsNoTracking()
            .CountAsync(a => a.RuleId == alert.RuleId && a.EvidenceKey == alert.EvidenceKey, ct);

        var isStale = alert.IsActiveOccurrence &&
                      rule.LastEvaluatedAtUtc.HasValue &&
                      rule.LastEvaluatedAtUtc.Value > alert.LastObservedAtUtc.AddSeconds(1);
        var staleReason = isStale
            ? $"Rule was last evaluated at {rule.LastEvaluatedAtUtc:O} without a newer matching observation (source evidence may be missing or stale; alert is preserved)."
            : "Alert reflects its evaluation-time observation.";

        return new MonitoringAlertDetailDto(
            alert,
            facility?.FacilityCode,
            facility?.Name,
            facility?.Timezone,
            facility?.CountryCode,
            client?.CompanyName,
            rule.RuleVersion,
            rule.Threshold,
            rule.Enabled,
            isStale,
            staleReason,
            NotificationDispatchedExternally: false)
        {
            Transitions = transitions,
            TotalOccurrencesForEvidence = Math.Max(1, totalOccurrences)
        };
    }

    public async Task<MonitoringAlert> TransitionAsync(Guid id, bool resolve, string notes, CancellationToken ct = default)
    {
        notes ??= "";
        if (notes.Length > 1000 || (resolve && string.IsNullOrWhiteSpace(notes)))
            throw new ValidationException("notes", "Resolution requires notes up to 1000 characters.");

        var caller = await authorization.VerifyCallerAsync(ct);
        var alert = await authorization.RequireMonitoringAlertAsync(id, ct, isMutation: true);
        var rule = await Rule(alert.RuleId, ct);
        EnsureMetricDomainAccess(caller, rule.Metric);

        return await WithRuleLock(rule, async () =>
        {
            if (db is Warehouse3PL.Infrastructure.Persistence.ApplicationDbContext context && context.Database.IsRelational())
            {
                if (context.Entry(alert).State == EntityState.Detached) context.Attach(alert);
                await context.Entry(alert).ReloadAsync(ct);
            }

            var now = DateTime.UtcNow;
            var fromSt = alert.Status.ToString();

            if (resolve)
            {
                if (alert.Status == MonitoringAlertStatus.Resolved || alert.Status == MonitoringAlertStatus.Dismissed)
                    throw new ValidationException("status", $"Alerts in status '{alert.Status}' cannot be resolved again.");

                alert.Status = MonitoringAlertStatus.Resolved;
                alert.IsActiveOccurrence = false;
                alert.ResolvedAtUtc = now;
                alert.ResolvedBy = user.UserId;
                alert.ResolutionNotes = notes.Trim();

                db.MonitoringAlertTransitions.Add(new MonitoringAlertTransition
                {
                    AlertId = alert.Id,
                    RuleId = rule.Id,
                    ClientId = alert.ClientId,
                    FacilityId = alert.FacilityId,
                    OccurrenceNumber = alert.OccurrenceNumber,
                    FromStatus = fromSt,
                    ToStatus = MonitoringAlertStatus.Resolved.ToString(),
                    Action = "Resolved",
                    RuleVersionSnapshot = alert.RuleVersionSnapshot,
                    ThresholdSnapshot = alert.ThresholdSnapshot,
                    ObservedValueSnapshot = alert.ObservedValue,
                    ActorUserId = user.UserId,
                    OccurredAtUtc = now,
                    Notes = alert.ResolutionNotes
                });
            }
            else
            {
                if (alert.Status == MonitoringAlertStatus.Resolved || alert.Status == MonitoringAlertStatus.Dismissed)
                    throw new ValidationException("status", $"{alert.Status} alerts cannot be acknowledged; reopen or a fresh breach creates an active occurrence.");

                var wasActive = alert.Status == MonitoringAlertStatus.Active;
                alert.Status = MonitoringAlertStatus.Acknowledged;
                if (alert.AcknowledgedAtUtc == null)
                {
                    alert.AcknowledgedBy = user.UserId;
                    alert.AcknowledgedAtUtc = now;
                }
                if (!string.IsNullOrWhiteSpace(notes))
                    alert.AcknowledgeNotes = notes.Trim();

                if (wasActive)
                {
                    db.MonitoringAlertTransitions.Add(new MonitoringAlertTransition
                    {
                        AlertId = alert.Id,
                        RuleId = rule.Id,
                        ClientId = alert.ClientId,
                        FacilityId = alert.FacilityId,
                        OccurrenceNumber = alert.OccurrenceNumber,
                        FromStatus = fromSt,
                        ToStatus = MonitoringAlertStatus.Acknowledged.ToString(),
                        Action = "Acknowledged",
                        RuleVersionSnapshot = alert.RuleVersionSnapshot,
                        ThresholdSnapshot = alert.ThresholdSnapshot,
                        ObservedValueSnapshot = alert.ObservedValue,
                        ActorUserId = user.UserId,
                        OccurredAtUtc = now,
                        Notes = string.IsNullOrWhiteSpace(notes) ? "Acknowledged by operator." : notes.Trim()
                    });
                }
            }

            await db.SaveChangesAsync(ct);
            return alert;
        }, ct);
    }

    public async Task<MonitoringAlert> ReopenAlertAsync(Guid id, string reason, CancellationToken ct = default)
    {
        reason ??= "";
        if (string.IsNullOrWhiteSpace(reason) || reason.Length > 1000)
            throw new ValidationException("reason", "Reopening an alert requires a reason up to 1000 characters.");

        var caller = await authorization.VerifyCallerAsync(ct);
        var alert = await authorization.RequireMonitoringAlertAsync(id, ct, isMutation: true);
        var rule = await Rule(alert.RuleId, ct);
        EnsureMetricDomainAccess(caller, rule.Metric);

        return await WithRuleLock(rule, async () =>
        {
            if (db is Warehouse3PL.Infrastructure.Persistence.ApplicationDbContext context && context.Database.IsRelational())
            {
                if (context.Entry(alert).State == EntityState.Detached) context.Attach(alert);
                await context.Entry(alert).ReloadAsync(ct);
            }

            if (alert.Status != MonitoringAlertStatus.Resolved && alert.Status != MonitoringAlertStatus.Dismissed)
                throw new ValidationException("status", $"Only Resolved or Dismissed alerts can be reopened (current status: {alert.Status}).");

            var activeRuleAlerts = await db.MonitoringAlerts.IgnoreQueryFilters().AsNoTracking()
                .Where(a => a.RuleId == alert.RuleId && a.IsActiveOccurrence && a.Id != alert.Id)
                .Select(a => a.EvidenceKey)
                .ToListAsync(ct);
            if (activeRuleAlerts.Any(k => k == alert.EvidenceKey || AreEquivalentFreightPackageKeys(k, alert.EvidenceKey)))
                throw new ValidationException("status", "Cannot reopen this historical occurrence because a newer active occurrence already exists for this condition.");

            var now = DateTime.UtcNow;
            var fromSt = alert.Status.ToString();

            // P756-F03: Record append-only Reopened transition WITHOUT erasing prior ack/resolve/dismiss fields!
            alert.Status = MonitoringAlertStatus.Active;
            alert.IsActiveOccurrence = true;
            alert.OccurrenceCount = Math.Max(1, alert.OccurrenceCount) + 1;

            db.MonitoringAlertTransitions.Add(new MonitoringAlertTransition
            {
                AlertId = alert.Id,
                RuleId = rule.Id,
                ClientId = alert.ClientId,
                FacilityId = alert.FacilityId,
                OccurrenceNumber = alert.OccurrenceNumber,
                FromStatus = fromSt,
                ToStatus = MonitoringAlertStatus.Active.ToString(),
                Action = "Reopened",
                RuleVersionSnapshot = alert.RuleVersionSnapshot,
                ThresholdSnapshot = alert.ThresholdSnapshot,
                ObservedValueSnapshot = alert.ObservedValue,
                ActorUserId = user.UserId,
                OccurredAtUtc = now,
                Notes = reason.Trim()
            });

            await db.SaveChangesAsync(ct);
            return alert;
        }, ct);
    }

    public async Task<MonitoringAlert> DismissAlertAsync(Guid id, string reason, CancellationToken ct = default)
    {
        reason ??= "";
        if (string.IsNullOrWhiteSpace(reason) || reason.Length > 1000)
            throw new ValidationException("reason", "Dismissing an alert requires a reason up to 1000 characters.");

        var caller = await authorization.VerifyCallerAsync(ct);
        var alert = await authorization.RequireMonitoringAlertAsync(id, ct, isMutation: true);
        var rule = await Rule(alert.RuleId, ct);
        EnsureMetricDomainAccess(caller, rule.Metric);

        return await WithRuleLock(rule, async () =>
        {
            if (db is Warehouse3PL.Infrastructure.Persistence.ApplicationDbContext context && context.Database.IsRelational())
            {
                if (context.Entry(alert).State == EntityState.Detached) context.Attach(alert);
                await context.Entry(alert).ReloadAsync(ct);
            }

            if (alert.Status != MonitoringAlertStatus.Active && alert.Status != MonitoringAlertStatus.Acknowledged)
                throw new ValidationException("status", $"Only Active or Acknowledged alerts can be dismissed (current status: {alert.Status}).");

            var now = DateTime.UtcNow;
            var fromSt = alert.Status.ToString();
            alert.Status = MonitoringAlertStatus.Dismissed;
            alert.IsActiveOccurrence = false;
            alert.DismissedBy = user.UserId;
            alert.DismissedAtUtc = now;
            alert.DismissReason = reason.Trim();

            db.MonitoringAlertTransitions.Add(new MonitoringAlertTransition
            {
                AlertId = alert.Id,
                RuleId = rule.Id,
                ClientId = alert.ClientId,
                FacilityId = alert.FacilityId,
                OccurrenceNumber = alert.OccurrenceNumber,
                FromStatus = fromSt,
                ToStatus = MonitoringAlertStatus.Dismissed.ToString(),
                Action = "Dismissed",
                RuleVersionSnapshot = alert.RuleVersionSnapshot,
                ThresholdSnapshot = alert.ThresholdSnapshot,
                ObservedValueSnapshot = alert.ObservedValue,
                ActorUserId = user.UserId,
                OccurredAtUtc = now,
                Notes = alert.DismissReason
            });

            await db.SaveChangesAsync(ct);
            return alert;
        }, ct);
    }

    public async Task<MonitoringOverviewDto> GetOverviewAsync(Guid? clientId, Guid? facilityId, int windowDays = 30, CancellationToken ct = default)
    {
        windowDays = Math.Clamp(windowDays, 1, 366);
        var caller = await authorization.VerifyCallerAsync(ct);
        var scope = await authorization.ResolveAsync(clientId, facilityId, ct);
        var allowedMetrics = GetAllowedMetrics(caller);
        var now = DateTime.UtcNow;
        var windowStart = now.Date.AddDays(-(windowDays - 1));
        var last24h = now.AddHours(-24);
        var freshnessMins = FreshnessThresholdMinutes;

        var rules = await scope.Apply(db.MonitoringRules.AsNoTracking())
            .Where(r => allowedMetrics.Contains(r.Metric))
            .ToListAsync(ct);
        var ruleIds = rules.Select(r => r.Id).ToHashSet();

        var alerts = ruleIds.Count == 0
            ? []
            : await scope.Apply(db.MonitoringAlerts.AsNoTracking())
                .Where(a => ruleIds.Contains(a.RuleId))
                .ToListAsync(ct);

        var runs = ruleIds.Count == 0
            ? []
            : await scope.Apply(db.MonitoringEvaluationRuns.AsNoTracking())
                .Where(r => ruleIds.Contains(r.RuleId) && r.StartedAtUtc >= windowStart)
                .ToListAsync(ct);

        var activeCount = alerts.Count(a => a.Status == MonitoringAlertStatus.Active);
        var ackCount = alerts.Count(a => a.Status == MonitoringAlertStatus.Acknowledged);
        var resolvedCount = alerts.Count(a => a.Status == MonitoringAlertStatus.Resolved);
        var dismissedCount = alerts.Count(a => a.Status == MonitoringAlertStatus.Dismissed);
        var openAlerts = alerts.Where(a => a.Status == MonitoringAlertStatus.Active || a.Status == MonitoringAlertStatus.Acknowledged).ToList();

        // P756-F04: Truthful per-rule applicability & freshness (one fresh rule NEVER masks a stale/unevaluated/failed rule!)
        var enabledRules = rules.Where(r => r.Enabled).ToList();
        var applicableRules = enabledRules
            .Where(r => (!r.EffectiveFromUtc.HasValue || now >= r.EffectiveFromUtc.Value) &&
                        (!r.EffectiveToUtc.HasValue || now <= r.EffectiveToUtc.Value))
            .ToList();
        var outOfWindowRuleCount = enabledRules.Count - applicableRules.Count;

        var unevaluatedRuleCount = applicableRules.Count(r => !r.LastEvaluatedAtUtc.HasValue || r.LastEvaluationStatus == "NotEvaluated");
        var failedRuleCount = applicableRules.Count(r => r.LastEvaluationStatus == "Failed");
        var insufficientRuleCount = applicableRules.Count(r => r.LastEvaluationStatus == "InsufficientEvidence");
        var staleOnlyRuleCount = applicableRules.Count(r => r.LastEvaluationStatus == "StaleEvidenceOnly");
        var partiallyEvaluatedRuleCount = applicableRules.Count(r => r.LastEvaluationStatus == "PartiallyEvaluated");
        var staleRuleCount = applicableRules.Count(r =>
            r.LastEvaluationStatus == "StaleEvidenceOnly" ||
            (r.LastSuccessfulEvaluationAtUtc.HasValue &&
             (now - r.LastSuccessfulEvaluationAtUtc.Value).TotalMinutes > freshnessMins));

        var lastSuccess = applicableRules
            .Where(r => r.LastSuccessfulEvaluationAtUtc.HasValue)
            .Select(r => r.LastSuccessfulEvaluationAtUtc)
            .Max();
        var failedOrIncomplete = failedRuleCount + insufficientRuleCount + partiallyEvaluatedRuleCount + staleOnlyRuleCount;
        var isStale = applicableRules.Count > 0 && (staleRuleCount > 0 || unevaluatedRuleCount > 0);

        string? staleReason = null;
        if (unevaluatedRuleCount > 0)
            staleReason = $"{unevaluatedRuleCount} of {applicableRules.Count} applicable rules have not yet been evaluated.";
        else if (staleOnlyRuleCount > 0)
            staleReason = $"{staleOnlyRuleCount} of {applicableRules.Count} applicable rules observed only stale analytical projections.";
        else if (staleRuleCount > 0)
            staleReason = $"{staleRuleCount} of {applicableRules.Count} applicable rules have not succeeded within {freshnessMins} minutes.";

        var evalState = applicableRules.Count == 0
            ? "NoApplicableRules"
            : unevaluatedRuleCount == applicableRules.Count
                ? "NotEvaluated"
                : failedRuleCount == applicableRules.Count
                    ? "EvaluationFailed"
                    : failedRuleCount > 0
                        ? "PartialEvaluationFailure"
                        : insufficientRuleCount == applicableRules.Count
                            ? "InsufficientEvidence"
                            : (unevaluatedRuleCount > 0 || partiallyEvaluatedRuleCount > 0 || insufficientRuleCount > 0)
                                ? "PartiallyEvaluated"
                                : staleRuleCount > 0
                                    ? "StaleEvaluation"
                                    : (activeCount > 0 || ackCount > 0)
                                        ? "EvaluatedAlertsActive"
                                        : "EvaluatedNoAlerts";

        var facIds = alerts.Select(a => a.FacilityId).Concat(rules.Select(r => r.FacilityId)).Distinct().ToList();
        if (scope.FacilityId.HasValue && !facIds.Contains(scope.FacilityId.Value)) facIds.Add(scope.FacilityId.Value);
        var facilities = await db.Facilities.IgnoreQueryFilters().AsNoTracking()
            .Where(f => facIds.Contains(f.Id))
            .ToDictionaryAsync(f => f.Id, ct);

        var cliIds = alerts.Select(a => a.ClientId).Concat(rules.Select(r => r.ClientId)).Distinct().ToList();
        var clients = await db.Clients.IgnoreQueryFilters().AsNoTracking()
            .Where(c => cliIds.Contains(c.Id))
            .ToDictionaryAsync(c => c.Id, ct);

        facilities.TryGetValue(scope.FacilityId ?? Guid.Empty, out var activeFac);
        string? localDate = null;
        if (activeFac != null && !string.IsNullOrWhiteSpace(activeFac.Timezone) && TryResolveTimeZone(activeFac.Timezone, out var tz))
        {
            localDate = TimeZoneInfo.ConvertTimeFromUtc(now, tz).ToString("yyyy-MM-dd");
        }

        var categoryBreakdown = alerts
            .GroupBy(a => string.IsNullOrWhiteSpace(a.CategorySnapshot) ? "Operational" : a.CategorySnapshot)
            .OrderByDescending(g => g.Count(x => x.Status == MonitoringAlertStatus.Active))
            .ThenBy(g => g.Key, StringComparer.Ordinal)
            .Select(g => new MonitoringCategoryBreakdownDto(
                g.Key,
                g.Count(x => x.Status == MonitoringAlertStatus.Active),
                g.Count(x => x.Status == MonitoringAlertStatus.Acknowledged),
                g.Count()))
            .ToList();

        var facilityBreakdown = alerts
            .GroupBy(a => a.FacilityId)
            .Select(g =>
            {
                facilities.TryGetValue(g.Key, out var f);
                return new MonitoringFacilityBreakdownDto(
                    g.Key,
                    f?.FacilityCode ?? g.Key.ToString()[..8],
                    f?.Name ?? "Facility",
                    g.Count(x => x.Status == MonitoringAlertStatus.Active || x.Status == MonitoringAlertStatus.Acknowledged),
                    g.Count(x => (x.Status == MonitoringAlertStatus.Active || x.Status == MonitoringAlertStatus.Acknowledged) && x.Severity == MonitoringSeverity.Critical));
            })
            .OrderByDescending(x => x.ActiveCount)
            .ToList();

        var clientBreakdown = alerts
            .GroupBy(a => a.ClientId)
            .Select(g =>
            {
                clients.TryGetValue(g.Key, out var c);
                return new MonitoringClientBreakdownDto(
                    g.Key,
                    c?.CompanyName ?? g.Key.ToString()[..8],
                    g.Count(x => x.Status == MonitoringAlertStatus.Active || x.Status == MonitoringAlertStatus.Acknowledged),
                    g.Count(x => (x.Status == MonitoringAlertStatus.Active || x.Status == MonitoringAlertStatus.Acknowledged) && x.Severity == MonitoringSeverity.Critical));
            })
            .OrderByDescending(x => x.ActiveCount)
            .ToList();

        var trend = Enumerable.Range(0, Math.Min(windowDays, 30))
            .Select(offset => now.Date.AddDays(-(Math.Min(windowDays, 30) - 1 - offset)))
            .Select(day => new MonitoringTrendPointDto(
                day,
                alerts.Count(a => a.FirstObservedAtUtc.Date == day),
                alerts.Count(a => a.ResolvedAtUtc.HasValue && a.ResolvedAtUtc.Value.Date == day),
                runs.Count(r => r.StartedAtUtc.Date == day)))
            .ToList();

        var workerEnabled = configuration?.GetValue<bool>("Monitoring:Enabled") ?? false;

        return new MonitoringOverviewDto(
            scope.FacilityId,
            activeFac?.FacilityCode,
            activeFac?.Name,
            activeFac?.Timezone,
            activeFac?.CountryCode,
            localDate,
            scope.ClientId,
            now,
            evalState,
            activeCount,
            ackCount,
            resolvedCount,
            dismissedCount,
            alerts.Count,
            alerts.Count(a => a.FirstObservedAtUtc >= last24h),
            alerts.Count(a => a.AcknowledgedAtUtc.HasValue && a.AcknowledgedAtUtc.Value >= last24h),
            alerts.Count(a => a.ResolvedAtUtc.HasValue && a.ResolvedAtUtc.Value >= last24h),
            openAlerts.Count(a => a.Severity == MonitoringSeverity.Critical),
            openAlerts.Count(a => a.Severity == MonitoringSeverity.High),
            openAlerts.Count(a => a.Severity == MonitoringSeverity.Medium),
            openAlerts.Count(a => a.Severity == MonitoringSeverity.Low),
            rules.Count,
            enabledRules.Count,
            rules.Count - enabledRules.Count,
            lastSuccess,
            failedOrIncomplete,
            isStale,
            staleReason,
            workerEnabled,
            NotificationChannelsProductionEnabled: false,
            categoryBreakdown,
            facilityBreakdown,
            clientBreakdown,
            trend,
            GetHiddenRestrictedDomains(caller))
        {
            ApplicableRuleCount = applicableRules.Count,
            OutOfWindowRuleCount = outOfWindowRuleCount,
            StaleRuleCount = staleRuleCount,
            UnevaluatedRuleCount = unevaluatedRuleCount,
            FailedRuleCount = failedRuleCount,
            PartiallyEvaluatedRuleCount = partiallyEvaluatedRuleCount,
            FreshnessThresholdMinutes = freshnessMins
        };
    }

    public async Task<MonitoringEvaluationRunPage> GetEvaluationHistoryAsync(
        Guid? clientId,
        Guid? facilityId,
        int page,
        int size,
        Guid? ruleId = null,
        string? outcome = null,
        CancellationToken ct = default)
    {
        if (page < 1 || page > 1_000_000 || size < 1 || size > 200)
            throw new ValidationException("page", "Page must be 1..1,000,000 and size 1..200.");

        var caller = await authorization.VerifyCallerAsync(ct);
        var scope = await authorization.ResolveAsync(clientId, facilityId, ct);
        var allowedMetrics = GetAllowedMetrics(caller);

        var authorizedRuleIds = scope.Apply(db.MonitoringRules.IgnoreQueryFilters().AsNoTracking())
            .Where(r => allowedMetrics.Contains(r.Metric))
            .Select(r => r.Id);

        var q = scope.Apply(db.MonitoringEvaluationRuns.AsNoTracking())
            .Where(r => authorizedRuleIds.Contains(r.RuleId));

        if (ruleId.HasValue) q = q.Where(r => r.RuleId == ruleId.Value);
        if (!string.IsNullOrWhiteSpace(outcome))
        {
            var o = outcome.Trim();
            q = q.Where(r => r.Outcome == o);
        }

        var total = await q.CountAsync(ct);
        var items = await q
            .OrderByDescending(r => r.StartedAtUtc)
            .ThenBy(r => r.Id)
            .Skip((page - 1) * size)
            .Take(size)
            .ToListAsync(ct);

        return new MonitoringEvaluationRunPage(items, total, page, size);
    }

    private static bool IsBreach(decimal value, MonitoringComparison comparison, decimal threshold) => comparison switch
    {
        MonitoringComparison.GreaterThan => value > threshold,
        MonitoringComparison.LessThan => value < threshold,
        MonitoringComparison.GreaterThanOrEqual => value >= threshold,
        MonitoringComparison.LessThanOrEqual => value <= threshold,
        _ => false
    };

    private static bool TryResolveTimeZone(string timezoneId, out TimeZoneInfo tz)
    {
        try
        {
            tz = TimeZoneInfo.FindSystemTimeZoneById(timezoneId);
            return true;
        }
        catch
        {
            tz = TimeZoneInfo.Utc;
            return false;
        }
    }

    private static string SanitizeError(string message)
    {
        if (string.IsNullOrWhiteSpace(message)) return "Rule evaluation failed.";
        return message.Length > 950 ? message[..950] : message;
    }

    private static CarrierCostRecord? SelectWinningActual(IEnumerable<CarrierCostRecord> records) =>
        records
            .Where(c => c.Status is CarrierCostStatus.Reconciled or CarrierCostStatus.ActualConfirmed or CarrierCostStatus.Invoiced)
            .OrderByDescending(c => c.Status == CarrierCostStatus.Reconciled ? 3 : c.Status == CarrierCostStatus.ActualConfirmed ? 2 : 1)
            .ThenByDescending(c => c.CostAssessedAtUtc)
            .ThenBy(c => c.Id)
            .FirstOrDefault();

    private static CarrierCostRecord? SelectLatestQuote(IEnumerable<CarrierCostRecord> records, DateTime asOfActualUtc) =>
        records
            .Where(c => c.Status == CarrierCostStatus.Estimated)
            .OrderByDescending(c => c.CostAssessedAtUtc <= asOfActualUtc ? 1 : 0)
            .ThenByDescending(c => c.CostAssessedAtUtc)
            .ThenBy(c => c.Id)
            .FirstOrDefault();

    private static (Observation? Obs, bool Insufficient) TryResolveFreightUnitObservation(
        Guid shipmentId,
        Guid? packageId,
        IReadOnlyList<CarrierCostRecord> unitRecords,
        DateTime cutoff,
        DateTime now,
        DateTime staleProjectionCutoff,
        IReadOnlyDictionary<string, int> activeCurrencies,
        string? targetCurrFilter,
        bool allowLegacyKeyCompat = true)
    {
        if (!unitRecords.Any(c => c.CostAssessedAtUtc >= cutoff && c.CostAssessedAtUtc <= now))
            return (null, false);

        var winningActual = SelectWinningActual(unitRecords);
        if (winningActual == null)
            return (null, true);

        if (winningActual.CostAssessedAtUtc < cutoff || winningActual.CostAssessedAtUtc > now)
            return (null, false);

        var quote = SelectLatestQuote(unitRecords, winningActual.CostAssessedAtUtc);
        if (quote == null)
            return (null, true);

        var qCurr = quote.Currency?.Trim().ToUpperInvariant() ?? "";
        var aCurr = winningActual.Currency?.Trim().ToUpperInvariant() ?? "";
        if (string.IsNullOrWhiteSpace(qCurr) ||
            !string.Equals(qCurr, aCurr, StringComparison.OrdinalIgnoreCase) ||
            !activeCurrencies.ContainsKey(qCurr))
        {
            return (null, true);
        }

        if (targetCurrFilter != null && !string.Equals(qCurr, targetCurrFilter, StringComparison.OrdinalIgnoreCase))
            return (null, false);

        if (quote.TotalCarrierCost <= 0m)
            return (null, true);

        var variancePct = Math.Round((winningActual.TotalCarrierCost - quote.TotalCarrierCost) / quote.TotalCarrierCost * 100m, 4);
        var avail = winningActual.CostAssessedAtUtc.Date < staleProjectionCutoff ? "StaleProjection" : "AuthoritativeMatchedFreight";
        var unitTag = packageId.HasValue && packageId.Value != Guid.Empty ? packageId.Value.ToString("N") : "shp";
        var legacyKey = allowLegacyKeyCompat && packageId.HasValue && packageId.Value != Guid.Empty
            ? $"freight:{shipmentId:N}:{packageId.Value.ToString("N")[..8]}:{qCurr}"
            : null;
        var carrierTag = string.IsNullOrWhiteSpace(winningActual.CarrierCode) ? "CARRIER" : winningActual.CarrierCode.Trim().ToUpperInvariant();
        var obs = new Observation(
            $"freight:{shipmentId:N}:{unitTag}:{qCurr}",
            variancePct,
            winningActual.CostAssessedAtUtc,
            avail,
            CurrencyCode: qCurr,
            FxProvenance: "NativeCurrencyShipmentMatchedVariance",
            DetailSuffix: $"[{qCurr}, shipment-matched {carrierTag}, quote {quote.CostAssessedAtUtc:yyyy-MM-dd} vs actual {winningActual.CostAssessedAtUtc:yyyy-MM-dd}]",
            LegacyEvidenceKey: legacyKey);
        return (obs, false);
    }

    /// <summary>
    /// P756-F02-R02: Cross-granularity shipment-vs-package freight resolution with authoritative cohort completeness
    /// and strict composite freshness (min actual timestamp &lt; staleProjectionCutoff => StaleProjection).
    /// </summary>
    private static (Observation? Obs, bool Insufficient) TryResolveCrossGranularityShipmentObservation(
        Guid shipmentId,
        bool isShipmentActive,
        IReadOnlySet<Guid>? expectedPackageIds,
        IReadOnlyList<CarrierCostRecord> shpOnly,
        IReadOnlyList<CarrierCostRecord> pkgOnly,
        DateTime cutoff,
        DateTime now,
        DateTime staleProjectionCutoff,
        IReadOnlyDictionary<string, int> activeCurrencies,
        string? targetCurrFilter)
    {
        if (!shpOnly.Any(c => c.CostAssessedAtUtc >= cutoff && c.CostAssessedAtUtc <= now) &&
            !pkgOnly.Any(c => c.CostAssessedAtUtc >= cutoff && c.CostAssessedAtUtc <= now))
        {
            return (null, false);
        }

        // Fail closed unless authoritative Shipment + non-empty Package cohort can be verified,
        // and all package cost records belong strictly to that expected package cohort.
        if (!isShipmentActive || expectedPackageIds == null || expectedPackageIds.Count == 0)
            return (null, true);

        if (pkgOnly.Any(c => !c.PackageId.HasValue || !expectedPackageIds.Contains(c.PackageId.Value)))
            return (null, true);

        var shpActual = SelectWinningActual(shpOnly);
        var pkgActualsByPkg = pkgOnly
            .GroupBy(c => c.PackageId!.Value)
            .Select(g => (PackageId: g.Key, Actual: SelectWinningActual(g)))
            .Where(x => x.Actual != null)
            .ToDictionary(x => x.PackageId, x => x.Actual!);

        // Determine actual baseline at one non-overlapping granularity level, requiring COMPLETE package cohort when using packages!
        IReadOnlyList<CarrierCostRecord> actualWinners;
        if (shpActual != null && pkgActualsByPkg.Count == 0)
        {
            actualWinners = [shpActual];
        }
        else if (shpActual == null &&
                 pkgActualsByPkg.Count == expectedPackageIds.Count &&
                 expectedPackageIds.All(pkgActualsByPkg.ContainsKey))
        {
            actualWinners = [.. pkgActualsByPkg.Values];
        }
        else
        {
            return (null, true);
        }

        var maxActualUtc = actualWinners.Max(a => a.CostAssessedAtUtc);
        var minActualUtc = actualWinners.Min(a => a.CostAssessedAtUtc);
        if (maxActualUtc < cutoff || maxActualUtc > now)
            return (null, false);

        var shpQuote = SelectLatestQuote(shpOnly, maxActualUtc);
        var pkgQuotesByPkg = pkgOnly
            .GroupBy(c => c.PackageId!.Value)
            .Select(g => (PackageId: g.Key, Quote: SelectLatestQuote(g, maxActualUtc)))
            .Where(x => x.Quote != null)
            .ToDictionary(x => x.PackageId, x => x.Quote!);

        // Reverse cross-granularity completeness: require COMPLETE package quotes across expectedPackageIds when using package quotes!
        IReadOnlyList<CarrierCostRecord> quoteWinners;
        if (shpQuote != null && pkgQuotesByPkg.Count == 0)
        {
            quoteWinners = [shpQuote];
        }
        else if (shpQuote == null &&
                 pkgQuotesByPkg.Count == expectedPackageIds.Count &&
                 expectedPackageIds.All(pkgQuotesByPkg.ContainsKey))
        {
            quoteWinners = [.. pkgQuotesByPkg.Values];
        }
        else
        {
            return (null, true);
        }

        var currencies = quoteWinners.Concat(actualWinners)
            .Select(r => r.Currency?.Trim().ToUpperInvariant() ?? "")
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (currencies.Count != 1 || string.IsNullOrWhiteSpace(currencies[0]) || !activeCurrencies.ContainsKey(currencies[0]))
            return (null, true);

        var curr = currencies[0];
        if (targetCurrFilter != null && !string.Equals(curr, targetCurrFilter, StringComparison.OrdinalIgnoreCase))
            return (null, false);

        var totalQuoted = quoteWinners.Sum(q => q.TotalCarrierCost);
        var totalActual = actualWinners.Sum(a => a.TotalCarrierCost);
        if (totalQuoted <= 0m)
            return (null, true);

        var variancePct = Math.Round((totalActual - totalQuoted) / totalQuoted * 100m, 4);
        // Composite freshness guard (P756-F02-R02): a single recent actual must NEVER mask stale actual components!
        var hasStaleActualComponent = minActualUtc.Date < staleProjectionCutoff;
        var avail = hasStaleActualComponent ? "StaleProjection" : "AuthoritativeMatchedFreight";
        var evidenceTs = hasStaleActualComponent ? minActualUtc : maxActualUtc;
        var carrierTag = string.IsNullOrWhiteSpace(actualWinners[0].CarrierCode) ? "CARRIER" : actualWinners[0].CarrierCode.Trim().ToUpperInvariant();
        var obs = new Observation(
            $"freight:{shipmentId:N}:shp:{curr}",
            variancePct,
            evidenceTs,
            avail,
            CurrencyCode: curr,
            FxProvenance: "NativeCurrencyShipmentMatchedVariance",
            DetailSuffix: $"[{curr}, shipment-matched {carrierTag}, cross-granularity cohort n={expectedPackageIds.Count}]");
        return (obs, false);
    }

    internal sealed record FreightVarianceUnitEvidence(
        Guid FacilityId,
        Guid? ClientId,
        Guid? ShipmentId,
        Guid? PackageId,
        string CarrierCode,
        string CurrencyCode,
        decimal VariancePercent,
        DateTime ObservedAtUtc,
        string AvailabilityStatus,
        string EvidenceKey,
        string DetailSuffix,
        bool IsUnverifiedSummary = false);

    internal static async Task<(List<FreightVarianceUnitEvidence> Observations, int InsufficientCount)> ResolveFreightVarianceEvidenceForDecisionAsync(
        IApplicationDbContext db,
        IReadOnlyCollection<Guid> facilityIds,
        Guid? clientId,
        DateTime windowStartUtc,
        DateTime windowEndUtc,
        DateTime staleProjectionCutoff,
        IReadOnlyDictionary<string, int> activeCurrencies,
        CancellationToken ct)
    {
        var results = new List<FreightVarianceUnitEvidence>();
        int insufficient = 0;

        if (facilityIds.Count == 0 || activeCurrencies.Count == 0)
            return (results, insufficient);

        var candidateQ = db.CarrierCostRecords.IgnoreQueryFilters().AsNoTracking()
            .Where(c => facilityIds.Contains(c.FacilityId) &&
                        c.CostAssessedAtUtc >= windowStartUtc &&
                        c.CostAssessedAtUtc <= windowEndUtc);
        if (clientId.HasValue) candidateQ = candidateQ.Where(c => c.ClientId == clientId.Value);

        var candidateShipmentIds = await candidateQ
            .Select(c => c.ShipmentId)
            .Distinct()
            .ToListAsync(ct);

        if (candidateShipmentIds.Count > 0)
        {
            // Cross-date quote matching: load ALL CarrierCostRecords for candidate shipments up to windowEndUtc
            var allCostQ = db.CarrierCostRecords.IgnoreQueryFilters().AsNoTracking()
                .Where(c => facilityIds.Contains(c.FacilityId) &&
                            candidateShipmentIds.Contains(c.ShipmentId) &&
                            c.CostAssessedAtUtc <= windowEndUtc);
            if (clientId.HasValue) allCostQ = allCostQ.Where(c => c.ClientId == clientId.Value);
            var allShipmentCosts = await allCostQ.ToListAsync(ct);

            var activeShpQ = db.Shipments.IgnoreQueryFilters().AsNoTracking()
                .Where(s => facilityIds.Contains(s.FacilityId) && candidateShipmentIds.Contains(s.Id) && !s.IsDeleted);
            if (clientId.HasValue) activeShpQ = activeShpQ.Where(s => s.ClientId == clientId.Value);
            var activeShipmentIds = (await activeShpQ.Select(s => s.Id).ToListAsync(ct)).ToHashSet();

            var expectedPackagesByShipment = (await db.Packages.IgnoreQueryFilters().AsNoTracking()
                .Where(p => p.ShipmentId.HasValue && candidateShipmentIds.Contains(p.ShipmentId.Value) && !p.IsDeleted)
                .Select(p => new { ShipmentId = p.ShipmentId!.Value, p.Id })
                .ToListAsync(ct))
                .GroupBy(p => p.ShipmentId)
                .ToDictionary(g => g.Key, g => g.Select(x => x.Id).ToHashSet());

            void EmitObs(Observation obs, IReadOnlyList<CarrierCostRecord> sourceRecords, Guid shpId, Guid? pkgId)
            {
                var rep = SelectWinningActual(sourceRecords) ?? sourceRecords[0];
                var carrier = string.IsNullOrWhiteSpace(rep.CarrierCode) ? "CARRIER" : rep.CarrierCode.Trim().ToUpperInvariant();
                results.Add(new FreightVarianceUnitEvidence(
                    rep.FacilityId,
                    rep.ClientId,
                    shpId,
                    pkgId,
                    carrier,
                    obs.CurrencyCode ?? rep.Currency.Trim().ToUpperInvariant(),
                    obs.Value,
                    obs.EvidenceTimestampUtc ?? rep.CostAssessedAtUtc,
                    obs.EvidenceAvailabilityStatus,
                    obs.Key,
                    obs.DetailSuffix ?? string.Empty));
            }

            foreach (var shipGrp in allShipmentCosts.GroupBy(c => c.ShipmentId))
            {
                var shipRecords = shipGrp.ToList();
                var shpOnly = shipRecords.Where(c => !c.PackageId.HasValue || c.PackageId == Guid.Empty).ToList();
                var pkgOnly = shipRecords.Where(c => c.PackageId.HasValue && c.PackageId != Guid.Empty).ToList();
                expectedPackagesByShipment.TryGetValue(shipGrp.Key, out var expectedPackageIds);

                if (shpOnly.Count > 0 && pkgOnly.Count == 0)
                {
                    var (obs, isInsuff) = TryResolveFreightUnitObservation(
                        shipGrp.Key, null, shpOnly, windowStartUtc, windowEndUtc, staleProjectionCutoff, activeCurrencies, null);
                    if (obs != null) EmitObs(obs, shpOnly, shipGrp.Key, null);
                    else if (isInsuff) insufficient++;
                }
                else if (pkgOnly.Count > 0 && shpOnly.Count == 0)
                {
                    foreach (var pkgGrp in pkgOnly.GroupBy(c => c.PackageId!.Value))
                    {
                        var pkgList = pkgGrp.ToList();
                        var (obs, isInsuff) = TryResolveFreightUnitObservation(
                            shipGrp.Key, pkgGrp.Key, pkgList, windowStartUtc, windowEndUtc, staleProjectionCutoff, activeCurrencies, null, allowLegacyKeyCompat: false);
                        if (obs != null) EmitObs(obs, pkgList, shipGrp.Key, pkgGrp.Key);
                        else if (isInsuff) insufficient++;
                    }
                }
                else
                {
                    var pkgEvals = pkgOnly
                        .GroupBy(c => c.PackageId!.Value)
                        .Select(pkgGrp => (PkgId: pkgGrp.Key, List: pkgGrp.ToList(), Eval: TryResolveFreightUnitObservation(
                            shipGrp.Key, pkgGrp.Key, [.. pkgGrp], windowStartUtc, windowEndUtc, staleProjectionCutoff, activeCurrencies, null, allowLegacyKeyCompat: false)))
                        .ToList();

                    if (pkgEvals.Any(e => e.Eval.Obs != null))
                    {
                        foreach (var e in pkgEvals)
                        {
                            if (e.Eval.Obs != null) EmitObs(e.Eval.Obs, e.List, shipGrp.Key, e.PkgId);
                            else if (e.Eval.Insufficient) insufficient++;
                        }
                    }
                    else
                    {
                        var (shpObs, shpInsuff) = TryResolveFreightUnitObservation(
                            shipGrp.Key, null, shpOnly, windowStartUtc, windowEndUtc, staleProjectionCutoff, activeCurrencies, null);
                        if (shpObs != null)
                        {
                            EmitObs(shpObs, shpOnly, shipGrp.Key, null);
                        }
                        else
                        {
                            var (compObs, compInsuff) = TryResolveCrossGranularityShipmentObservation(
                                shipGrp.Key,
                                activeShipmentIds.Contains(shipGrp.Key),
                                expectedPackageIds,
                                shpOnly,
                                pkgOnly,
                                windowStartUtc,
                                windowEndUtc,
                                staleProjectionCutoff,
                                activeCurrencies,
                                null);
                            if (compObs != null) EmitObs(compObs, shipRecords, shipGrp.Key, null);
                            else if (compInsuff || shpInsuff || pkgEvals.Any(e => e.Eval.Insufficient)) insufficient++;
                        }
                    }
                }
            }
        }
        else
        {
            // P757-F02-R02: Aggregate complete native-currency CarrierFreightCostSummaries over the reporting window
            // per (FacilityId, CarrierCode, Currency) with composite freshness and unique window evidence keys!
            var summaryQ = db.CarrierFreightCostSummaries.IgnoreQueryFilters().AsNoTracking()
                .Where(x => facilityIds.Contains(x.FacilityId) &&
                            x.DateUtc >= windowStartUtc.Date &&
                            x.DateUtc <= windowEndUtc.Date &&
                            x.TimeGrain == TimeGrain.Daily);
            if (clientId.HasValue) summaryQ = summaryQ.Where(x => x.ClientId == clientId.Value);

            var costs = await summaryQ.ToListAsync(ct);
            var validRows = new List<(CarrierFreightCostSummary Row, string Currency, string Carrier)>();
            foreach (var s in costs)
            {
                var nativeCurr = s.Currency?.Trim().ToUpperInvariant() ?? "";
                if (string.IsNullOrWhiteSpace(nativeCurr) || !activeCurrencies.ContainsKey(nativeCurr) ||
                    s.TotalQuotedAmountUsd <= 0m || s.TotalShipmentsQuotedCount <= 0 || s.TotalShipmentsBilledCount <= 0 ||
                    s.TotalShipmentsQuotedCount != s.TotalShipmentsBilledCount)
                {
                    insufficient++;
                    continue;
                }
                var carrierKey = string.IsNullOrWhiteSpace(s.CarrierCode) ? "ALL" : s.CarrierCode.Trim().ToUpperInvariant();
                validRows.Add((s, nativeCurr, carrierKey));
            }

            foreach (var grp in validRows.GroupBy(x => new { x.Row.FacilityId, x.Carrier, x.Currency }))
            {
                var rows = grp.Select(x => x.Row).ToList();
                var sumQuoted = rows.Sum(r => r.TotalQuotedAmountUsd);
                var sumBilled = rows.Sum(r => r.TotalBilledAmountUsd);
                if (sumQuoted <= 0m)
                {
                    insufficient++;
                    continue;
                }
                var sumShipments = rows.Sum(r => r.TotalShipmentsBilledCount);
                var minDate = rows.Min(r => r.DateUtc);
                var maxDate = rows.Max(r => r.DateUtc);
                var variancePct = Math.Round((sumBilled - sumQuoted) / sumQuoted * 100m, 4);
                var isStale = minDate.Date < staleProjectionCutoff;
                var avail = isStale ? "StaleProjection" : "UnverifiedSummaryVariance";
                var obsTs = DateTime.SpecifyKind(isStale ? minDate : maxDate, DateTimeKind.Utc);
                var windowTag = $"{minDate:yyyyMMdd}-{maxDate:yyyyMMdd}";
                results.Add(new FreightVarianceUnitEvidence(
                    grp.Key.FacilityId,
                    clientId,
                    null,
                    null,
                    grp.Key.Carrier,
                    grp.Key.Currency,
                    variancePct,
                    obsTs,
                    avail,
                    $"freight-summary:{grp.Key.FacilityId:N}:{grp.Key.Carrier}:{windowTag}:{grp.Key.Currency}",
                    $"[{grp.Key.Currency}, unverified window summary across {rows.Count} day(s) / {sumShipments} shipment(s) — equal counts do not prove shipment-level identity]",
                    IsUnverifiedSummary: true));
            }
        }

        return (results, insufficient);
    }

    private static bool AreEquivalentFreightPackageKeys(string keyA, string keyB)
    {
        if (!keyA.StartsWith("freight:", StringComparison.Ordinal) || !keyB.StartsWith("freight:", StringComparison.Ordinal))
            return false;
        var partsA = keyA.Split(':');
        var partsB = keyB.Split(':');
        if (partsA.Length != 4 || partsB.Length != 4)
            return false;
        if (!string.Equals(partsA[1], partsB[1], StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(partsA[3], partsB[3], StringComparison.OrdinalIgnoreCase))
            return false;
        // Equivalent ONLY when one is legacy 8-char PackageId prefix and the other is full 32-char PackageId
        if (partsA[2].Length == 8 && partsB[2].Length == 32)
            return partsB[2].StartsWith(partsA[2], StringComparison.OrdinalIgnoreCase);
        if (partsB[2].Length == 8 && partsA[2].Length == 32)
            return partsA[2].StartsWith(partsB[2], StringComparison.OrdinalIgnoreCase);
        return false;
    }
}
