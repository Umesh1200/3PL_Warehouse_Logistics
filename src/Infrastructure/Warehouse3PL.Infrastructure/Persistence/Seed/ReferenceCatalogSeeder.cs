using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Warehouse3PL.Application.Common.Models;
using Warehouse3PL.Domain.Entities.Reference;
using Warehouse3PL.Domain.Entities.Transportation;
using Warehouse3PL.Domain.Enums;

namespace Warehouse3PL.Infrastructure.Persistence.Seed;

/// <summary>
/// Authoritative, idempotent reference data and Draft-only statutory policy seeder for MDM-1.1.
/// Safe to invoke on empty databases or repeatedly on existing databases without overwriting approved policies.
/// </summary>
public static class ReferenceCatalogSeeder
{
    public const string PendingNoticeMarker = "PENDING_VERIFIED_STATUTORY_NOTICE_REVIEW";

    public static async Task SeedAsync(ApplicationDbContext db, CancellationToken cancellationToken = default, bool nepalOnly = false)
    {
        await SeedCountryProfilesAsync(db, cancellationToken, nepalOnly);
        await SeedTimeZonesAsync(db, cancellationToken, nepalOnly);
        await SeedAdministrativeDivisionsAsync(db, cancellationToken, nepalOnly);
        await SeedDraftCompliancePoliciesAsync(db, cancellationToken);

        bool hasMdm13Schema = !db.Database.IsRelational();
        bool hasMdm14Schema = !db.Database.IsRelational();
        bool hasMdm16Schema = !db.Database.IsRelational();
        bool hasMdm41Schema = !db.Database.IsRelational();
        if (db.Database.IsRelational())
        {
            var applied = await db.Database.GetAppliedMigrationsAsync(cancellationToken);
            var appliedList = applied.ToList();
            hasMdm13Schema = appliedList.Any(m => m.Contains("MDM1_3", StringComparison.OrdinalIgnoreCase));
            hasMdm14Schema = appliedList.Any(m => m.Contains("MDM1_4", StringComparison.OrdinalIgnoreCase));
            hasMdm16Schema = appliedList.Any(m => m.Contains("MDM1_6", StringComparison.OrdinalIgnoreCase));
            hasMdm41Schema = appliedList.Any(m => m.Contains("MDM4_1", StringComparison.OrdinalIgnoreCase));
        }

        if (hasMdm13Schema)
        {
            await SeedCurrenciesAsync(db, cancellationToken, nepalOnly);
            await SeedUomDefinitionsAsync(db, cancellationToken);
            await SeedUomConversionsAsync(db, cancellationToken);
        }

        if (hasMdm14Schema)
        {
            await SeedBikramSambatCalendarAsync(db, cancellationToken);
            await SeedBaselineHolidaysAsync(db, cancellationToken, nepalOnly);
        }

        if (hasMdm16Schema)
        {
            await SeedCountryNormalizationAliasesAsync(db, cancellationToken);
        }

        if (hasMdm41Schema)
        {
            await SeedDefaultCarrierMastersAsync(db, cancellationToken, nepalOnly);
        }
    }

