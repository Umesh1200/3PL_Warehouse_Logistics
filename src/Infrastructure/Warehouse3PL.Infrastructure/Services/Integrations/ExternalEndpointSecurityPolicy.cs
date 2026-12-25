using System.Net;
using System.Net.Sockets;
using System.Text;
using Warehouse3PL.Domain.Entities.Integrations;
using Warehouse3PL.Domain.Enums;
using Warehouse3PL.Infrastructure.Configuration;

namespace Warehouse3PL.Infrastructure.Services.Integrations;

/// <summary>
/// MDM-5.2 (F02): Shared execution-time external endpoint security policy enforced across
/// CBMS, VCTS, NRB FX, and generic HTTP connectors BEFORE credential resolution and transmission.
/// - Enforces HTTPS for all Production destinations and non-loopback non-Production destinations.
/// - Permits loopback only in non-Production when ExternalConnectors:AllowLoopbackTestEndpoints=true.
/// - Blocks private (RFC1918), link-local (169.254/fe80), CGNAT (100.64/10), ULA (fc00::/7),
///   cloud metadata, unspecified, multicast, and internal/local hostnames.
/// - Performs DNS resolution validation (and provides a SocketsHttpHandler ConnectCallback
///   to defeat DNS rebinding at socket connect time).
/// - Provides bounded response reading to prevent unbounded memory consumption.
/// </summary>
public static class ExternalEndpointSecurityPolicy
{
    public const int DefaultMaxResponseBytes = 262_144; // 256 KB for outbound connector responses
    public const int NrbMaxResponseBytes = 1_048_576;   // 1 MB for NRB daily FX bulletin

    public sealed record EndpointValidationResult(
        bool IsAllowed,
        Uri? ValidatedUri,
        string? ErrorCode,
        string? ErrorMessage);

    public static async Task<EndpointValidationResult> ValidateAsync(
        IntegrationConnection connection,
        ExternalConnectorOptions options,
        CancellationToken cancellationToken = default,
        Func<string, CancellationToken, Task<IPAddress[]>>? dnsResolver = null)
    {
        if (string.IsNullOrWhiteSpace(connection.BaseEndpointUrl) ||
            !Uri.TryCreate(connection.BaseEndpointUrl.Trim(), UriKind.Absolute, out var uri))
        {
            return new EndpointValidationResult(false, null, "MISSING_ENDPOINT_URL",
                $"Connection '{connection.ConnectionCode}' has no valid absolute BaseEndpointUrl.");
        }

        if (!string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(uri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase))
        {
            return new EndpointValidationResult(false, null, "ENDPOINT_SCHEME_NOT_ALLOWED",
                $"Endpoint scheme '{uri.Scheme}' is not permitted; only HTTPS (or loopback HTTP in contract testing) is allowed.");
        }

        if (!string.IsNullOrEmpty(uri.UserInfo))
        {
            return new EndpointValidationResult(false, null, "ENDPOINT_USERINFO_PROHIBITED",
                "Embedded credentials in BaseEndpointUrl userinfo are prohibited; use the D4 Credential Vault.");
        }

        var host = uri.DnsSafeHost.Trim().TrimEnd('.').ToLowerInvariant();
        if (string.IsNullOrWhiteSpace(host))
        {
            return new EndpointValidationResult(false, null, "ENDPOINT_HOST_INVALID",
                "Endpoint host is missing or invalid.");
        }

        var isProd = connection.Environment == IntegrationEnvironment.Production;
        var isHttps = string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase);
        var isLoopbackHost = IsLoopbackHostNameOrIp(host, uri);

        if (isProd)
        {
            if (!isHttps)
            {
                return new EndpointValidationResult(false, null, "HTTPS_REQUIRED_IN_PRODUCTION",
                    "Production external connector endpoints must use HTTPS.");
            }

            if (isLoopbackHost)
            {
                return new EndpointValidationResult(false, null, "LOOPBACK_PROHIBITED_IN_PRODUCTION",
                    "Loopback endpoints are never permitted for Production integration connections.");
            }
        }
        else
        {
            if (isLoopbackHost)
            {
                if (!options.AllowLoopbackTestEndpoints)
                {
                    return new EndpointValidationResult(false, null, "LOOPBACK_ENDPOINT_DISABLED",
                        "Loopback contract-test endpoints require ExternalConnectors:AllowLoopbackTestEndpoints=true in non-Production.");
                }

                // Loopback explicitly enabled for non-Production contract testing.
                return new EndpointValidationResult(true, uri, null, null);
            }

            if (!isHttps)
            {
                return new EndpointValidationResult(false, null, "HTTPS_REQUIRED",
                    "Non-loopback external connector endpoints must use HTTPS.");
            }
        }

