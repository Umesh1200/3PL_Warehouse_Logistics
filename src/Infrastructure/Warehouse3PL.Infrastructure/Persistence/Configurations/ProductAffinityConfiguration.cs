using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Warehouse3PL.Domain.Entities.Analytics;

namespace Warehouse3PL.Infrastructure.Persistence.Configurations;

public class ProductAffinityPolicyConfiguration : IEntityTypeConfiguration<ProductAffinityPolicy>
{
    public void Configure(EntityTypeBuilder<ProductAffinityPolicy> builder)
    {
        builder.ToTable("product_affinity_policies");

        builder.HasKey(p => p.Id);
        builder.Property(p => p.Id)
            .HasColumnName("policy_id")
            .ValueGeneratedNever();

        builder.Property(p => p.FacilityId)
            .HasColumnName("facility_id")
            .IsRequired(false);

        builder.Property(p => p.ClientId)
            .HasColumnName("client_id")
            .IsRequired(false);

        builder.Property(p => p.PolicyScope)
            .HasColumnName("policy_scope")
            .HasConversion<string>()
            .HasMaxLength(32)
            .HasDefaultValue(Warehouse3PL.Domain.Enums.PolicyScope.FacilityDefault)
            .IsRequired();

        builder.ToTable(t => t.HasCheckConstraint(
            "ck_product_affinity_policies_scope_client",
            "(policy_scope = 'FacilityDefault' AND client_id IS NULL) OR (policy_scope = 'ClientOverride' AND client_id IS NOT NULL)"));

        builder.Property(p => p.Name)
            .HasColumnName("name")
            .HasMaxLength(150)
            .IsRequired();

        builder.Property(p => p.Description)
            .HasColumnName("description")
            .HasMaxLength(500)
            .IsRequired(false);

        builder.Property(p => p.MinSupport)
            .HasPrecision(8, 4);

        builder.Property(p => p.MinConfidence)
            .HasPrecision(8, 4);

        builder.Property(p => p.MinLift)
            .HasPrecision(8, 4);

        builder.Property(p => p.MinClusterLift)
            .HasPrecision(8, 4);

        builder.Property(p => p.WeightProductAffinity)
            .HasPrecision(5, 4);

        builder.Property(p => p.AlphaFdr)
            .HasColumnName("alpha_fdr")
            .HasPrecision(6, 4)
            .IsRequired(false);

        builder.HasIndex(p => new { p.FacilityId, p.ClientId, p.IsActive });
    }
}

public class ProductAffinityPairConfiguration : IEntityTypeConfiguration<ProductAffinityPair>
{
    public void Configure(EntityTypeBuilder<ProductAffinityPair> builder)
    {
        builder.ToTable("product_affinity_pairs");

        builder.HasKey(p => p.Id);
        builder.Property(p => p.Id)
            .HasColumnName("pair_id")
            .ValueGeneratedNever();

        builder.Property(p => p.ItemASku)
            .HasMaxLength(100)
            .IsRequired();

        builder.Property(p => p.ItemBSku)
            .HasMaxLength(100)
            .IsRequired();

        builder.Property(p => p.Support)
            .HasPrecision(8, 4);

        builder.Property(p => p.ItemASupport)
            .HasPrecision(8, 4);

        builder.Property(p => p.ItemBSupport)
            .HasPrecision(8, 4);

        builder.Property(p => p.ConfidenceAtoB)
            .HasPrecision(8, 4);

        builder.Property(p => p.ConfidenceBtoA)
            .HasPrecision(8, 4);

        builder.Property(p => p.MaxConfidence)
            .HasPrecision(8, 4);

        builder.Property(p => p.KulczynskiMeasure)
            .HasPrecision(8, 4);

        builder.Property(p => p.Lift)
            .HasPrecision(10, 4);

        builder.Property(p => p.ChiSquareStatistic)
            .HasPrecision(12, 4);

        builder.Property(p => p.MinExpectedCellFrequency)
            .HasPrecision(12, 4);

        builder.Property(p => p.PValue)
            .HasPrecision(10, 6);

        builder.HasIndex(p => new { p.FacilityId, p.ClientId, p.ItemAId, p.ItemBId });
        builder.HasIndex(p => new { p.FacilityId, p.ClientId, p.IsStatisticallySignificant, p.Lift });
    }
}

