namespace Warehouse3PL.Domain.Enums;

/// <summary>
/// Statutory administrative tier of a <see cref="Entities.Billing.TaxJurisdiction"/>.
/// </summary>
public enum TaxJurisdictionLevel
{
    National = 1,
    StateOrProvince = 2,
    Local = 3,
    SpecialEconomicZone = 4
}

/// <summary>
/// Configurable tax category for <see cref="Entities.Billing.TaxRateRule"/>.
/// </summary>
public enum TaxType
{
    VAT = 1,
    GST = 2,
    SalesTax = 3,
    WithholdingTax = 4,
    Excise = 5,
    ServiceTax = 6,
    Other = 99
}

/// <summary>
/// Tax exemption / zero-rating treatment applied by a rule or client tax profile.
/// </summary>
public enum TaxExemptionStatus
{
    Taxable = 1,
    ZeroRated = 2,
    Exempt = 3,
    ReverseCharge = 4
}

/// <summary>
/// Basis on which a <see cref="Entities.Billing.TaxRateRule"/> computes tax.
/// </summary>
public enum TaxCalculationBasis
{
    NetAmount = 1,
    GrossAmount = 2,
    PerUnit = 3
}
