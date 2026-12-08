using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Warehouse3PL.Application.Common.Interfaces;

namespace Warehouse3PL.Infrastructure.BackgroundJobs;

/// <summary>
/// MDM-5.1D: Periodic background worker sweeping pending and lease-expired IntegrationOutboxEvents
/// using PostgreSQL FOR UPDATE SKIP LOCKED via IIntegrationHubService.
/// </summary>
public sealed class IntegrationOutboxWorker : BackgroundService
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<IntegrationOutboxWorker> _logger;
    private readonly string _workerId = $"outbox-worker-{Environment.MachineName}-{Guid.NewGuid():N}"[..36];

    public IntegrationOutboxWorker(
        IServiceScopeFactory scopeFactory,
        ILogger<IntegrationOutboxWorker> logger)
    {
        _scopeFactory = scopeFactory;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(10));
        while (!stoppingToken.IsCancellationRequested && await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                using var scope = _scopeFactory.CreateScope();
                var hub = scope.ServiceProvider.GetRequiredService<IIntegrationHubService>();
                var sweep = await hub.ProcessPendingBatchAsync(_workerId, batchSize: 20, cancellationToken: stoppingToken);
                if (sweep.ClaimedCount > 0)
                {
                    _logger.LogInformation(
                        "IntegrationOutboxWorker '{WorkerId}' swept {Claimed} events (succeeded={Succeeded}, retry={Retry}, dlq={Dlq}, recovered={Recovered}).",
                        _workerId, sweep.ClaimedCount, sweep.SucceededCount, sweep.RetryScheduledCount, sweep.DeadLetteredCount, sweep.LeasesRecoveredCount);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "IntegrationOutboxWorker '{WorkerId}' sweep encountered an error.", _workerId);
            }
        }
    }
}
