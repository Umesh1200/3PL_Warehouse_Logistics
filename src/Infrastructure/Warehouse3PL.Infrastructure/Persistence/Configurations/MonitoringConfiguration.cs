using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Warehouse3PL.Domain.Entities.Analytics;

namespace Warehouse3PL.Infrastructure.Persistence.Configurations;

public sealed class MonitoringRuleConfiguration : IEntityTypeConfiguration<MonitoringRule>
{
    public void Configure(EntityTypeBuilder<MonitoringRule> b)
    {
        b.ToTable("monitoring_rules");
        b.HasKey(x => x.Id);
        b.Property(x => x.Name).HasMaxLength(150);
        b.Property(x => x.Threshold).HasPrecision(28, 8);
        b.Property(x => x.RuleVersion).HasDefaultValue(1);
        b.Property(x => x.Category).HasMaxLength(64).HasDefaultValue("Operational");
        b.Property(x => x.ThresholdUnit).HasMaxLength(32).HasDefaultValue("Units");
        b.Property(x => x.ThresholdCurrencyCode).HasMaxLength(10);
        b.Property(x => x.EvaluationWindowDays).HasDefaultValue(366);
        b.Property(x => x.CooldownMinutes).HasDefaultValue(0);
        b.Property(x => x.LastEvaluationStatus).HasMaxLength(48).HasDefaultValue("NotEvaluated");
        b.Property(x => x.LastEvaluationError).HasMaxLength(1000);
        b.HasIndex(x => new { x.ClientId, x.FacilityId, x.Enabled });
        b.HasAlternateKey(x => new { x.Id, x.ClientId, x.FacilityId });
    }
}

public sealed class MonitoringAlertConfiguration : IEntityTypeConfiguration<MonitoringAlert>
{
    public void Configure(EntityTypeBuilder<MonitoringAlert> b)
    {
        b.ToTable("monitoring_alerts");
        b.HasKey(x => x.Id);
        b.Property(x => x.EvidenceKey).HasMaxLength(100);
        b.Property(x => x.Explanation).HasMaxLength(1000);
        b.Property(x => x.ResolutionNotes).HasMaxLength(1000);
        b.Property(x => x.ObservedValue).HasPrecision(28, 8);
        b.Property(x => x.RuleVersionSnapshot).HasDefaultValue(1);
        b.Property(x => x.RuleNameSnapshot).HasMaxLength(150).HasDefaultValue("");
        b.Property(x => x.MetricSnapshot).HasMaxLength(64).HasDefaultValue("");
        b.Property(x => x.CategorySnapshot).HasMaxLength(64).HasDefaultValue("");
        b.Property(x => x.ComparisonSnapshot).HasMaxLength(32).HasDefaultValue("");
        b.Property(x => x.ThresholdSnapshot).HasPrecision(28, 8);
        b.Property(x => x.ThresholdUnitSnapshot).HasMaxLength(32).HasDefaultValue("");
        b.Property(x => x.CurrencyCodeSnapshot).HasMaxLength(10);
        b.Property(x => x.FxProvenanceSnapshot).HasMaxLength(256);
        b.Property(x => x.EvidenceAvailabilityStatus).HasMaxLength(32).HasDefaultValue("Authoritative");
        b.Property(x => x.AcknowledgeNotes).HasMaxLength(1000);
        b.Property(x => x.DismissReason).HasMaxLength(1000);
        b.Property(x => x.OccurrenceCount).HasDefaultValue(1);
        b.Property(x => x.OccurrenceNumber).HasDefaultValue(1);
        b.Property(x => x.IsActiveOccurrence).HasDefaultValue(true);
        b.Property(x => x.ObservationScope).HasMaxLength(32).HasDefaultValue("ClientFacility");
        // P756-F03: Partial unique index guarantees at most ONE active/acknowledged occurrence per (rule_id, evidence_key)
        // while preserving immutable historical Resolved/Dismissed occurrences!
        b.HasIndex(x => new { x.RuleId, x.EvidenceKey })
            .HasDatabaseName("ix_monitoring_alerts_active_occurrence")
            .IsUnique()
            .HasFilter("is_active_occurrence = true");
        b.HasIndex(x => new { x.RuleId, x.EvidenceKey, x.OccurrenceNumber }).IsUnique();
        b.HasIndex(x => new { x.ClientId, x.FacilityId, x.Status, x.Severity });
        b.Property<uint>("xmin").IsRowVersion();
        b.HasOne<MonitoringRule>()
            .WithMany()
            .HasForeignKey(x => new { x.RuleId, x.ClientId, x.FacilityId })
            .HasPrincipalKey(x => new { x.Id, x.ClientId, x.FacilityId })
            .OnDelete(DeleteBehavior.Restrict);
    }
}

public sealed class MonitoringAlertTransitionConfiguration : IEntityTypeConfiguration<MonitoringAlertTransition>
{
    public void Configure(EntityTypeBuilder<MonitoringAlertTransition> b)
    {
        b.ToTable("monitoring_alert_transitions");
        b.HasKey(x => x.Id);
        b.Property(x => x.FromStatus).HasMaxLength(32);
        b.Property(x => x.ToStatus).HasMaxLength(32).IsRequired();
        b.Property(x => x.Action).HasMaxLength(48).IsRequired();
        b.Property(x => x.ThresholdSnapshot).HasPrecision(28, 8);
        b.Property(x => x.ObservedValueSnapshot).HasPrecision(28, 8);
        b.Property(x => x.Notes).HasMaxLength(1000);
        b.HasIndex(x => new { x.AlertId, x.OccurredAtUtc });
        b.HasIndex(x => new { x.RuleId, x.OccurredAtUtc });
        b.HasOne<MonitoringAlert>()
            .WithMany()
            .HasForeignKey(x => x.AlertId)
            .OnDelete(DeleteBehavior.Restrict);
    }
}

public sealed class MonitoringEvaluationRunConfiguration : IEntityTypeConfiguration<MonitoringEvaluationRun>
{
    public void Configure(EntityTypeBuilder<MonitoringEvaluationRun> b)
    {
        b.ToTable("monitoring_evaluation_runs");
        b.HasKey(x => x.Id);
        b.Property(x => x.RuleNameSnapshot).HasMaxLength(150);
        b.Property(x => x.MetricSnapshot).HasMaxLength(64);
        b.Property(x => x.CategorySnapshot).HasMaxLength(64);
        b.Property(x => x.TriggerSource).HasMaxLength(32);
        b.Property(x => x.Outcome).HasMaxLength(48);
        b.Property(x => x.EvidenceBasis).HasMaxLength(1000);
        b.Property(x => x.ErrorMessage).HasMaxLength(1000);
        b.HasIndex(x => new { x.FacilityId, x.ClientId, x.StartedAtUtc });
        b.HasIndex(x => new { x.RuleId, x.StartedAtUtc });
        b.HasOne<MonitoringRule>()
            .WithMany()
            .HasForeignKey(x => new { x.RuleId, x.ClientId, x.FacilityId })
            .HasPrincipalKey(x => new { x.Id, x.ClientId, x.FacilityId })
            .OnDelete(DeleteBehavior.Restrict);
    }
}