    public static Guid CreateDeterministicGuid(string key)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes($"NEXUS3PL:MDM11:{key}"));
        Span<byte> guidBytes = stackalloc byte[16];
        hash.AsSpan(0, 16).CopyTo(guidBytes);
        return new Guid(guidBytes);
    }

    private static async Task SeedCountryProfilesAsync(ApplicationDbContext db, CancellationToken cancellationToken, bool nepalOnly)
    {
        var profiles = new[]
        {
            CountryProfile.Create(
                countryCode: "US",
                isoAlpha3Code: "USA",
                numericCode: "840",
                name: "United States",
                defaultCurrencyCode: "USD",
                primaryTimeZoneId: "America/Chicago",
                addressSchemaType: AddressSchemaType.UsStateZip,
                postalCodeRegex: @"^\d{5}(-\d{4})?$",
                legacyPostalCodeRegex: null,
                primaryCalendarSystem: PrimaryCalendarSystem.Gregorian,
                fiscalCalendarSystem: FiscalCalendarSystem.Gregorian,
                defaultFiscalYearStartMonth: 1,
                seedVersion: 1),
            CountryProfile.Create(
                countryCode: "NP",
                isoAlpha3Code: "NPL",
                numericCode: "524",
                name: "Nepal",
                defaultCurrencyCode: "NPR",
                primaryTimeZoneId: "Asia/Kathmandu",
                addressSchemaType: AddressSchemaType.NepalProvinceDistrictPalika,
                postalCodeRegex: @"^\d{5}(\d{2})?$",
                legacyPostalCodeRegex: @"^\d{5}$",
                primaryCalendarSystem: PrimaryCalendarSystem.BikramSambatDual,
                fiscalCalendarSystem: FiscalCalendarSystem.BikramSambat,
                defaultFiscalYearStartMonth: 4, // BS month 4 = Shrawan (distinct from Gregorian April)
                seedVersion: 1)
        }
        .Where(p => !nepalOnly || string.Equals(p.CountryCode, "NP", StringComparison.OrdinalIgnoreCase))
        .ToArray();

        var existingCodes = await db.CountryProfiles
            .AsNoTracking()
            .Select(c => c.CountryCode)
            .ToListAsync(cancellationToken);
        var existingSet = existingCodes.ToHashSet(StringComparer.OrdinalIgnoreCase);

        foreach (var profile in profiles)
        {
            if (!existingSet.Contains(profile.CountryCode))
            {
                db.CountryProfiles.Add(profile);
            }
        }

        await db.SaveChangesAsync(cancellationToken);
    }

    private static async Task SeedTimeZonesAsync(ApplicationDbContext db, CancellationToken cancellationToken, bool nepalOnly)
    {
        var zones = new[]
        {
            new TimeZoneProfile { TimeZoneId = "UTC", DisplayName = "Coordinated Universal Time", ObservesDst = false, CountryCode = null, IsActive = true },
            new TimeZoneProfile { TimeZoneId = "Asia/Kathmandu", DisplayName = "Nepal Time (Asia/Kathmandu)", ObservesDst = false, CountryCode = "NP", IsActive = true },
            new TimeZoneProfile { TimeZoneId = "America/New_York", DisplayName = "Eastern Time (US)", ObservesDst = true, CountryCode = "US", IsActive = true },
            new TimeZoneProfile { TimeZoneId = "America/Chicago", DisplayName = "Central Time (US)", ObservesDst = true, CountryCode = "US", IsActive = true },
            new TimeZoneProfile { TimeZoneId = "America/Denver", DisplayName = "Mountain Time (US)", ObservesDst = true, CountryCode = "US", IsActive = true },
            new TimeZoneProfile { TimeZoneId = "America/Phoenix", DisplayName = "Mountain Standard Time - Arizona (US)", ObservesDst = false, CountryCode = "US", IsActive = true },
            new TimeZoneProfile { TimeZoneId = "America/Los_Angeles", DisplayName = "Pacific Time (US)", ObservesDst = true, CountryCode = "US", IsActive = true },
            new TimeZoneProfile { TimeZoneId = "America/Anchorage", DisplayName = "Alaska Time (US)", ObservesDst = true, CountryCode = "US", IsActive = true },
            new TimeZoneProfile { TimeZoneId = "Pacific/Honolulu", DisplayName = "Hawaii-Aleutian Standard Time (US)", ObservesDst = false, CountryCode = "US", IsActive = true }
        }
        .Where(tz => !nepalOnly || tz.CountryCode == null || string.Equals(tz.CountryCode, "NP", StringComparison.OrdinalIgnoreCase))
        .ToArray();

        var existingIds = await db.TimeZoneProfiles
            .AsNoTracking()
            .Select(tz => tz.TimeZoneId)
            .ToListAsync(cancellationToken);
        var existingSet = existingIds.ToHashSet(StringComparer.Ordinal);

        foreach (var tz in zones)
        {
            if (!existingSet.Contains(tz.TimeZoneId))
            {
                db.TimeZoneProfiles.Add(tz);
            }
        }

        await db.SaveChangesAsync(cancellationToken);
    }

    private static async Task SeedAdministrativeDivisionsAsync(ApplicationDbContext db, CancellationToken cancellationToken, bool nepalOnly)
    {
        var usStates = new (string Code, string Name)[]
        {
            ("AL", "Alabama"), ("AK", "Alaska"), ("AZ", "Arizona"), ("AR", "Arkansas"),
            ("CA", "California"), ("CO", "Colorado"), ("CT", "Connecticut"), ("DE", "Delaware"),
            ("DC", "District of Columbia"), ("FL", "Florida"), ("GA", "Georgia"), ("HI", "Hawaii"),
            ("ID", "Idaho"), ("IL", "Illinois"), ("IN", "Indiana"), ("IA", "Iowa"),
            ("KS", "Kansas"), ("KY", "Kentucky"), ("LA", "Louisiana"), ("ME", "Maine"),
            ("MD", "Maryland"), ("MA", "Massachusetts"), ("MI", "Michigan"), ("MN", "Minnesota"),
            ("MS", "Mississippi"), ("MO", "Missouri"), ("MT", "Montana"), ("NE", "Nebraska"),
            ("NV", "Nevada"), ("NH", "New Hampshire"), ("NJ", "New Jersey"), ("NM", "New Mexico"),
            ("NY", "New York"), ("NC", "North Carolina"), ("ND", "North Dakota"), ("OH", "Ohio"),
            ("OK", "Oklahoma"), ("OR", "Oregon"), ("PA", "Pennsylvania"), ("RI", "Rhode Island"),
            ("SC", "South Carolina"), ("SD", "South Dakota"), ("TN", "Tennessee"), ("TX", "Texas"),
            ("UT", "Utah"), ("VT", "Vermont"), ("VA", "Virginia"), ("WA", "Washington"),
            ("WV", "West Virginia"), ("WI", "Wisconsin"), ("WY", "Wyoming")
        };

        var npProvinces = new (string Code, string IsoCode, string Name, string LocalName)[]
        {
            ("P1", "NP-P1", "Koshi", "कोशी"),
            ("P2", "NP-P2", "Madhesh", "मधेश"),
            ("P3", "NP-P3", "Bagmati", "बागमती"),
            ("P4", "NP-P4", "Gandaki", "गण्डकी"),
            ("P5", "NP-P5", "Lumbini", "लुम्बिनी"),
            ("P6", "NP-P6", "Karnali", "कर्णाली"),
            ("P7", "NP-P7", "Sudurpashchim", "सुदूरपश्चिम")
        };

        var desired = new List<AdministrativeDivision>();

        if (!nepalOnly)
        {
            foreach (var (code, name) in usStates)
            {
                desired.Add(new AdministrativeDivision
                {
                    Id = CreateDeterministicGuid($"DIV:US:STATE:{code}"),
                    CountryCode = "US",
                    ParentDivisionId = null,
                    DivisionLevel = AdministrativeDivisionLevel.State,
                    IsoCode = $"US-{code}",
                    Code = code,
                    Name = name,
                    IsActive = true
                });
            }
        }

        foreach (var (code, isoCode, name, localName) in npProvinces)
        {
            desired.Add(new AdministrativeDivision
            {
                Id = CreateDeterministicGuid($"DIV:NP:PROVINCE:{code}"),
                CountryCode = "NP",
                ParentDivisionId = null,
                DivisionLevel = AdministrativeDivisionLevel.Province,
                IsoCode = isoCode,
                Code = code,
                Name = name,
                LocalName = localName,
                IsActive = true
            });
        }

        // Representative Nepal Province -> District -> Palika hierarchy entries
        var bagmatiId = CreateDeterministicGuid("DIV:NP:PROVINCE:P3");
        var gandakiId = CreateDeterministicGuid("DIV:NP:PROVINCE:P4");
        var koshiId = CreateDeterministicGuid("DIV:NP:PROVINCE:P1");

        var kathmanduDistrictId = CreateDeterministicGuid("DIV:NP:DISTRICT:KTM");
        var lalitpurDistrictId = CreateDeterministicGuid("DIV:NP:DISTRICT:LAL");
        var bhaktapurDistrictId = CreateDeterministicGuid("DIV:NP:DISTRICT:BKT");
        var kaskiDistrictId = CreateDeterministicGuid("DIV:NP:DISTRICT:KAS");
        var morangDistrictId = CreateDeterministicGuid("DIV:NP:DISTRICT:MOR");

        desired.AddRange(
        [
            new AdministrativeDivision
            {
                Id = kathmanduDistrictId, CountryCode = "NP", ParentDivisionId = bagmatiId,
                DivisionLevel = AdministrativeDivisionLevel.District, Code = "KTM", Name = "Kathmandu", LocalName = "काठमाडौं", PostalPrefix = "446", IsActive = true
            },
            new AdministrativeDivision
            {
                Id = lalitpurDistrictId, CountryCode = "NP", ParentDivisionId = bagmatiId,
                DivisionLevel = AdministrativeDivisionLevel.District, Code = "LAL", Name = "Lalitpur", LocalName = "ललितपुर", PostalPrefix = "447", IsActive = true
            },
            new AdministrativeDivision
            {
                Id = bhaktapurDistrictId, CountryCode = "NP", ParentDivisionId = bagmatiId,
                DivisionLevel = AdministrativeDivisionLevel.District, Code = "BKT", Name = "Bhaktapur", LocalName = "भक्तपुर", PostalPrefix = "448", IsActive = true
            },
            new AdministrativeDivision
            {
                Id = kaskiDistrictId, CountryCode = "NP", ParentDivisionId = gandakiId,
                DivisionLevel = AdministrativeDivisionLevel.District, Code = "KAS", Name = "Kaski", LocalName = "कास्की", PostalPrefix = "337", IsActive = true
            },
            new AdministrativeDivision
            {
                Id = morangDistrictId, CountryCode = "NP", ParentDivisionId = koshiId,
                DivisionLevel = AdministrativeDivisionLevel.District, Code = "MOR", Name = "Morang", LocalName = "मोरङ", PostalPrefix = "566", IsActive = true
            },
            new AdministrativeDivision
            {
                Id = CreateDeterministicGuid("DIV:NP:PALIKA:KTM-KMC"), CountryCode = "NP", ParentDivisionId = kathmanduDistrictId,
                DivisionLevel = AdministrativeDivisionLevel.LocalLevelPalika, Code = "KTM-KMC", Name = "Kathmandu Metropolitan City", LocalName = "काठमाडौं महानगरपालिका", PostalPrefix = "44600", IsActive = true
            },
            new AdministrativeDivision
            {
                Id = CreateDeterministicGuid("DIV:NP:PALIKA:LAL-LMC"), CountryCode = "NP", ParentDivisionId = lalitpurDistrictId,
                DivisionLevel = AdministrativeDivisionLevel.LocalLevelPalika, Code = "LAL-LMC", Name = "Lalitpur Metropolitan City", LocalName = "ललितपुर महानगरपालिका", PostalPrefix = "44700", IsActive = true
            },
            new AdministrativeDivision
            {
                Id = CreateDeterministicGuid("DIV:NP:PALIKA:KAS-PMC"), CountryCode = "NP", ParentDivisionId = kaskiDistrictId,
                DivisionLevel = AdministrativeDivisionLevel.LocalLevelPalika, Code = "KAS-PMC", Name = "Pokhara Metropolitan City", LocalName = "पोखरा महानगरपालिका", PostalPrefix = "33700", IsActive = true
            },
            new AdministrativeDivision
            {
                Id = CreateDeterministicGuid("DIV:NP:PALIKA:MOR-BMC"), CountryCode = "NP", ParentDivisionId = morangDistrictId,
                DivisionLevel = AdministrativeDivisionLevel.LocalLevelPalika, Code = "MOR-BMC", Name = "Biratnagar Metropolitan City", LocalName = "विराटनगर महानगरपालिका", PostalPrefix = "56613", IsActive = true
            }
        ]);

        var existingKeys = await db.AdministrativeDivisions
            .AsNoTracking()
            .Select(d => new { d.CountryCode, d.DivisionLevel, d.Code })
            .ToListAsync(cancellationToken);

        var keySet = existingKeys
            .Select(k => $"{k.CountryCode}|{k.DivisionLevel}|{k.Code}")
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        foreach (var division in desired)
        {
            var key = $"{division.CountryCode}|{division.DivisionLevel}|{division.Code}";
            if (!keySet.Contains(key))
            {
                db.AdministrativeDivisions.Add(division);
            }
        }

        await db.SaveChangesAsync(cancellationToken);
    }

    private static async Task SeedDraftCompliancePoliciesAsync(ApplicationDbContext db, CancellationToken cancellationToken)
    {
        var effectiveFrom = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

        var vctsPredicate = JsonSerializer.Serialize(new ComplianceApplicabilityPredicate
        {
            RequiredBusinessClassifications = ["B2BWholesale", "ImporterDistributor"],
            RequiredOrderCategories = ["CommercialWholesaleDispatch", "CrossDistrictTransfer"],
            RequiredCargoClasses = ["CommercialGoods"],
            TreatUnlistedValuesAsIndeterminate = true,
            Notes = "Draft baseline predicate requiring verified DRI statutory notice review before publication."
        }, new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase });

        var cbmsPredicate = JsonSerializer.Serialize(new ComplianceApplicabilityPredicate
        {
            RequiresTaxpayerMandateFlag = true,
            TreatUnlistedValuesAsIndeterminate = true,
            Notes = "Draft baseline predicate conditioned on taxpayer CBMS mandate flag; non-enforcing until approved."
        }, new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase });

        var vatPredicate = JsonSerializer.Serialize(new ComplianceApplicabilityPredicate
        {
            RequiresTaxpayerMandateFlag = true,
            TreatUnlistedValuesAsIndeterminate = true,
            Notes = "Draft Nepal VAT standard policy template; non-enforcing until verified Staff approval."
        }, new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase });

        // MDM11-D01: All seeded regulatory policies MUST initialize strictly as Draft & IsActive = false.
        // OfficialNoticeCitation contains PendingNoticeMarker so accidental bare approval without
        // validated statutory citation & evidence attestation fails closed.
        var drafts = new[]
        {
            CountryCompliancePolicy.CreateDraft(
                countryCode: "NP",
                policyCode: "NP-DRI-VCTS",
                version: 1,
                title: "Nepal DRI Vehicle and Consignment Tracking System (VCTS)",
                statutorySourceRef: "Revenue Leakage (Investigation and Control) Act & DRI VCTS Directive",
                officialNoticeCitation: PendingNoticeMarker,
                applicabilityPredicateJson: vctsPredicate,
                enforcementMode: ComplianceEnforcementMode.ConditionalRequired,
                effectiveFromUtc: effectiveFrom,
                effectiveToUtc: null,
                id: CreateDeterministicGuid("POLICY:NP:NP-DRI-VCTS:V1")),
            CountryCompliancePolicy.CreateDraft(
                countryCode: "NP",
                policyCode: "NP-IRD-CBMS",
                version: 1,
                title: "Nepal IRD Central Billing Monitoring System (CBMS)",
                statutorySourceRef: "Inland Revenue Department Electronic Billing Directive",
                officialNoticeCitation: PendingNoticeMarker,
                applicabilityPredicateJson: cbmsPredicate,
                enforcementMode: ComplianceEnforcementMode.ConditionalRequired,
                effectiveFromUtc: effectiveFrom,
                effectiveToUtc: null,
                id: CreateDeterministicGuid("POLICY:NP:NP-IRD-CBMS:V1")),
            CountryCompliancePolicy.CreateDraft(
                countryCode: "NP",
                policyCode: "NP-IRD-VAT",
                version: 1,
                title: "Nepal Value Added Tax (VAT) Statutory Invoicing Policy",
                statutorySourceRef: "Value Added Tax Act, 2052 (Nepal)",
                officialNoticeCitation: PendingNoticeMarker,
                applicabilityPredicateJson: vatPredicate,
                enforcementMode: ComplianceEnforcementMode.ConditionalRequired,
                effectiveFromUtc: effectiveFrom,
                effectiveToUtc: null,
                id: CreateDeterministicGuid("POLICY:NP:NP-IRD-VAT:V1"))
        };

        var existingVersions = await db.CountryCompliancePolicies
            .AsNoTracking()
            .Select(p => new { p.CountryCode, p.PolicyCode, p.Version })
            .ToListAsync(cancellationToken);

        var versionSet = existingVersions
            .Select(v => $"{v.CountryCode}|{v.PolicyCode}|{v.Version}")
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        foreach (var draft in drafts)
        {
            var key = $"{draft.CountryCode}|{draft.PolicyCode}|{draft.Version}";
            if (!versionSet.Contains(key))
            {
                db.CountryCompliancePolicies.Add(draft);
            }
        }

        await db.SaveChangesAsync(cancellationToken);
    }

    private static async Task SeedCurrenciesAsync(ApplicationDbContext db, CancellationToken cancellationToken, bool nepalOnly)
    {
        var desired = new[]
        {
            CurrencyMaster.Create("USD", "840", "US Dollar", "$", 2, symbolBeforeAmount: true),
            CurrencyMaster.Create("NPR", "524", "Nepalese Rupee", "रू", 2, symbolBeforeAmount: true),
            CurrencyMaster.Create("INR", "356", "Indian Rupee", "₹", 2, symbolBeforeAmount: true),
            CurrencyMaster.Create("EUR", "978", "Euro", "€", 2, symbolBeforeAmount: true),
            CurrencyMaster.Create("GBP", "826", "Pound Sterling", "£", 2, symbolBeforeAmount: true),
            CurrencyMaster.Create("CAD", "124", "Canadian Dollar", "CA$", 2, symbolBeforeAmount: true),
            CurrencyMaster.Create("AUD", "036", "Australian Dollar", "A$", 2, symbolBeforeAmount: true),
            CurrencyMaster.Create("JPY", "392", "Japanese Yen", "¥", 0, symbolBeforeAmount: true),
            CurrencyMaster.Create("KWD", "414", "Kuwaiti Dinar", "KWD", 3, symbolBeforeAmount: true),
            CurrencyMaster.Create("SGD", "702", "Singapore Dollar", "S$", 2, symbolBeforeAmount: true),
            CurrencyMaster.Create("CNY", "156", "Yuan Renminbi", "CN¥", 2, symbolBeforeAmount: true),
            CurrencyMaster.Create("AED", "784", "UAE Dirham", "AED", 2, symbolBeforeAmount: true)
        }
        .Where(c => !nepalOnly || string.Equals(c.CurrencyCode, "NPR", StringComparison.OrdinalIgnoreCase))
        .ToArray();

        var existingCodes = (await db.Currencies
            .AsNoTracking()
            .Select(c => c.CurrencyCode)
            .ToListAsync(cancellationToken))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        foreach (var currency in desired)
        {
            if (!existingCodes.Contains(currency.CurrencyCode))
            {
                db.Currencies.Add(currency);
            }
        }

        await db.SaveChangesAsync(cancellationToken);
    }

    private static async Task SeedUomDefinitionsAsync(ApplicationDbContext db, CancellationToken cancellationToken)
    {
        var desired = new[]
        {
            // Mass (canonical base: KG matching canonical WeightKg)
            new UomDefinition { UomCode = "KG", UneceRec20Code = "KGM", Name = "Kilogram", Dimension = UomDimension.Mass, SystemOfMeasure = UomSystemOfMeasure.SI, IsCanonicalBase = true, RoundingPrecision = 4, IsActive = true },
            new UomDefinition { UomCode = "G", UneceRec20Code = "GRM", Name = "Gram", Dimension = UomDimension.Mass, SystemOfMeasure = UomSystemOfMeasure.SI, IsCanonicalBase = false, RoundingPrecision = 4, IsActive = true },
            new UomDefinition { UomCode = "LB", UneceRec20Code = "LBR", Name = "Pound", Dimension = UomDimension.Mass, SystemOfMeasure = UomSystemOfMeasure.Imperial, IsCanonicalBase = false, RoundingPrecision = 4, IsActive = true },
            new UomDefinition { UomCode = "OZ", UneceRec20Code = "ONZ", Name = "Ounce", Dimension = UomDimension.Mass, SystemOfMeasure = UomSystemOfMeasure.Imperial, IsCanonicalBase = false, RoundingPrecision = 4, IsActive = true },

            // Length (canonical base: CM matching canonical LengthCm/WidthCm/HeightCm)
            new UomDefinition { UomCode = "CM", UneceRec20Code = "CMT", Name = "Centimetre", Dimension = UomDimension.Length, SystemOfMeasure = UomSystemOfMeasure.SI, IsCanonicalBase = true, RoundingPrecision = 4, IsActive = true },
            new UomDefinition { UomCode = "M", UneceRec20Code = "MTR", Name = "Metre", Dimension = UomDimension.Length, SystemOfMeasure = UomSystemOfMeasure.SI, IsCanonicalBase = false, RoundingPrecision = 4, IsActive = true },
            new UomDefinition { UomCode = "IN", UneceRec20Code = "INH", Name = "Inch", Dimension = UomDimension.Length, SystemOfMeasure = UomSystemOfMeasure.Imperial, IsCanonicalBase = false, RoundingPrecision = 4, IsActive = true },
            new UomDefinition { UomCode = "FT", UneceRec20Code = "FOT", Name = "Foot", Dimension = UomDimension.Length, SystemOfMeasure = UomSystemOfMeasure.Imperial, IsCanonicalBase = false, RoundingPrecision = 4, IsActive = true },

            // Volume (canonical base: CM3 matching canonical VolumeCm3)
            new UomDefinition { UomCode = "CM3", UneceRec20Code = "CMQ", Name = "Cubic Centimetre", Dimension = UomDimension.Volume, SystemOfMeasure = UomSystemOfMeasure.SI, IsCanonicalBase = true, RoundingPrecision = 4, IsActive = true },
            new UomDefinition { UomCode = "M3", UneceRec20Code = "MTQ", Name = "Cubic Metre", Dimension = UomDimension.Volume, SystemOfMeasure = UomSystemOfMeasure.SI, IsCanonicalBase = false, RoundingPrecision = 6, IsActive = true },
            new UomDefinition { UomCode = "FT3", UneceRec20Code = "FTQ", Name = "Cubic Foot", Dimension = UomDimension.Volume, SystemOfMeasure = UomSystemOfMeasure.Imperial, IsCanonicalBase = false, RoundingPrecision = 6, IsActive = true },
            new UomDefinition { UomCode = "IN3", UneceRec20Code = "INQ", Name = "Cubic Inch", Dimension = UomDimension.Volume, SystemOfMeasure = UomSystemOfMeasure.Imperial, IsCanonicalBase = false, RoundingPrecision = 4, IsActive = true },

            // Packaging / Count (canonical base: EA; packaging ratios depend on Item PackagingUnit)
            new UomDefinition { UomCode = "EA", UneceRec20Code = "EA", Name = "Each", Dimension = UomDimension.Count, SystemOfMeasure = UomSystemOfMeasure.Packaging, IsCanonicalBase = true, RoundingPrecision = 0, IsActive = true },
            new UomDefinition { UomCode = "CS", UneceRec20Code = "CS", Name = "Case", Dimension = UomDimension.Count, SystemOfMeasure = UomSystemOfMeasure.Packaging, IsCanonicalBase = false, RoundingPrecision = 0, IsActive = true },
            new UomDefinition { UomCode = "PLT", UneceRec20Code = "PF", Name = "Pallet", Dimension = UomDimension.Count, SystemOfMeasure = UomSystemOfMeasure.Packaging, IsCanonicalBase = false, RoundingPrecision = 0, IsActive = true }
        };

        var existingCodes = (await db.UomDefinitions
            .AsNoTracking()
            .Select(d => d.UomCode)
            .ToListAsync(cancellationToken))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        foreach (var def in desired)
        {
            if (!existingCodes.Contains(def.UomCode))
            {
                db.UomDefinitions.Add(def);
            }
        }

        await db.SaveChangesAsync(cancellationToken);
    }

    private static async Task SeedUomConversionsAsync(ApplicationDbContext db, CancellationToken cancellationToken)
    {
        var desired = new[]
        {
            // Mass
            new UomConversion { FromUomCode = "KG", ToUomCode = "G", Dimension = UomDimension.Mass, ConversionFactor = 1000m, InverseFactor = 0.001m, IsExact = true, IsActive = true },
            new UomConversion { FromUomCode = "LB", ToUomCode = "KG", Dimension = UomDimension.Mass, ConversionFactor = 0.45359237m, InverseFactor = 2.2046226218m, IsExact = true, IsActive = true },
            new UomConversion { FromUomCode = "OZ", ToUomCode = "LB", Dimension = UomDimension.Mass, ConversionFactor = 0.0625m, InverseFactor = 16m, IsExact = true, IsActive = true },
            new UomConversion { FromUomCode = "OZ", ToUomCode = "KG", Dimension = UomDimension.Mass, ConversionFactor = 0.0283495231m, InverseFactor = 35.2739619496m, IsExact = false, IsActive = true },
            new UomConversion { FromUomCode = "OZ", ToUomCode = "G", Dimension = UomDimension.Mass, ConversionFactor = 28.349523125m, InverseFactor = 0.0352739619m, IsExact = true, IsActive = true },

            // Length
            new UomConversion { FromUomCode = "M", ToUomCode = "CM", Dimension = UomDimension.Length, ConversionFactor = 100m, InverseFactor = 0.01m, IsExact = true, IsActive = true },
            new UomConversion { FromUomCode = "IN", ToUomCode = "CM", Dimension = UomDimension.Length, ConversionFactor = 2.54m, InverseFactor = 0.3937007874m, IsExact = true, IsActive = true },
            new UomConversion { FromUomCode = "FT", ToUomCode = "CM", Dimension = UomDimension.Length, ConversionFactor = 30.48m, InverseFactor = 0.0328083990m, IsExact = true, IsActive = true },
            new UomConversion { FromUomCode = "FT", ToUomCode = "IN", Dimension = UomDimension.Length, ConversionFactor = 12m, InverseFactor = 0.0833333333m, IsExact = true, IsActive = true },
            new UomConversion { FromUomCode = "FT", ToUomCode = "M", Dimension = UomDimension.Length, ConversionFactor = 0.3048m, InverseFactor = 3.2808398950m, IsExact = true, IsActive = true },

            // Volume
            new UomConversion { FromUomCode = "M3", ToUomCode = "CM3", Dimension = UomDimension.Volume, ConversionFactor = 1000000m, InverseFactor = 0.000001m, IsExact = true, IsActive = true },
            new UomConversion { FromUomCode = "IN3", ToUomCode = "CM3", Dimension = UomDimension.Volume, ConversionFactor = 16.387064m, InverseFactor = 0.0610237441m, IsExact = true, IsActive = true },
            new UomConversion { FromUomCode = "FT3", ToUomCode = "CM3", Dimension = UomDimension.Volume, ConversionFactor = 28316.846592m, InverseFactor = 0.0000353147m, IsExact = true, IsActive = true },
            new UomConversion { FromUomCode = "FT3", ToUomCode = "IN3", Dimension = UomDimension.Volume, ConversionFactor = 1728m, InverseFactor = 0.0005787037m, IsExact = true, IsActive = true },
            new UomConversion { FromUomCode = "FT3", ToUomCode = "M3", Dimension = UomDimension.Volume, ConversionFactor = 0.0283168466m, InverseFactor = 35.3146667215m, IsExact = false, IsActive = true }
        };

        var existingPairs = (await db.UomConversions
            .AsNoTracking()
            .Select(c => new { c.FromUomCode, c.ToUomCode })
            .ToListAsync(cancellationToken))
            .Select(c => $"{c.FromUomCode}|{c.ToUomCode}")
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        foreach (var conv in desired)
        {
            var key = $"{conv.FromUomCode}|{conv.ToUomCode}";
            if (!existingPairs.Contains(key))
            {
                db.UomConversions.Add(conv);
            }
        }

        await db.SaveChangesAsync(cancellationToken);
    }

    private const string ExpectedBsDatasetDigest = "SHA256:3b4cf9e84d7882f7150fe241294049c440c9f48f7879f5d22832ae5287374e28";
    private const string BsDatasetCitation = "https://raw.githubusercontent.com/amitgaru/nepali-datetime/master/nepali_datetime/data/calendar_bs.csv (SHA256:3b4cf9e84d7882f7150fe241294049c440c9f48f7879f5d22832ae5287374e28)";

    private static readonly (string En, string Ne)[] BsMonthNames =
    [
        ("Baishakh", "बैशाख"),
        ("Jestha", "जेठ"),
        ("Ashadh", "असार"),
        ("Shrawan", "साउन"),
        ("Bhadra", "भदौ"),
        ("Ashwin", "असोज"),
        ("Kartik", "कार्तिक"),
        ("Mangsir", "मंसिर"),
        ("Poush", "पुष"),
        ("Magh", "माघ"),
        ("Falgun", "फागुन"),
        ("Chaitra", "चैत")
    ];

    private static async Task SeedBikramSambatCalendarAsync(ApplicationDbContext db, CancellationToken cancellationToken)
    {
        var assembly = typeof(ReferenceCatalogSeeder).Assembly;
        var resourceName = assembly.GetManifestResourceNames()
            .FirstOrDefault(n => n.EndsWith("BS_Calendar_2075_2090.csv", StringComparison.OrdinalIgnoreCase))
            ?? throw new FileNotFoundException("Embedded authoritative BS_Calendar_2075_2090.csv artifact not found.");

        byte[] rawBytes;
        using (var stream = assembly.GetManifestResourceStream(resourceName)!)
        using (var ms = new MemoryStream())
        {
            await stream.CopyToAsync(ms, cancellationToken);
            rawBytes = ms.ToArray();
        }

        var normalizedText = Encoding.UTF8.GetString(rawBytes).Replace("\r\n", "\n");
        var normalizedBytes = Encoding.UTF8.GetBytes(normalizedText);
        var actualDigest = $"SHA256:{Convert.ToHexString(SHA256.HashData(normalizedBytes)).ToLowerInvariant()}";
        if (!string.Equals(actualDigest, ExpectedBsDatasetDigest, StringComparison.OrdinalIgnoreCase))
        {
            throw new CryptographicException(
                $"Bikram Sambat catalog integrity failure: expected '{ExpectedBsDatasetDigest}', computed '{actualDigest}'.");
        }

        var existingKeys = (await db.BikramSambatCalendarMonths
            .AsNoTracking()
            .Select(m => new { m.BsYear, m.BsMonth })
            .ToListAsync(cancellationToken))
            .Select(m => $"{m.BsYear}|{m.BsMonth}")
            .ToHashSet(StringComparer.Ordinal);

        // Verified epoch anchor derived continuously from 1975-01-01 BS == 1918-04-13 AD
        var cursorGregorian = new DateOnly(2018, 4, 14);
        var lines = normalizedText.Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Where(l => !l.StartsWith("Year,", StringComparison.OrdinalIgnoreCase));

        foreach (var line in lines)
        {
            var parts = line.Trim().Split(',');
            int bsYear = int.Parse(parts[0], System.Globalization.CultureInfo.InvariantCulture);

            for (int m = 1; m <= 12; m++)
            {
                int daysInMonth = int.Parse(parts[m], System.Globalization.CultureInfo.InvariantCulture);
                var startDate = cursorGregorian;
                var endDate = startDate.AddDays(daysInMonth - 1);
                var key = $"{bsYear}|{m}";

                if (!existingKeys.Contains(key))
                {
                    var (en, ne) = BsMonthNames[m - 1];
                    db.BikramSambatCalendarMonths.Add(
                        BikramSambatCalendarMonth.Create(
                            bsYear, m, en, ne, daysInMonth, startDate, endDate, BsDatasetCitation, seedVersion: 1));
                }

                cursorGregorian = endDate.AddDays(1);
            }
        }

        await db.SaveChangesAsync(cancellationToken);
    }

    private static async Task SeedBaselineHolidaysAsync(ApplicationDbContext db, CancellationToken cancellationToken, bool nepalOnly)
    {
        var legacyWrongConstitutionId = CreateDeterministicGuid("HOLIDAY:NP:2026-09-20:CONSTITUTION");
        var legacyConstitutionRow = await db.HolidayCalendars
            .FirstOrDefaultAsync(h => h.Id == legacyWrongConstitutionId, cancellationToken);
        if (legacyConstitutionRow != null &&
            legacyConstitutionRow.CountryCode == "NP" &&
            legacyConstitutionRow.HolidayScope == HolidayScope.National &&
            legacyConstitutionRow.HolidayDate == new DateOnly(2026, 9, 20) &&
            legacyConstitutionRow.Name == "Nepal Constitution Day (Ashwin 4, 2083)" &&
            legacyConstitutionRow.IsActive)
        {
            legacyConstitutionRow.Deactivate();
        }

        var baselines = new[]
        {
            HolidayCalendar.Create(
                "NP", HolidayScope.National, new DateOnly(2026, 4, 14),
                "Nepali New Year 2083 BS (Baishakh 1)",
                id: CreateDeterministicGuid("HOLIDAY:NP:2026-04-14:NEWYEAR2083")),
            HolidayCalendar.Create(
                "NP", HolidayScope.National, new DateOnly(2026, 9, 19),
                "Nepal Constitution Day (Ashwin 3, 2083)",
                id: CreateDeterministicGuid("HOLIDAY:NP:2026-09-19:CONSTITUTION")),
            HolidayCalendar.Create(
                "US", HolidayScope.National, new DateOnly(2026, 7, 4),
                "US Independence Day",
                id: CreateDeterministicGuid("HOLIDAY:US:2026-07-04:INDEPENDENCE")),
            HolidayCalendar.Create(
                "US", HolidayScope.National, new DateOnly(2026, 11, 26),
                "US Thanksgiving Day",
                id: CreateDeterministicGuid("HOLIDAY:US:2026-11-26:THANKSGIVING"))
        }
        .Where(h => !nepalOnly || string.Equals(h.CountryCode, "NP", StringComparison.OrdinalIgnoreCase))
        .ToArray();

        var existingRows = await db.HolidayCalendars
            .AsNoTracking()
            .Select(h => new { h.Id, h.CountryCode, h.HolidayScope, h.HolidayDate, h.IsActive })
            .ToListAsync(cancellationToken);

        var existingIds = existingRows.Select(h => h.Id).ToHashSet();
        var activeNaturalKeys = existingRows
            .Where(h => h.IsActive)
            .Select(h => $"{h.CountryCode}|{h.HolidayScope}|{h.HolidayDate:yyyy-MM-dd}")
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        foreach (var h in baselines)
        {
            var naturalKey = $"{h.CountryCode}|{h.HolidayScope}|{h.HolidayDate:yyyy-MM-dd}";
            if (!existingIds.Contains(h.Id) && !activeNaturalKeys.Contains(naturalKey))
            {
                db.HolidayCalendars.Add(h);
            }
        }

        await db.SaveChangesAsync(cancellationToken);
    }

    public static async Task SeedCountryNormalizationAliasesAsync(ApplicationDbContext db, CancellationToken cancellationToken = default)
    {
        var activeProfiles = await db.CountryProfiles
            .AsNoTracking()
            .Where(c => c.IsActive)
            .Select(c => new { c.CountryCode, c.IsoAlpha3Code, c.Name })
            .ToListAsync(cancellationToken);

        var profileCodes = activeProfiles
            .Select(c => c.CountryCode.ToUpperInvariant())
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        if (profileCodes.Count == 0)
        {
            return;
        }

        var existingKeys = (await db.CountryNormalizationAliases
            .AsNoTracking()
            .Select(a => a.AliasKey)
            .ToListAsync(cancellationToken))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var candidates = new List<(string RawAlias, string TargetCode, string Standard)>();

        foreach (var profile in activeProfiles)
        {
            candidates.Add((profile.IsoAlpha3Code, profile.CountryCode, "ISO-3166-1-Alpha3"));
            candidates.Add((profile.Name, profile.CountryCode, "ISO-3166-1-ShortName"));
        }

        var verifiedOfficialAliases = new (string RawAlias, string TargetCode, string Standard)[]
        {
            ("U.S.A.", "US", "ISO-3166-1-DottedAlias"),
            ("U.S.", "US", "ISO-3166-1-DottedAlias"),
            ("UNITED STATES OF AMERICA", "US", "ISO-3166-1-OfficialName"),
            ("THE UNITED STATES", "US", "VerifiedAlias"),
            ("THE UNITED STATES OF AMERICA", "US", "VerifiedAlias"),
            ("FEDERAL DEMOCRATIC REPUBLIC OF NEPAL", "NP", "ISO-3166-1-OfficialName"),
            ("KINGDOM OF NEPAL", "NP", "VerifiedHistoricalName"),
            ("UK", "GB", "ISO-3166-1-ExceptionalReservation"),
            ("U.K.", "GB", "ISO-3166-1-DottedAlias"),
            ("GREAT BRITAIN", "GB", "VerifiedAlias"),
            ("UNITED KINGDOM", "GB", "ISO-3166-1-ShortName"),
            ("UNITED KINGDOM OF GREAT BRITAIN AND NORTHERN IRELAND", "GB", "ISO-3166-1-OfficialName"),
            ("REPUBLIC OF INDIA", "IN", "ISO-3166-1-OfficialName"),
            ("FEDERAL REPUBLIC OF GERMANY", "DE", "ISO-3166-1-OfficialName"),
            ("COMMONWEALTH OF AUSTRALIA", "AU", "ISO-3166-1-OfficialName"),
            ("REPUBLIC OF SINGAPORE", "SG", "ISO-3166-1-OfficialName")
        };

        candidates.AddRange(verifiedOfficialAliases);

        foreach (var (rawAlias, targetCode, standard) in candidates)
        {
            var upperTarget = targetCode.Trim().ToUpperInvariant();
            if (!profileCodes.Contains(upperTarget))
            {
                continue;
            }

            var normKey = CountryNormalizationAlias.NormalizeLookupKey(rawAlias);
            if (string.IsNullOrWhiteSpace(normKey) || existingKeys.Contains(normKey))
            {
                continue;
            }

            existingKeys.Add(normKey);
            db.CountryNormalizationAliases.Add(CountryNormalizationAlias.Create(
                normKey,
                upperTarget,
                standard,
                CreateDeterministicGuid($"ALIAS:{normKey}")));
        }

        await db.SaveChangesAsync(cancellationToken);
    }

    private static async Task SeedDefaultCarrierMastersAsync(ApplicationDbContext db, CancellationToken cancellationToken, bool nepalOnly)
    {
        var existingCodes = await db.CarrierMasters
            .AsNoTracking()
            .Where(c => c.CountryCode == null && c.FacilityId == null && c.ClientId == null)
            .Select(c => c.CarrierCode)
            .ToListAsync(cancellationToken);

        var codeSet = existingCodes.ToHashSet(StringComparer.OrdinalIgnoreCase);

        var defaults = nepalOnly
            ? new[]
            {
                ("SIM-NCM", "Nepal Can Move (Simulated)", CarrierMode.Parcel, "NPR", new[]
                {
                    ("GND", "Standard Surface Delivery", CarrierServiceLevel.StandardGround, 2, 5, false),
                    ("EXP", "Express Valley & Air Delivery", CarrierServiceLevel.SecondDayAir, 1, 2, true),
                }),
                ("SIM-UPAYA", "Upaya CityCargo (Simulated)", CarrierMode.Courier, "NPR", new[]
                {
                    ("SAM", "Same-Day Metro Cargo", CarrierServiceLevel.NextDayAir, 1, 1, true),
                    ("GND", "Intercity Standard Cargo", CarrierServiceLevel.StandardGround, 2, 4, false),
                }),
                ("SIM-HIMAL", "Himalayan Express (Simulated)", CarrierMode.Parcel, "NPR", new[]
                {
                    ("PRI", "Priority Parcel", CarrierServiceLevel.StandardGround, 2, 4, false),
                    ("AIR", "Domestic Air Express", CarrierServiceLevel.NextDayAir, 1, 2, true),
                }),
                ("SIM-NP-FREIGHT", "Nepal Freight LTL (Simulated)", CarrierMode.FreightLtl, "NPR", new[]
                {
                    ("LTL", "Standard Highway LTL Freight", CarrierServiceLevel.FreightLTL, 3, 7, false),
                    ("GND", "Consolidated Corridor Freight", CarrierServiceLevel.StandardGround, 3, 6, false),
                }),
            }
            : new[]
            {
                ("SIM-FEDEX", "FedEx Express (Simulated)", CarrierMode.Parcel, "USD", new[]
                {
                    ("GND", "Ground Delivery", CarrierServiceLevel.StandardGround, 2, 4, false),
                    ("2DA", "2-Day Expedited Air", CarrierServiceLevel.SecondDayAir, 2, 2, true),
                    ("NDA", "Next Day Priority Air", CarrierServiceLevel.NextDayAir, 1, 1, true),
                    ("OVN", "Overnight Early Morning", CarrierServiceLevel.PriorityOvernight, 1, 1, true),
                }),
                ("SIM-UPS", "UPS Ground (Simulated)", CarrierMode.Parcel, "USD", new[]
                {
                    ("GND", "Ground Delivery", CarrierServiceLevel.StandardGround, 2, 5, false),
                    ("2DA", "2-Day Air", CarrierServiceLevel.SecondDayAir, 2, 2, true),
                    ("NDA", "Next Day Air", CarrierServiceLevel.NextDayAir, 1, 1, true),
                }),
                ("SIM-USPS", "USPS Priority (Simulated)", CarrierMode.Parcel, "USD", new[]
                {
                    ("PRI", "Priority Mail", CarrierServiceLevel.StandardGround, 2, 4, false),
                    ("EXP", "Priority Mail Express", CarrierServiceLevel.NextDayAir, 1, 2, true),
                }),
                ("SIM-FREIGHT", "Freight LTL (Simulated)", CarrierMode.FreightLtl, "USD", new[]
                {
                    ("LTL", "Standard LTL Freight", CarrierServiceLevel.FreightLTL, 3, 7, false),
                    ("GND", "Consolidated Ground Freight", CarrierServiceLevel.StandardGround, 3, 6, false),
                }),
            };

        foreach (var (code, name, mode, curr, services) in defaults)
        {
            if (codeSet.Contains(code)) continue;

            var carrier = CarrierMaster.Create(
                carrierCode: code,
                name: name,
                mode: mode,
                integrationMode: CarrierIntegrationMode.Simulated,
                defaultCurrencyCode: curr,
                id: CreateDeterministicGuid($"CARRIER:{code}"));
            carrier.Activate();

            foreach (var (svcCode, svcName, level, minD, maxD, guaranteed) in services)
            {
                carrier.Services.Add(CarrierService.Create(
                    carrier.Id,
                    svcCode,
                    svcName,
                    level,
                    minD,
                    maxD,
                    guaranteed,
                    id: CreateDeterministicGuid($"CARRIER_SVC:{code}:{svcCode}")));
            }

            db.CarrierMasters.Add(carrier);
        }

        await db.SaveChangesAsync(cancellationToken);
    }
}
