using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Logging;
using Warehouse3PL.Application.Common.Interfaces;
using Warehouse3PL.Domain.Enums;

namespace Warehouse3PL.Infrastructure.Services.Shipping;

/// <summary>
/// Simulated multi-carrier shipping provider for development, automated testing, and offline operations.
/// Explicitly identified as simulated: produces deterministic rates, tracking numbers, and ZPL/PDF label data.
/// DB-SPEC-3PL-2026 Phase 4.4 Packing & Dispatch Preparation (Step 3A).
/// </summary>
public class SimulatedCarrierService : IShippingCarrierService
{
    private readonly ILogger<SimulatedCarrierService> _logger;
    private readonly ICarrierAdapterFactory? _adapterFactory;

    public string CarrierIdentifier => "SIMULATED";

    public SimulatedCarrierService(
        ILogger<SimulatedCarrierService> logger,
        ICarrierAdapterFactory? adapterFactory = null)
    {
        _logger = logger;
        _adapterFactory = adapterFactory;
    }

    public async Task<IReadOnlyList<CarrierRateQuote>> GetRatesAsync(
        CarrierRateRequest request,
        CancellationToken cancellationToken = default)
    {
        if (_adapterFactory != null)
        {
            Guid? facilityId = request.FacilityId == Guid.Empty ? null : request.FacilityId;
            Guid? clientId = request.ClientId == Guid.Empty ? null : request.ClientId;

            var hasPersistedCarrier = true;
            if (!string.IsNullOrWhiteSpace(request.PreferredCarrierCode))
            {
                hasPersistedCarrier = await _adapterFactory.EnsureCarrierEligibleForOperationAsync(
                    request.PreferredCarrierCode,
                    request.PreferredServiceLevel,
                    facilityId,
                    clientId,
                    requireLabelGeneration: false,
                    cancellationToken);
            }

            if (hasPersistedCarrier)
            {
                var resolved = await _adapterFactory.ResolveCarrierAndRateAsync(
                    new Application.Common.Models.CarrierRateResolutionRequest(
                        CarrierCode: request.PreferredCarrierCode,
                        FacilityId: facilityId,
                        ClientId: clientId,
                        DestinationCountryCode: string.IsNullOrWhiteSpace(request.DestinationAddress.CountryCode) ? "US" : request.DestinationAddress.CountryCode,
                        DestinationStateOrProvince: request.DestinationAddress.StateOrProvince,
                        DestinationPostalCode: request.DestinationAddress.PostalCode,
                        DestinationCity: request.DestinationAddress.City,
                        WeightKg: request.Parcel.WeightKg,
                        LengthCm: request.Parcel.LengthCm,
                        WidthCm: request.Parcel.WidthCm,
                        HeightCm: request.Parcel.HeightCm,
                        ServiceLevel: request.PreferredServiceLevel),
                    cancellationToken);

                return resolved.Quotes.Select(q => new CarrierRateQuote
                {
                    CarrierCode = q.CarrierCode,
                    CarrierName = q.CarrierName,
                    ServiceLevel = q.ServiceLevel,
                    ServiceDescription = $"{q.CarrierName} - {q.ServiceName}" + (q.ResolvedZoneCode != null ? $" [{q.ResolvedZoneCode}]" : string.Empty),
                    TotalAmount = q.TotalAmount,
                    Currency = q.Currency,
                    EstimatedDeliveryDays = q.EstimatedDeliveryDays,
                    IsGuaranteed = q.IsGuaranteed
                }).ToList();
            }
        }

        var quotes = new List<CarrierRateQuote>();
        var weight = Math.Max(0.5m, request.Parcel.WeightKg);

        var carriers = new[]
        {
            ("SIM-FEDEX", "FedEx Express (Simulated)", 12.50m, 1.80m),
            ("SIM-UPS", "UPS Ground (Simulated)", 11.00m, 1.65m),
            ("SIM-USPS", "USPS Priority (Simulated)", 8.50m, 1.40m),
            ("SIM-FREIGHT", "Freight LTL (Simulated)", 45.00m, 0.75m)
        };

        var serviceLevels = new[]
        {
            (CarrierServiceLevel.StandardGround, "Ground Delivery", 1.0m, 3, false),
            (CarrierServiceLevel.SecondDayAir, "2-Day Expedited Air", 1.8m, 2, true),
            (CarrierServiceLevel.NextDayAir, "Next Day Priority Air", 2.6m, 1, true),
            (CarrierServiceLevel.PriorityOvernight, "Overnight Early Morning", 3.4m, 1, true)
        };

        foreach (var (code, name, baseRate, weightRate) in carriers)
        {
            if (!string.IsNullOrWhiteSpace(request.PreferredCarrierCode) &&
                !string.Equals(request.PreferredCarrierCode, code, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            foreach (var (level, desc, multiplier, days, guaranteed) in serviceLevels)
            {
                if (request.PreferredServiceLevel.HasValue && request.PreferredServiceLevel.Value != level)
                {
                    continue;
                }

                // Skip air services for Freight
                if (code == "SIM-FREIGHT" && level != CarrierServiceLevel.StandardGround && level != CarrierServiceLevel.FreightLTL)
                {
                    continue;
                }

                var calculatedCost = Math.Round((baseRate + (weight * weightRate)) * multiplier, 2);

                quotes.Add(new CarrierRateQuote
                {
                    CarrierCode = code,
                    CarrierName = name,
                    ServiceLevel = level,
                    ServiceDescription = $"{name} - {desc}",
                    TotalAmount = calculatedCost,
                    Currency = "USD",
                    EstimatedDeliveryDays = days,
                    IsGuaranteed = guaranteed
                });
            }
        }

        _logger.LogInformation(
            "Simulated carrier quoted {Count} rates for package '{Package}' (Weight: {Weight}kg)",
            quotes.Count, request.Parcel.PackageNumber, weight);

        return quotes;
    }

    public async Task<CarrierShipmentResponse> CreateShipmentAsync(
        CarrierShipmentRequest request,
        CancellationToken cancellationToken = default)
    {
        // Chaos / Failure testing injection
        if (request.SimulateFailure)
        {
            _logger.LogWarning("Simulated carrier forced failure requested for Package '{Pkg}'", request.PackageNumber);
            return new CarrierShipmentResponse
            {
                IsSuccess = false,
                CarrierCode = request.CarrierCode,
                ServiceLevel = request.ServiceLevel,
                IsSimulated = true,
                ErrorMessage = "SIMULATED_CARRIER_ERROR: Gateway timed out or address invalid (Simulated)."
            };
        }

        decimal weight = Math.Max(0.5m, request.Parcel.WeightKg);
        decimal rate = Math.Round(12.50m + (weight * 1.75m), 2);
        string currency = "USD";
        bool isSimulated = true;

        if (_adapterFactory != null)
        {
            Guid? facilityId = request.FacilityId == Guid.Empty ? null : request.FacilityId;
            Guid? clientId = request.ClientId == Guid.Empty ? null : request.ClientId;

            var hasPersistedCarrier = await _adapterFactory.EnsureCarrierEligibleForOperationAsync(
                request.CarrierCode,
                request.ServiceLevel,
                facilityId,
                clientId,
                requireLabelGeneration: true,
                cancellationToken);

            if (hasPersistedCarrier)
            {
                var destCountry = string.IsNullOrWhiteSpace(request.DestinationAddress.CountryCode)
                    ? "US"
                    : request.DestinationAddress.CountryCode;

                var resolved = await _adapterFactory.ResolveCarrierAndRateAsync(
                    new Application.Common.Models.CarrierRateResolutionRequest(
                        CarrierCode: request.CarrierCode,
                        FacilityId: facilityId,
                        ClientId: clientId,
                        DestinationCountryCode: destCountry,
                        DestinationStateOrProvince: request.DestinationAddress.StateOrProvince,
                        DestinationPostalCode: request.DestinationAddress.PostalCode,
                        DestinationCity: request.DestinationAddress.City,
                        WeightKg: request.Parcel.WeightKg,
                        LengthCm: request.Parcel.LengthCm,
                        WidthCm: request.Parcel.WidthCm,
                        HeightCm: request.Parcel.HeightCm,
                        ServiceLevel: request.ServiceLevel),
                    cancellationToken);

                var matchedQuote = resolved.Quotes.FirstOrDefault(q =>
                    string.Equals(q.CarrierCode, request.CarrierCode.Trim(), StringComparison.OrdinalIgnoreCase) &&
                    q.ServiceLevel == request.ServiceLevel)
                    ?? throw new Warehouse3PL.Domain.Exceptions.InvalidDomainStateException(
                        $"No eligible rate quote resolved for carrier '{request.CarrierCode}' and service level '{request.ServiceLevel}'.");

                rate = matchedQuote.TotalAmount;
                currency = matchedQuote.Currency;
                isSimulated = matchedQuote.IntegrationMode == CarrierIntegrationMode.Simulated;
            }
        }

        // Generate deterministic tracking number based on Carrier, PackageNumber, and Zip
        string seed = $"{request.CarrierCode}:{request.PackageNumber}:{request.DestinationAddress.PostalCode}";
        string trackingNumber = GenerateDeterministicTrackingNumber(request.CarrierCode, seed);
        string carrierShipmentId = $"SIM-SHP-{Guid.NewGuid():N}"[..18].ToUpperInvariant();
        string routingCode = $"SIM-HUB-{request.DestinationAddress.StateOrProvince.ToUpperInvariant()}-01";

        string labelData;
        string format = request.LabelFormat.ToUpperInvariant();
        if (format == "PDF")
        {
            labelData = GenerateSimulatedPdfLabel(request, trackingNumber, routingCode);
        }
        else
        {
            format = "ZPL";
            labelData = GenerateSimulatedZplLabel(request, trackingNumber, routingCode);
        }

        _logger.LogInformation(
            "Simulated carrier generated label for Package '{Pkg}', Tracking: '{Tracking}', Format: '{Format}', Rate: {Currency} {Rate}",
            request.PackageNumber, trackingNumber, format, currency, rate);

        return new CarrierShipmentResponse
        {
            IsSuccess = true,
            CarrierCode = request.CarrierCode,
            ServiceLevel = request.ServiceLevel,
            TrackingNumber = trackingNumber,
            LabelFormat = format,
            LabelData = labelData,
            RoutingCode = routingCode,
            RateCharged = rate,
            Currency = currency,
            CarrierShipmentId = carrierShipmentId,
            IsSimulated = isSimulated
        };
    }

    public async Task<CarrierVoidResponse> VoidShipmentAsync(
        CarrierVoidRequest request,
        CancellationToken cancellationToken = default)
    {
        if (request.SimulateFailure)
        {
            _logger.LogWarning("Simulated carrier forced failure during void for Tracking '{Tracking}'", request.TrackingNumber);
            return new CarrierVoidResponse
            {
                IsSuccess = false,
                TrackingNumber = request.TrackingNumber,
                IsSimulated = true,
                ErrorMessage = "SIMULATED_CARRIER_ERROR: Unable to void manifest; carrier cut-off reached."
            };
        }

        if (_adapterFactory != null)
        {
            await _adapterFactory.EnsureCarrierNotExternalGatedAsync(request.CarrierCode, cancellationToken);
        }

        string voidConfirm = $"VOID-CONF-{Guid.NewGuid():N}"[..16].ToUpperInvariant();
        _logger.LogInformation("Simulated carrier voided tracking '{Tracking}'. Confirm: '{Confirm}'", request.TrackingNumber, voidConfirm);

        return new CarrierVoidResponse
        {
            IsSuccess = true,
            TrackingNumber = request.TrackingNumber,
            VoidConfirmationNumber = voidConfirm,
            IsSimulated = true
        };
    }

    public async Task<CarrierTrackingResponse> TrackShipmentAsync(
        string trackingNumber,
        string carrierCode,
        CancellationToken cancellationToken = default)
    {
        if (_adapterFactory != null)
        {
            await _adapterFactory.EnsureCarrierNotExternalGatedAsync(carrierCode, cancellationToken);
        }

        return new CarrierTrackingResponse
        {
            IsSuccess = true,
            TrackingNumber = trackingNumber,
            CarrierCode = carrierCode,
            CurrentStatus = "InTransit",
            EstimatedDeliveryUtc = DateTime.UtcNow.AddDays(2),
            IsSimulated = true,
            Events =
            [
                new CarrierTrackingEvent
                {
                    TimestampUtc = DateTime.UtcNow.AddHours(-12),
                    Status = "ManifestCreated",
                    Location = "Columbus, OH",
                    Description = "Electronic shipping data received (Simulated)"
                },
                new CarrierTrackingEvent
                {
                    TimestampUtc = DateTime.UtcNow.AddHours(-4),
                    Status = "DepartedFacility",
                    Location = "Columbus Sort Facility, OH",
                    Description = "In transit to destination facility (Simulated)"
                }
            ]
        };
    }

    #region Label Generation Helpers

    private static string GenerateDeterministicTrackingNumber(string carrierCode, string seed)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(seed));
        var hex = Convert.ToHexString(hash);
        var prefix = carrierCode.ToUpperInvariant().Replace("SIM-", "");
        return $"SIM-{prefix}-{hex[..12].ToUpperInvariant()}";
    }

