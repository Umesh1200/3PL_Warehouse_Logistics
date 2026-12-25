using Warehouse3PL.Domain.Common;
using Warehouse3PL.Domain.Enums;

namespace Warehouse3PL.Domain.Entities.Catalog;

/// <summary>
/// Barcodes mapped to a SKU (UPC, EAN-13, GS1-128, etc.).
/// </summary>
public class ItemBarcode : BaseEntity<Guid>
{
    public Guid ClientId { get; set; }
    public Guid ItemId { get; set; }
    public string BarcodeValue { get; set; } = string.Empty;
    public string NormalizedBarcodeValue { get; set; } = string.Empty;
    public BarcodeSymbology Symbology { get; set; } = BarcodeSymbology.EAN_13;
    public Guid? PackagingUnitId { get; set; }
    public bool IsPrimary { get; set; } = false;
    public bool IsActive { get; set; } = true;
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public Guid? CreatedBy { get; set; }
    public DateTime? UpdatedAt { get; set; }
    public Guid? UpdatedBy { get; set; }

    // Navigation
    public Item Item { get; set; } = null!;
    public PackagingUnit? PackagingUnit { get; set; }

    public ItemBarcode()
    {
        Id = Guid.NewGuid();
    }

    public static string NormalizeValue(string value) => value.Trim().ToUpperInvariant();
}