public class ProductAffinityClusterConfiguration : IEntityTypeConfiguration<ProductAffinityCluster>
{
    public void Configure(EntityTypeBuilder<ProductAffinityCluster> builder)
    {
        builder.ToTable("product_affinity_clusters");

        builder.HasKey(c => c.Id);
        builder.Property(c => c.Id)
            .HasColumnName("cluster_id")
            .ValueGeneratedNever();

        builder.Property(c => c.ClusterCode)
            .HasMaxLength(50)
            .IsRequired();

        builder.Property(c => c.PrimaryAnchorSku)
            .HasMaxLength(100)
            .IsRequired();

        builder.Property(c => c.AverageLift)
            .HasPrecision(10, 4);

        builder.Property(c => c.MaxLift)
            .HasPrecision(10, 4);

        builder.HasMany(c => c.Members)
            .WithOne(m => m.Cluster)
            .HasForeignKey(m => m.ClusterId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasIndex(c => new { c.FacilityId, c.ClientId, c.ClusterCode });
    }
}

public class ProductAffinityClusterMemberConfiguration : IEntityTypeConfiguration<ProductAffinityClusterMember>
{
    public void Configure(EntityTypeBuilder<ProductAffinityClusterMember> builder)
    {
        builder.ToTable("product_affinity_cluster_members");

        builder.HasKey(m => m.Id);
        builder.Property(m => m.Id)
            .HasColumnName("member_id")
            .ValueGeneratedNever();

        builder.Property(m => m.Sku)
            .HasMaxLength(100)
            .IsRequired();

        builder.Property(m => m.AverageWithinClusterLift)
            .HasPrecision(10, 4);

        builder.HasIndex(m => new { m.ClusterId, m.ItemId });
        builder.HasIndex(m => m.ItemId);
    }
}

public class ProductAffinityMiningRunConfiguration : IEntityTypeConfiguration<ProductAffinityMiningRun>
{
    public void Configure(EntityTypeBuilder<ProductAffinityMiningRun> builder)
    {
        builder.ToTable("product_affinity_mining_runs");

        builder.HasKey(r => r.Id);
        builder.Property(r => r.Id)
            .HasColumnName("run_id")
            .ValueGeneratedNever();

        builder.Property(r => r.MiningBatchId).HasColumnName("mining_batch_id").IsRequired();
        builder.Property(r => r.FacilityId).HasColumnName("facility_id").IsRequired();
        builder.Property(r => r.ClientId).HasColumnName("client_id").IsRequired();
        builder.Property(r => r.PolicyId).HasColumnName("policy_id").IsRequired(false);
        builder.Property(r => r.PolicyName).HasColumnName("policy_name").HasMaxLength(128).IsRequired();
        builder.Property(r => r.PolicyVersion).HasColumnName("policy_version").IsRequired();

        builder.Property(r => r.WindowStartUtc).HasColumnName("window_start_utc").IsRequired();
        builder.Property(r => r.WindowEndUtc).HasColumnName("window_end_utc").IsRequired();
        builder.Property(r => r.AnalysisWindowDays).HasColumnName("analysis_window_days").IsRequired();

        builder.Property(r => r.EffectiveAlphaFdr).HasColumnName("effective_alpha_fdr").HasPrecision(6, 4).IsRequired();
        builder.Property(r => r.MinOrderCount).HasColumnName("min_order_count").IsRequired();
        builder.Property(r => r.MinCoOccurrenceCount).HasColumnName("min_co_occurrence_count").IsRequired();
        builder.Property(r => r.MinSupport).HasColumnName("min_support").HasPrecision(8, 6).IsRequired();
        builder.Property(r => r.MinConfidence).HasColumnName("min_confidence").HasPrecision(8, 6).IsRequired();
        builder.Property(r => r.MinLift).HasColumnName("min_lift").HasPrecision(10, 4).IsRequired();
        builder.Property(r => r.MinClusterLift).HasColumnName("min_cluster_lift").HasPrecision(10, 4).IsRequired();
        builder.Property(r => r.MaxClusterSize).HasColumnName("max_cluster_size").IsRequired();

        builder.Property(r => r.TotalQualifyingOrders).HasColumnName("total_qualifying_orders").IsRequired();
        builder.Property(r => r.CandidatePairsEvaluated).HasColumnName("candidate_pairs_evaluated").IsRequired();
        builder.Property(r => r.SignificantPairsCount).HasColumnName("significant_pairs_count").IsRequired();
        builder.Property(r => r.ClustersFormedCount).HasColumnName("clusters_formed_count").IsRequired();

        builder.Property(r => r.OutcomeStatus).HasColumnName("outcome_status").HasMaxLength(32).IsRequired();
        builder.Property(r => r.OutcomeReason).HasColumnName("outcome_reason").HasMaxLength(500).IsRequired(false);
        builder.Property(r => r.MethodologyNote).HasColumnName("methodology_note").HasMaxLength(500).IsRequired();
        builder.Property(r => r.CalculatedAtUtc).HasColumnName("calculated_at_utc").IsRequired();
        builder.Property(r => r.IsPersistedAsActive).HasColumnName("is_persisted_as_active").IsRequired();

        builder.HasIndex(r => new { r.FacilityId, r.ClientId, r.CalculatedAtUtc });
        builder.HasIndex(r => new { r.FacilityId, r.ClientId, r.IsPersistedAsActive, r.CalculatedAtUtc });
    }
}