    private static string GenerateSimulatedZplLabel(
        CarrierShipmentRequest request,
        string trackingNumber,
        string routingCode)
    {
        var sb = new StringBuilder();
        sb.AppendLine("^XA");
        sb.AppendLine("^PW812");
        sb.AppendLine("^LL1218");
        sb.AppendLine($"^FO50,50^ADN,36,20^FD{request.CarrierCode} - {request.ServiceLevel} (SIMULATED)^FS");
        sb.AppendLine($"^FO50,100^ADN,24,14^FDSHIP FROM: 3PL WAREHOUSE HUB^FS");
        sb.AppendLine($"^FO50,130^ADN,24,14^FDSHIP TO: {request.DestinationAddress.Name}^FS");
        sb.AppendLine($"^FO50,160^ADN,24,14^FD{request.DestinationAddress.StreetLine1}^FS");
        sb.AppendLine($"^FO50,190^ADN,24,14^FD{request.DestinationAddress.City}, {request.DestinationAddress.StateOrProvince} {request.DestinationAddress.PostalCode}^FS");
        sb.AppendLine($"^FO50,230^ADN,20,12^FDROUTING: {routingCode}^FS");
        sb.AppendLine($"^FO50,260^ADN,20,12^FDWEIGHT: {request.Parcel.WeightKg:F2} KG | PKG: {request.PackageNumber}^FS");
        sb.AppendLine("^FO50,300^BY3");
        sb.AppendLine($"^BCN,120,Y,N,N^FD{trackingNumber}^FS");
        sb.AppendLine($"^FO50,460^ADN,18,10^FDIDEMPOTENCY: {request.IdempotencyKey}^FS");
        sb.AppendLine("^XZ");
        return sb.ToString();
    }

    private static string GenerateSimulatedPdfLabel(
        CarrierShipmentRequest request,
        string trackingNumber,
        string routingCode)
    {
        string rawText = $"%PDF-1.4 [SIMULATED SHIPPING LABEL]\n" +
                         $"Carrier: {request.CarrierCode} ({request.ServiceLevel})\n" +
                         $"To: {request.DestinationAddress.Name}, {request.DestinationAddress.City}, {request.DestinationAddress.StateOrProvince} {request.DestinationAddress.PostalCode}\n" +
                         $"Package: {request.PackageNumber} | Weight: {request.Parcel.WeightKg:F2}kg\n" +
                         $"Tracking: {trackingNumber}\n" +
                         $"Routing: {routingCode}\n" +
                         $"Date: {DateTime.UtcNow:O}\n" +
                         $"%%EOF";

        return Convert.ToBase64String(Encoding.UTF8.GetBytes(rawText));
    }

    #endregion
}