        // Block internal/private hostname suffixes
        if (host.EndsWith(".local", StringComparison.OrdinalIgnoreCase) ||
            host.EndsWith(".internal", StringComparison.OrdinalIgnoreCase) ||
            host.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase) ||
            host.EndsWith(".localdomain", StringComparison.OrdinalIgnoreCase) ||
            host == "metadata.google.internal" ||
            host == "metadata")
        {
            return new EndpointValidationResult(false, null, "ENDPOINT_INTERNAL_HOST_BLOCKED",
                "Private, local, or internal metadata hostnames are not permitted as external connector destinations.");
        }

        // Direct IP literal check
        if (IPAddress.TryParse(host, out var literalIp))
        {
            if (IsBlockedIpAddress(literalIp, allowLoopback: !isProd && options.AllowLoopbackTestEndpoints))
            {
                return new EndpointValidationResult(false, null, "ENDPOINT_PRIVATE_IP_BLOCKED",
                    "Private, link-local, loopback, or internal IP destinations are not permitted.");
            }
            return new EndpointValidationResult(true, uri, null, null);
        }

        // DNS resolution check against private/internal/link-local/loopback IPs (guards against DNS rebinding to internal IPs)
        try
        {
            var addresses = dnsResolver != null
                ? await dnsResolver(host, cancellationToken)
                : await Dns.GetHostAddressesAsync(host, cancellationToken);

            if (addresses.Length > 0)
            {
                foreach (var addr in addresses)
                {
                    if (IsBlockedIpAddress(addr, allowLoopback: false))
                    {
                        return new EndpointValidationResult(false, null, "ENDPOINT_DNS_PRIVATE_IP_BLOCKED",
                            "External connector destination resolved to a private, loopback, or link-local IP address and was blocked.");
                    }
                }
            }
        }
        catch (SocketException)
        {
            // When DNS cannot resolve (e.g. unit-test custom HttpMessageHandler using synthetic *.test / offline host),
            // do not fail-open on private IPs; real socket connections will still enforce IP checks via ConnectCallback.
        }

        return new EndpointValidationResult(true, uri, null, null);
    }

    public static SocketsHttpHandler CreateHardenedHandler(bool allowLoopbackForNonProd)
    {
        return new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            PooledConnectionLifetime = TimeSpan.FromMinutes(2),
            ConnectTimeout = TimeSpan.FromSeconds(15),
            ConnectCallback = async (context, ct) =>
            {
                var host = context.DnsEndPoint.Host;
                IPAddress[] addresses;
                if (IPAddress.TryParse(host, out var literal))
                {
                    addresses = [literal];
                }
                else
                {
                    addresses = await Dns.GetHostAddressesAsync(host, ct);
                }

                if (addresses.Length == 0)
                    throw new HttpRequestException($"No IP addresses resolved for external host '{host}'.");

                foreach (var ip in addresses)
                {
                    if (IsBlockedIpAddress(ip, allowLoopback: allowLoopbackForNonProd))
                    {
                        throw new HttpRequestException("Connection blocked by external endpoint IP security policy (DNS rebinding / private IP protection).");
                    }
                }

                Exception? lastEx = null;
                foreach (var ip in addresses)
                {
                    var socket = new Socket(ip.AddressFamily, SocketType.Stream, ProtocolType.Tcp)
                    {
                        NoDelay = true
                    };
                    try
                    {
                        await socket.ConnectAsync(ip, context.DnsEndPoint.Port, ct);
                        return new NetworkStream(socket, ownsSocket: true);
                    }
                    catch (Exception ex)
                    {
                        socket.Dispose();
                        lastEx = ex;
                    }
                }

                throw new HttpRequestException("Failed to connect to validated external endpoint.", lastEx);
            }
        };
    }

    public static SocketsHttpHandler CreateProductionHardenedHandler()
        => CreateHardenedHandler(allowLoopbackForNonProd: false);

    public static SocketsHttpHandler CreateNonProductionHardenedHandler(ExternalConnectorOptions options)
        => CreateHardenedHandler(allowLoopbackForNonProd: options.AllowLoopbackTestEndpoints);

    public static async Task<string> ReadBoundedResponseBodyAsync(
        HttpContent content,
        int maxBytes,
        CancellationToken cancellationToken)
    {
        await using var stream = await content.ReadAsStreamAsync(cancellationToken);
        var buffer = new byte[Math.Min(8192, Math.Max(1024, maxBytes))];
        using var ms = new MemoryStream(Math.Min(maxBytes, 16384));
        int totalRead = 0;
        while (totalRead < maxBytes)
        {
            var toRead = Math.Min(buffer.Length, maxBytes - totalRead);
            var read = await stream.ReadAsync(buffer.AsMemory(0, toRead), cancellationToken);
            if (read <= 0) break;
            ms.Write(buffer, 0, read);
            totalRead += read;
        }
        return Encoding.UTF8.GetString(ms.GetBuffer(), 0, (int)ms.Length);
    }

    public static bool IsRedirectStatus(int statusCode)
        => statusCode is >= 300 and <= 399;

    public static bool IsLoopbackHostNameOrIp(string normalizedHost, Uri uri)
    {
        if (uri.IsLoopback ||
            string.Equals(normalizedHost, "localhost", StringComparison.OrdinalIgnoreCase) ||
            normalizedHost.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return IPAddress.TryParse(normalizedHost, out var ip) && IPAddress.IsLoopback(ip);
    }

    public static bool IsBlockedIpAddress(IPAddress address, bool allowLoopback)
    {
        if (address.IsIPv4MappedToIPv6)
        {
            address = address.MapToIPv4();
        }

        if (IPAddress.IsLoopback(address))
        {
            return !allowLoopback;
        }

        if (address.AddressFamily == AddressFamily.InterNetwork)
        {
            var b = address.GetAddressBytes();
            // 0.0.0.0/8 (unspecified / this network)
            if (b[0] == 0) return true;
            // 10.0.0.0/8 (RFC1918)
            if (b[0] == 10) return true;
            // 100.64.0.0/10 (CGNAT / Alibaba metadata 100.100.100.200)
            if (b[0] == 100 && b[1] >= 64 && b[1] <= 127) return true;
            // 127.0.0.0/8 (loopback)
            if (b[0] == 127) return !allowLoopback;
            // 169.254.0.0/16 (link-local / AWS/Azure/GCP metadata 169.254.169.254)
            if (b[0] == 169 && b[1] == 254) return true;
            // 172.16.0.0/12 (RFC1918)
            if (b[0] == 172 && b[1] >= 16 && b[1] <= 31) return true;
            // 192.168.0.0/16 (RFC1918)
            if (b[0] == 192 && b[1] == 168) return true;
            // 224.0.0.0/4 (multicast) and 240.0.0.0/4 (reserved/broadcast)
            if (b[0] >= 224) return true;
            return false;
        }

        if (address.AddressFamily == AddressFamily.InterNetworkV6)
        {
            if (address.Equals(IPAddress.IPv6Any) || address.Equals(IPAddress.IPv6None)) return true;
            if (address.IsIPv6LinkLocal || address.IsIPv6SiteLocal || address.IsIPv6Multicast) return true;
            var b = address.GetAddressBytes();
            // fc00::/7 (Unique Local Address / AWS IPv6 metadata fd00:ec2::254)
            if ((b[0] & 0xFE) == 0xFC) return true;
            return false;
        }

        return true;
    }
}

