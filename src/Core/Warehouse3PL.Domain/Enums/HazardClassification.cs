namespace Warehouse3PL.Domain.Enums;

/// <summary>
/// Structured hazardous materials classification for catalog items.
/// </summary>
public enum HazardClassification
{
    None = 0,
    Flammable = 1,
    Corrosive = 2,
    Toxic = 3,
    Oxidizer = 4,
    Explosive = 5,
    Radioactive = 6,
    CompressedGas = 7,
    Biohazard = 8,
    LithiumBattery = 9,
    EnvironmentalHazard = 10
}
