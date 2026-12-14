using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Warehouse3PL.Application.Common.Interfaces;
using Warehouse3PL.Application.Common.Security;
using Warehouse3PL.Domain.Constants;
using Warehouse3PL.Domain.Entities.Analytics;
using Warehouse3PL.Domain.Enums;
using Warehouse3PL.Domain.Exceptions;

namespace Warehouse3PL.Infrastructure.Services.Analytics;

/// <summary>
/// Phase 7.5.6 — Enterprise Monitoring &amp; Alerts service.
/// Preserves Phase 6.6/7.5.1A PostgreSQL advisory-lock concurrency, deduplication, and fail-closed
/// DB-authoritative authorization while adding:
/// - Rule versioning, unit/currency validation, effective-date windows, and cooldown protection
/// - Immutable evaluation-time rule/threshold/currency/FX snapshots on MonitoringAlert
/// - Persisted MonitoringEvaluationRun audit trail and explicit freshness/stale/not-evaluated states
/// - Authoritative multi-domain integration (Inventory, Space, Workforce, Transportation, Profitability)
/// - Source-domain confidentiality enforcement (Workforce, TransportationFinancial, Profitability)
/// - Full alert lifecycle (Acknowledge, Resolve, Reopen, Dismiss) with strict transition guards
/// - Zero mutation of stock, invoices, or other financial source records; zero external channel activation.
/// </summary>
public sealed class MonitoringService(
    IApplicationDbContext db,
    TransportationAnalyticsAuthorization authorization,
    ICurrentUserContext user,
    ILogger<MonitoringService>? logger = null,
    IConfiguration? configuration = null) : IMonitoringService
{
    private static readonly SemaphoreSlim[] Gates = Enumerable.Range(0, 256).Select(_ => new SemaphoreSlim(1, 1)).ToArray();

    private sealed record MetricSpec(
        string Category,
        string Unit,
        bool RequiresCurrency,
        bool AllowsOptionalCurrency,
        decimal MinThreshold,
        decimal MaxThreshold,
        string? RequiredDomainPermission,
        bool AllowClientAccess);

    private static MetricSpec GetMetricSpec(MonitoringMetric metric) => metric switch
    {
        MonitoringMetric.StockAvailable => new("Inventory", "Units", false, false, 0m, 1_000_000_000m, null, true),
        MonitoringMetric.DamagedStockPercent => new("Inventory", "Percent", false, false, 0m, 100m, null, true),
        MonitoringMetric.ShipmentTransitHours => new("Transportation", "Hours", false, false, 0m, 1_000_000_000m, null, true),
        MonitoringMetric.SlaLateHours => new("Transportation", "Hours", false, false, 0m, 1_000_000_000m, null, true),
        MonitoringMetric.SpaceCubeUtilizationPercent => new("SpaceAndSlotting", "Percent", false, false, 0m, 100m, null, true),
        MonitoringMetric.FreightVariancePercent => new("TransportationFinancial", "Percent", false, true, -1000m, 10000m, Permissions.Analytics.TransportationFinancialView, false),
        MonitoringMetric.WorkforceUtilizationPercent => new("Workforce", "Percent", false, false, 0m, 100m, Permissions.Analytics.WorkforceView, false),
        MonitoringMetric.ProfitabilityContributionMarginPercent => new("ProfitabilityFinancial", "Percent", false, true, -1000m, 1000m, Permissions.Analytics.ProfitabilityView, false),
        MonitoringMetric.ProfitabilityNetContributionAmount => new("ProfitabilityFinancial", "CurrencyAmount", true, true, -1_000_000_000m, 1_000_000_000m, Permissions.Analytics.ProfitabilityView, false),
        _ => throw new ValidationException("metric", "Unsupported monitoring metric.")
    };

    private static bool CanAccessMetric(PartnerMasterAuthorization.VerifiedCaller caller, MonitoringMetric metric)
    {
        if (caller.IsSuperAdmin) return true;
        var spec = GetMetricSpec(metric);
        if (caller.UserType == UserType.Client && !spec.AllowClientAccess) return false;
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

        if (!await db.Clients.AnyAsync(x => x.Id == effClientId, ct) ||
            !await db.Facilities.AnyAsync(x => x.Id == effFacilityId, ct))
        {
            throw new ValidationException("scope", "Client and facility must exist.");
        }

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
        return await EvaluateScopedAsync(rule, "Manual", user.UserId, ct);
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
            try
            {
                var res = await EvaluateScopedAsync(rule, "Manual", user.UserId, ct);
                if (res.Outcome == "SkippedOutOfEffectiveWindow") skippedOutOfWindow++;
                else if (res.Outcome == "InsufficientEvidence") insufficient++;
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
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                failed++;
                logger?.LogError(ex, "Manual scope evaluation failed for rule {RuleId}; preserving existing active alerts.", rule.Id);
                db.ClearChangeTracker();

                var failNow = DateTime.UtcNow;
                var failedRun = new MonitoringEvaluationRun
                {
                    ClientId = rule.ClientId,
                    FacilityId = rule.FacilityId,
                    RuleId = rule.Id,
                    RuleNameSnapshot = rule.Name,
                    RuleVersionSnapshot = rule.RuleVersion,
                    MetricSnapshot = rule.Metric.ToString(),
                    CategorySnapshot = rule.Category,
                    TriggerSource = "Manual",
                    StartedAtUtc = startedAt,
                    CompletedAtUtc = failNow,
                    Outcome = "Failed",
                    ErrorMessage = SanitizeError(ex.Message),
                    EvidenceBasis = "Evaluation failed; previously valid active alerts were preserved untouched.",
                    EvaluatedByUserId = user.UserId
                };
                db.MonitoringEvaluationRuns.Add(failedRun);

                var trackedRule = await db.MonitoringRules.IgnoreQueryFilters().FirstOrDefaultAsync(x => x.Id == rule.Id, ct);
                if (trackedRule != null)
                {
                    trackedRule.LastEvaluatedAtUtc = failNow;
                    trackedRule.LastEvaluationStatus = "Failed";
                    trackedRule.LastEvaluationError = failedRun.ErrorMessage;
                }
                await db.SaveChangesAsync(ct);
                runs.Add(failedRun);
            }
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
                try
                {
                    await EvaluateScopedAsync(rule, "Scheduled", null, ct);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    logger?.LogError(ex, "Monitoring rule {RuleId} evaluation failed; continuing other exact scopes.", rule.Id);
                    db.ClearChangeTracker();
                }
            }
            after = rules[^1].Id;
            db.ClearChangeTracker();
        }
    }

    private Task<MonitoringEvaluationResult> EvaluateScopedAsync(MonitoringRule rule, string triggerSource, Guid? evaluatedByUserId, CancellationToken ct) =>
        WithRuleLock(rule, () => EvaluateCoreAsync(rule, triggerSource, evaluatedByUserId, ct), ct);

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
        string? CurrencyCode = null,
        string? FxProvenance = null,
        string? DetailSuffix = null);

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

        // Effective-date window check (do NOT clear existing active alerts when outside effective window)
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
        var scope = new TransportationQueryScope(rule.ClientId, rule.FacilityId, null);
        var observations = new List<Observation>();
        var insufficientEvidenceCount = 0;

        switch (rule.Metric)
        {
            case MonitoringMetric.StockAvailable:
            case MonitoringMetric.DamagedStockPercent:
            {
                var stocks = await scope.Apply(db.StockOnHand.IgnoreQueryFilters().AsNoTracking()).ToListAsync(ct);
                foreach (var s in stocks)
                {
                    if (rule.Metric == MonitoringMetric.StockAvailable)
                    {
                        observations.Add(new($"stock:{s.Id}", s.QtyAvailable, s.UpdatedAt ?? s.CreatedAt));
                    }
                    else if (s.TotalQuantity > 0)
                    {
                        observations.Add(new($"stock:{s.Id}", Math.Round(s.QtyDamaged / s.TotalQuantity * 100m, 4), s.UpdatedAt ?? s.CreatedAt));
                    }
                    else
                    {
                        insufficientEvidenceCount++;
                    }
                }
                break;
            }
            case MonitoringMetric.ShipmentTransitHours:
            {
                var shipments = await scope.Apply(db.Shipments.IgnoreQueryFilters().AsNoTracking())
                    .Where(x => !x.IsDeleted && x.Status == ShipmentStatus.Dispatched && x.DeliveredAtUtc == null && x.DispatchedAtUtc != null && x.DispatchedAtUtc <= now)
                    .ToListAsync(ct);
                observations.AddRange(shipments.Select(s => new Observation(
                    $"shipment:{s.Id}",
                    Math.Round((decimal)(now - s.DispatchedAtUtc!.Value).TotalHours, 4),
                    s.DispatchedAtUtc)));
                break;
            }
            case MonitoringMetric.SlaLateHours:
            {
                // Unknown/Unavailable SLA (EvaluationStatus != Evaluated) is NEVER treated as a breach!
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
                        $"sla:{s.Id}",
                        Math.Max(0m, Math.Round((decimal)(now - s.EstimatedDeliveryDateUtc!.Value).TotalHours, 4)),
                        s.EstimatedDeliveryDateUtc));
                }
                break;
            }
            case MonitoringMetric.FreightVariancePercent:
            {
                // Native source currency evaluation (NPR, USD, EUR) — never sums across currencies!
                var costQuery = scope.Apply(db.CarrierFreightCostSummaries.IgnoreQueryFilters().AsNoTracking())
                    .Where(x => x.DateUtc >= cutoff && x.DateUtc <= now && x.TimeGrain == TimeGrain.Daily);
                if (!string.IsNullOrWhiteSpace(rule.ThresholdCurrencyCode))
                {
                    var targetCurr = rule.ThresholdCurrencyCode.Trim().ToUpperInvariant();
                    costQuery = costQuery.Where(x => x.Currency == targetCurr);
                }

                var costs = await costQuery.ToListAsync(ct);
                foreach (var s in costs)
                {
                    if (s.TotalQuotedAmountUsd <= 0 || s.TotalShipmentsQuotedCount <= 0 || s.TotalShipmentsBilledCount <= 0)
                    {
                        insufficientEvidenceCount++;
                        continue;
                    }
                    var nativeCurrency = string.IsNullOrWhiteSpace(s.Currency) ? "UNKNOWN" : s.Currency.Trim().ToUpperInvariant();
                    var variancePct = Math.Round((s.TotalBilledAmountUsd - s.TotalQuotedAmountUsd) / s.TotalQuotedAmountUsd * 100m, 4);
                    observations.Add(new(
                        $"freight:{s.Id}",
                        variancePct,
                        s.DateUtc,
                        CurrencyCode: nativeCurrency,
                        FxProvenance: "NativeCurrencyDimensionlessVariance",
                        DetailSuffix: $"[{nativeCurrency}]"));
                }
                break;
            }
            case MonitoringMetric.WorkforceUtilizationPercent:
            {
                // Facility-day aggregate of authoritative scheduled worker summaries ONLY (preserves worker-level privacy!).
                // Missing/unscheduled rows (HasAuthoritativeSchedule == false) NEVER trigger underperformance alerts.
                var wfRows = await db.DailyWorkerProductivitySummaries.IgnoreQueryFilters().AsNoTracking()
                    .Where(w => w.FacilityId == rule.FacilityId && w.DateUtc >= cutoff.Date && w.DateUtc <= now.Date)
                    .ToListAsync(ct);

                foreach (var dayGroup in wfRows.GroupBy(w => w.DateUtc.Date))
                {
                    var authRows = dayGroup.Where(w => w.HasAuthoritativeSchedule == true && w.TotalShiftMinutes > 0m).ToList();
                    if (authRows.Count == 0)
                    {
                        insufficientEvidenceCount++;
                        continue;
                    }
                    var totalScheduled = authRows.Sum(w => w.TotalShiftMinutes);
                    var totalProductive = authRows.Sum(w => w.ProductiveWorkMinutes);
                    if (totalScheduled <= 0m)
                    {
                        insufficientEvidenceCount++;
                        continue;
                    }
                    var utilPct = Math.Round(totalProductive / totalScheduled * 100m, 2);
                    observations.Add(new(
                        $"workforce:{rule.FacilityId:N}:{dayGroup.Key:yyyyMMdd}",
                        utilPct,
                        dayGroup.Key,
                        DetailSuffix: $"(facility-day aggregate, n={authRows.Count} scheduled records)"));
                }
                break;
            }
            case MonitoringMetric.ProfitabilityContributionMarginPercent:
            {
                // Canonical currency-partitioned profitability ONLY; NEVER uses legacy zero fallback or incomplete evidence!
                var partQuery = scope.Apply(db.DailyClientProfitabilityPartitions.IgnoreQueryFilters().AsNoTracking())
                    .Where(p => p.DateUtc >= cutoff.Date && p.DateUtc <= now.Date);
                if (!string.IsNullOrWhiteSpace(rule.ThresholdCurrencyCode))
                {
                    var targetCurr = rule.ThresholdCurrencyCode.Trim().ToUpperInvariant();
                    partQuery = partQuery.Where(p => p.CurrencyCode == targetCurr);
                }
                var parts = await partQuery.ToListAsync(ct);
                foreach (var p in parts)
                {
                    if (!p.HasRevenueEvidence || !p.HasAuthoritativeCostEvidence || !p.AuthoritativeContribution.HasValue ||
                        p.NetOperatingRevenue <= 0m || !p.PartialContributionMarginPercent.HasValue)
                    {
                        insufficientEvidenceCount++;
                        continue;
                    }
                    observations.Add(new(
                        $"prof_margin:{p.Id}",
                        p.PartialContributionMarginPercent.Value,
                        p.DateUtc,
                        CurrencyCode: p.CurrencyCode,
                        FxProvenance: "NativeCurrencyPartialContribution",
                        DetailSuffix: $"[{p.CurrencyCode}, PartialContribution]"));
                }
                break;
            }
            case MonitoringMetric.ProfitabilityNetContributionAmount:
            {
                var targetCurrency = rule.ThresholdCurrencyCode?.Trim().ToUpperInvariant();
                if (string.IsNullOrWhiteSpace(targetCurrency))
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
                    if (!p.HasRevenueEvidence || !p.HasAuthoritativeCostEvidence || !p.AuthoritativeContribution.HasValue)
                    {
                        insufficientEvidenceCount++;
                        continue;
                    }

                    if (string.Equals(p.CurrencyCode, targetCurrency, StringComparison.OrdinalIgnoreCase))
                    {
                        observations.Add(new(
                            $"prof_contrib:{p.Id}",
                            p.AuthoritativeContribution.Value,
                            p.DateUtc,
                            CurrencyCode: targetCurrency,
                            FxProvenance: "NativeCurrency",
                            DetailSuffix: $"[{targetCurrency}, PartialContribution]"));
                    }
                    else
                    {
                        var fx = approvedRates
                            .Where(r => string.Equals(r.BaseCurrencyCode, p.CurrencyCode, StringComparison.OrdinalIgnoreCase) &&
                                        r.EffectiveFromUtc <= p.DateUtc.AddDays(1) &&
                                        (!r.EffectiveToUtc.HasValue || r.EffectiveToUtc.Value >= p.DateUtc) &&
                                        r.UnitMultiplier > 0 && r.MidRate > 0)
                            .OrderByDescending(r => r.EffectiveFromUtc)
                            .FirstOrDefault();

                        if (fx == null)
                        {
                            // Incompatible currency without VerifiedApproved FX -> NEVER compare raw numbers!
                            insufficientEvidenceCount++;
                            continue;
                        }

                        var converted = Math.Round(p.AuthoritativeContribution.Value * (fx.MidRate / fx.UnitMultiplier), 2, MidpointRounding.AwayFromZero);
                        observations.Add(new(
                            $"prof_contrib:{p.Id}",
                            converted,
                            p.DateUtc,
                            CurrencyCode: targetCurrency,
                            FxProvenance: $"VerifiedApprovedFX:{p.CurrencyCode}->{targetCurrency}@{fx.MidRate}/{fx.UnitMultiplier}({fx.EffectiveFromUtc:yyyy-MM-dd})",
                            DetailSuffix: $"[{p.CurrencyCode}->{targetCurrency} via VerifiedApproved FX]"));
                    }
                }
                break;
            }
            case MonitoringMetric.SpaceCubeUtilizationPercent:
            {
                var snaps = await db.DailyInventoryUtilizationSnapshots.IgnoreQueryFilters().AsNoTracking()
                    .Where(s => s.FacilityId == rule.FacilityId &&
                                (s.ClientId == rule.ClientId || s.ClientId == null) &&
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
                    observations.Add(new(
                        $"space:{s.Id}",
                        s.VolumetricCubeFillPercent,
                        s.DateUtc,
                        DetailSuffix: "(authoritative physical cube fill)"));
                }
                break;
            }
        }

        var existing = await scope.Apply(db.MonitoringAlerts.IgnoreQueryFilters())
            .Where(x => x.RuleId == rule.Id)
            .ToListAsync(ct);

        int created = 0, updated = 0, reopened = 0, breaches = 0, autoResolved = 0, deduplicated = 0;

        foreach (var obs in observations)
        {
            bool breach = IsBreach(obs.Value, rule.Comparison, rule.Threshold);
            var alert = existing.SingleOrDefault(x => x.EvidenceKey == obs.Key);

            if (!breach)
            {
                if (alert != null && (alert.Status == MonitoringAlertStatus.Active || alert.Status == MonitoringAlertStatus.Acknowledged))
                {
                    alert.Status = MonitoringAlertStatus.Resolved;
                    alert.ResolvedAtUtc = now;
                    alert.ResolvedBy = evaluatedByUserId;
                    alert.ResolutionNotes = "Threshold no longer breached.";
                    autoResolved++;
                }
                continue;
            }

            breaches++;
            var explanation = $"{rule.Metric}: {obs.Value} {rule.Comparison} {rule.Threshold} {unit}{(string.IsNullOrWhiteSpace(obs.DetailSuffix) ? "" : " " + obs.DetailSuffix)}. Advisory evidence only.";

            if (alert == null)
            {
                alert = new MonitoringAlert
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
                    EvidenceAvailabilityStatus = "Authoritative",
                    OccurrenceCount = 1
                };
                db.MonitoringAlerts.Add(alert);
                existing.Add(alert);
                created++;
            }
            else if (alert.Status == MonitoringAlertStatus.Resolved || alert.Status == MonitoringAlertStatus.Dismissed)
            {
                var closedAt = alert.DismissedAtUtc ?? alert.ResolvedAtUtc;
                if (rule.CooldownMinutes > 0 && closedAt.HasValue && (now - closedAt.Value).TotalMinutes < rule.CooldownMinutes)
                {
                    deduplicated++;
                    continue;
                }

                // Recurrence after recovery/dismissal: reopen with fresh rule-version snapshot
                alert.Status = MonitoringAlertStatus.Active;
                alert.AcknowledgedBy = null;
                alert.AcknowledgedAtUtc = null;
                alert.AcknowledgeNotes = null;
                alert.ResolvedAtUtc = null;
                alert.ResolvedBy = null;
                alert.ResolutionNotes = "";
                alert.DismissedBy = null;
                alert.DismissedAtUtc = null;
                alert.DismissReason = null;
                alert.LastObservedAtUtc = now;
                alert.ObservedValue = obs.Value;
                alert.Severity = rule.Severity;
                alert.Explanation = explanation;
                alert.RuleVersionSnapshot = ruleVersion;
                alert.RuleNameSnapshot = rule.Name;
                alert.MetricSnapshot = rule.Metric.ToString();
                alert.CategorySnapshot = category;
                alert.ComparisonSnapshot = rule.Comparison.ToString();
                alert.ThresholdSnapshot = rule.Threshold;
                alert.ThresholdUnitSnapshot = unit;
                alert.CurrencyCodeSnapshot = obs.CurrencyCode ?? rule.ThresholdCurrencyCode;
                alert.FxProvenanceSnapshot = obs.FxProvenance;
                alert.EvidenceTimestampUtc = obs.EvidenceTimestampUtc;
                alert.EvidenceAvailabilityStatus = "Authoritative";
                alert.OccurrenceCount = Math.Max(1, alert.OccurrenceCount) + 1;
                reopened++;
            }
            else
            {
                // Repeated evaluation of already Active/Acknowledged condition: deduplicate & preserve historical threshold snapshot!
                alert.LastObservedAtUtc = now;
                alert.ObservedValue = obs.Value;
                alert.Severity = rule.Severity;
                alert.Explanation = explanation;
                alert.EvidenceTimestampUtc = obs.EvidenceTimestampUtc;
                alert.EvidenceAvailabilityStatus = "Authoritative";
                alert.OccurrenceCount = Math.Max(1, alert.OccurrenceCount) + 1;
                updated++;
                deduplicated++;
            }
        }

        var completedAt = DateTime.UtcNow;
        var outcome = observations.Count == 0 && insufficientEvidenceCount > 0
            ? "InsufficientEvidence"
            : observations.Count == 0
                ? "InsufficientEvidence"
                : breaches > 0
                    ? "EvaluatedAlertsActive"
                    : "EvaluatedNoAlerts";

        const string evidenceBasis =
            "Current scoped authoritative source observations; missing sources, unknown SLA, unscheduled workforce, incomplete profitability, or unapproved FX produce no observation and never auto-resolve existing alerts.";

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
            ObservationsCount = observations.Count,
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
        rule.LastEvaluationStatus = outcome == "InsufficientEvidence" ? "InsufficientEvidence" : "Succeeded";
        rule.LastEvaluationError = null;
        db.MonitoringEvaluationRuns.Add(evalRun);

        await db.SaveChangesAsync(ct);

        return new MonitoringEvaluationResult(observations.Count, breaches, created, reopened, evidenceBasis)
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

        // SQL-side domain confidentiality join against MonitoringRules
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

        var isStale = rule.LastEvaluatedAtUtc.HasValue && rule.LastEvaluatedAtUtc.Value > alert.LastObservedAtUtc.AddSeconds(1);
        var staleReason = isStale
            ? $"Rule was last evaluated at {rule.LastEvaluatedAtUtc:O} without a newer matching observation (source evidence may be missing or stale; alert is preserved)."
            : "Alert reflects the latest evaluation observation.";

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
            NotificationDispatchedExternally: false);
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

            if (resolve)
            {
                if (alert.Status == MonitoringAlertStatus.Resolved || alert.Status == MonitoringAlertStatus.Dismissed)
                    throw new ValidationException("status", $"Alerts in status '{alert.Status}' cannot be resolved again.");

                alert.Status = MonitoringAlertStatus.Resolved;
                alert.ResolvedAtUtc = DateTime.UtcNow;
                alert.ResolvedBy = user.UserId;
                alert.ResolutionNotes = notes.Trim();
            }
            else
            {
                if (alert.Status == MonitoringAlertStatus.Resolved || alert.Status == MonitoringAlertStatus.Dismissed)
                    throw new ValidationException("status", $"{alert.Status} alerts cannot be acknowledged; reopen or a fresh breach transitions them back to Active.");

                alert.Status = MonitoringAlertStatus.Acknowledged;
                if (alert.AcknowledgedAtUtc == null)
                {
                    alert.AcknowledgedBy = user.UserId;
                    alert.AcknowledgedAtUtc = DateTime.UtcNow;
                }
                if (!string.IsNullOrWhiteSpace(notes))
                    alert.AcknowledgeNotes = notes.Trim();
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

            alert.Status = MonitoringAlertStatus.Active;
            alert.ResolvedAtUtc = null;
            alert.ResolvedBy = null;
            alert.DismissedAtUtc = null;
            alert.DismissedBy = null;
            alert.DismissReason = null;
            alert.ResolutionNotes = $"Reopened by operator: {reason.Trim()}";
            alert.OccurrenceCount = Math.Max(1, alert.OccurrenceCount) + 1;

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

            alert.Status = MonitoringAlertStatus.Dismissed;
            alert.DismissedBy = user.UserId;
            alert.DismissedAtUtc = DateTime.UtcNow;
            alert.DismissReason = reason.Trim();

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
        var enabledRules = rules.Where(r => r.Enabled).ToList();
        var lastSuccess = rules
            .Where(r => r.LastEvaluatedAtUtc.HasValue && r.LastEvaluationStatus == "Succeeded")
            .Select(r => r.LastEvaluatedAtUtc)
            .Max();
        var anyEvaluation = rules.Any(r => r.LastEvaluatedAtUtc.HasValue) || runs.Count > 0;
        var failedOrIncomplete = rules.Count(r => r.LastEvaluationStatus == "Failed" || r.LastEvaluationStatus == "InsufficientEvidence");
        var isStale = enabledRules.Count > 0 && lastSuccess.HasValue && (now - lastSuccess.Value).TotalMinutes > 60;
        var staleReason = !anyEvaluation && enabledRules.Count > 0
            ? "Applicable rules exist but have not yet been evaluated."
            : isStale
                ? $"Last successful evaluation was at {lastSuccess:O} (>60 minutes ago)."
                : null;

        var evalState = enabledRules.Count == 0
            ? "NoApplicableRules"
            : !anyEvaluation
                ? "NotEvaluated"
                : enabledRules.All(r => r.LastEvaluationStatus == "Failed")
                    ? "EvaluationFailed"
                    : enabledRules.All(r => r.LastEvaluationStatus == "InsufficientEvidence")
                        ? "InsufficientEvidence"
                        : isStale
                            ? "StaleEvaluation"
                            : activeCount > 0 || ackCount > 0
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
            GetHiddenRestrictedDomains(caller));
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
}