/// <summary>
/// MDM-5.2 (F02-R01): Environment-isolated HTTP client factory guaranteeing that Production
/// and Non-Production contract-test socket pools never share loopback permissions.
/// Production clients ALWAYS reject loopback at the socket ConnectCallback layer, even if
/// ExternalConnectors:AllowLoopbackTestEndpoints=true for non-Production contract testing.
/// </summary>
public interface IExternalConnectorHttpClientFactory
{
    HttpClient GetClient(IntegrationEnvironment environment);
}

public sealed class ExternalConnectorHttpClientFactory : IExternalConnectorHttpClientFactory, IDisposable
{
    private readonly HttpClient _productionClient;
    private readonly HttpClient _nonProductionClient;

    public ExternalConnectorHttpClientFactory(ExternalConnectorOptions options)
    {
        _productionClient = new HttpClient(ExternalEndpointSecurityPolicy.CreateProductionHardenedHandler());
        _nonProductionClient = new HttpClient(ExternalEndpointSecurityPolicy.CreateNonProductionHardenedHandler(options));
    }

    public ExternalConnectorHttpClientFactory(HttpClient sharedTestClient)
    {
        _productionClient = sharedTestClient;
        _nonProductionClient = sharedTestClient;
    }

    public HttpClient GetClient(IntegrationEnvironment environment)
        => environment == IntegrationEnvironment.Production ? _productionClient : _nonProductionClient;

    public void Dispose()
    {
        _productionClient.Dispose();
        if (!ReferenceEquals(_nonProductionClient, _productionClient))
        {
            _nonProductionClient.Dispose();
        }
    }
}
