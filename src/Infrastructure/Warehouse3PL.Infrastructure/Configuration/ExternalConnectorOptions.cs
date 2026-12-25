using Warehouse3PL.Domain.Enums;

namespace Warehouse3PL.Infrastructure.Configuration;

/// <summary>
/// MDM-5.2: Explicit feature/partner approval gates (D2/D5) controlling whether live Production
/// external connector calls are permitted. All live Production gates default to FALSE (fail-closed)
/// so unapproved statutory or commercial submissions can never fabricate compliance or bookings.
/// </summary>
public sealed class ExternalConnectorOptions
{
    public const string SectionName = "ExternalConnectors";

    /// <summary>D2 gate: Official IRD CBMS live portal API approval.</summary>
    public bool EnableLiveStatutoryCbms { get; set; }

    /// <summary>D2 gate: Official DRI VCTS live portal API approval.</summary>
    public bool EnableLiveStatutoryVcts { get; set; }

    /// <summary>D2 gate: Official NRB daily FX polling approval.</summary>
    public bool EnableLiveNrbFxPolling { get; set; }

    /// <summary>D5 gate: Approved commercial courier API/COD partner agreements.</summary>
    public bool EnableLiveExternalCarriers { get; set; }

    /// <summary>Gate for live Production ERP, E-Commerce, Webhook, and Custom HTTP delivery.</summary>
    public bool EnableLiveOutboundWebhooks { get; set; }

    /// <summary>
    /// Allows deterministic loopback/test HTTP endpoints in non-Production environments for contract testing.
    /// Never permitted to bypass HTTPS/SSRF rules in Production.
    /// </summary>
    public bool AllowLoopbackTestEndpoints { get; set; }

    public bool IsLiveProductionEnabledFor(IntegrationCategory category) => category switch
    {
        IntegrationCategory.StatutoryCbms => EnableLiveStatutoryCbms,
        IntegrationCategory.StatutoryVcts => EnableLiveStatutoryVcts,
        IntegrationCategory.StatutoryFx => EnableLiveNrbFxPolling,
        IntegrationCategory.Carrier => EnableLiveExternalCarriers,
        IntegrationCategory.Erp or IntegrationCategory.Ecommerce or IntegrationCategory.Webhook or IntegrationCategory.Custom
            => EnableLiveOutboundWebhooks,
        _ => false
    };
}
