using Warehouse3PL.Application.Common.Interfaces;
using Warehouse3PL.Domain.Entities.Billing;
using Warehouse3PL.Domain.Enums;

namespace Warehouse3PL.Application.Common.Models;

public sealed record RateCardTierDto(
    Guid Id,
    int TierIndex,
    decimal MinQuantity,
    decimal? MaxQuantity,
    decimal UnitPrice);

public sealed record RateCardLineDto(
    Guid Id,
    Guid RateCardScheduleId,
    BillableActivityType ActivityType,
    string UnitOfMeasure,
    RateModelType RateModel,
    PricingTierCalculationModel TierModel,
    decimal BaseRate,
    decimal? MinimumCharge,
    IReadOnlyList<RateCardTierDto> Tiers);

public sealed record RateCardScheduleDto(
    Guid Id,
    Guid ClientId,
    Guid RateCardId,
    Guid? FacilityId,
    int Version,
    DateTime EffectiveFromUtc,
    DateTime? EffectiveToUtc,
    RateCardStatus Status,
    decimal? MinimumMonthlySpend,
    string Currency,
    string? Notes,
    IReadOnlyList<RateCardLineDto> Lines);

public sealed record RateCardDto(
    Guid Id,
    Guid ClientId,
    string RateCardCode,
    string Name,
    string? Description,
    string Currency,
    RateCardStatus Status,
    Guid? DefaultFacilityId,
    DateTime CreatedAt,
    DateTime? UpdatedAt,
    IReadOnlyList<RateCardScheduleDto> Schedules);

public sealed record EffectiveRateLineDto(
    RateCardScheduleDto Schedule,
    RateCardLineDto Line);

public sealed record RatingBatchResultDto(
    int TotalActivitiesFound,
    int SuccessfullyRatedCount,
    int SkippedCount,
    int MissingRateCount,
    decimal TotalRatedAmount,
    IReadOnlyList<Guid> RatedActivityIds,
    IReadOnlyList<MissingRateDetail> MissingRateDetails);

public sealed record StorageBillingRunResultDto(
    Guid SnapshotId,
    Guid ClientId,
    Guid FacilityId,
    DateOnly SnapshotDate,
    decimal TotalBillablePalletDays,
    decimal TotalBillableCartonDays,
    decimal TotalBillableCbmDays,
    decimal TotalStorageAmount,
    string Currency,
    IReadOnlyList<Guid> CreatedActivityIds,
    IReadOnlyList<string> AppliedChargesSummary);

public static class BillingApiMappings
{
    public static RateCardTierDto ToDto(RateCardTier tier) => new(
        tier.Id,
        tier.TierIndex,
        tier.TierMinQuantity,
        tier.TierMaxQuantity,
        tier.UnitPrice);

    public static RateCardLineDto ToDto(RateCardLine line) => new(
        line.Id,
        line.RateCardScheduleId,
        line.ActivityType,
        line.UnitOfMeasure,
        line.RateModel,
        line.TierModel,
        line.BaseRate,
        line.MinimumCharge,
        line.Tiers.OrderBy(t => t.TierIndex).Select(ToDto).ToList());

    public static RateCardScheduleDto ToDto(RateCardSchedule schedule) => new(
        schedule.Id,
        schedule.ClientId,
        schedule.RateCardId,
        schedule.FacilityId,
        schedule.Version,
        schedule.EffectiveFromUtc,
        schedule.EffectiveToUtc,
        schedule.Status,
        schedule.MinimumMonthlySpend,
        schedule.Currency,
        schedule.Notes,
        schedule.Lines.OrderBy(l => l.ActivityType).Select(ToDto).ToList());

    public static RateCardDto ToDto(RateCard rateCard) => new(
        rateCard.Id,
        rateCard.ClientId,
        rateCard.RateCardCode,
        rateCard.Name,
        rateCard.Description,
        rateCard.Currency,
        rateCard.Status,
        rateCard.DefaultFacilityId,
        rateCard.CreatedAt,
        rateCard.UpdatedAt,
        rateCard.Schedules.OrderByDescending(s => s.Version).Select(ToDto).ToList());

    public static BillableActivityDto ToDto(BillableActivity a) => new()
    {
        Id = a.Id,
        ClientId = a.ClientId,
        FacilityId = a.FacilityId,
        BillingPeriodId = a.BillingPeriodId,
        ActivityType = a.ActivityType,
        Status = a.Status,
        SourceType = a.SourceType,
        SourceId = a.SourceId,
        SourceReference = a.SourceReference,
        Quantity = a.Quantity,
        UnitOfMeasure = a.UnitOfMeasure,
        UnitPrice = a.UnitPrice,
        TotalAmount = a.TotalAmount,
        Currency = a.Currency,
        RateCardId = a.RateCardId,
        RateCardTierId = a.RateCardTierId,
        RateCardVersion = a.RateCardVersion,
        RatedAtUtc = a.RatedAtUtc,
        InvoiceId = a.InvoiceId,
        IdempotencyKey = a.IdempotencyKey,
        OccurredAtUtc = a.OccurredAtUtc,
        Description = a.Description
    };

    public static RatingBatchResultDto ToDto(RatingBatchResult r) => new(
        r.TotalActivitiesFound,
        r.SuccessfullyRatedCount,
        r.SkippedCount,
        r.MissingRateCount,
        r.TotalRatedAmount,
        r.RatedActivityIds,
        r.MissingRateDetails);

    public static StorageBillingRunResultDto ToDto(StorageBillingRunResult r) => new(
        r.SnapshotId,
        r.ClientId,
        r.FacilityId,
        r.SnapshotDate,
        r.TotalBillablePalletDays,
        r.TotalBillableCartonDays,
        r.TotalBillableCbmDays,
        r.TotalStorageAmount,
        r.Currency,
        r.CreatedActivities.Select(a => a.Id).ToList(),
        r.AppliedChargesSummary);
}
