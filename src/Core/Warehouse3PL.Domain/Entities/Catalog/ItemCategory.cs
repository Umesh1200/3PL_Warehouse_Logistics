using Warehouse3PL.Domain.Common;

namespace Warehouse3PL.Domain.Entities.Catalog;

/// <summary>
/// Hierarchical product categories.
/// </summary>
public class ItemCategory : BaseEntity<int>
{
    public int? ParentCategoryId { get; set; }
    public string CategoryCode { get; set; } = string.Empty;
    public string NormalizedCategoryCode { get; set; } = string.Empty;
    public string CategoryName { get; set; } = string.Empty;
    public string NormalizedCategoryName { get; set; } = string.Empty;
    public string? Description { get; set; }
    public string? TaxCode { get; set; }
    public bool StorageAttributeFlag { get; set; } = false;
    public bool IsActive { get; set; } = true;
    public int ConfigRevision { get; set; } = 1;
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public Guid? CreatedBy { get; set; }
    public DateTime? UpdatedAt { get; set; }
    public Guid? UpdatedBy { get; set; }

    // Navigations
    public ItemCategory? ParentCategory { get; set; }
    public ICollection<ItemCategory> ChildCategories { get; set; } = [];
    public ICollection<ItemCategoryMapping> CategoryMappings { get; set; } = [];

    public static string NormalizeCode(string code) => code.Trim().ToUpperInvariant();
}

