using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Warehouse3PL.Application.Common.Interfaces;
using Warehouse3PL.Application.Features.Outbound.Picking;
using Warehouse3PL.Domain.Entities.Catalog;
using Warehouse3PL.Domain.Entities.Facilities;
using Warehouse3PL.Domain.Entities.Outbound;
using Warehouse3PL.Domain.Enums;
using Warehouse3PL.Domain.Exceptions;

namespace Warehouse3PL.Infrastructure.Services.Picking;

/// <summary>
/// Coordinated outbound fulfillment wave generation engine.
/// Selects eligible allocated orders, enforces multi-tenancy and thermal boundaries, prevents conflicting active wave assignments,
/// coordinates task generation from active allocations, and executes serpentine route optimization.
/// DB-SPEC-3PL-2026 Phase 4.3 Step 2.
/// </summary>
public class PickWaveGenerator : IPickWaveGenerator
{
    private readonly IApplicationDbContext _context;
    private readonly IPickTaskGenerator _taskGenerator;
    private readonly IPickRouteOptimizer _routeOptimizer;
    private readonly ILogger<PickWaveGenerator> _logger;

    public PickWaveGenerator(
        IApplicationDbContext context,
        IPickTaskGenerator taskGenerator,
        IPickRouteOptimizer routeOptimizer,
        ILogger<PickWaveGenerator> logger)
    {
        _context = context;
        _taskGenerator = taskGenerator;
        _routeOptimizer = routeOptimizer;
        _logger = logger;
    }

    public async Task<PickWaveGenerationResult> GenerateWaveAsync(
        PickWaveGenerationRequest request,
        CancellationToken cancellationToken = default)
    {
        if (request == null) throw new ArgumentNullException(nameof(request));

        if (request.ClientId == Guid.Empty)
        {
            throw new ValidationException(nameof(request.ClientId), "ClientId must be a valid non-empty GUID.");
        }

        if (request.FacilityId == Guid.Empty)
        {
            throw new ValidationException(nameof(request.FacilityId), "FacilityId must be a valid non-empty GUID.");
        }

        if (request.WaveType == PickWaveType.ZonePick && !request.ZoneId.HasValue)
        {
            throw new ValidationException(nameof(request.ZoneId), "ZoneId is required when generating a ZonePick wave.");
        }

        if (request.WaveType == PickWaveType.DiscreteOrder && request.OrderIds?.Count > 1)
        {
            throw new ValidationException(nameof(request.OrderIds),
                "DiscreteOrder wave type only supports a single order per wave.");
        }

        // 0. Resolve effective WavePolicy (ClientOverride > FacilityDefault)
        var nowUtc = DateTime.UtcNow;
        var wavePolicy = await _context.WavePolicies
            .AsNoTracking()
            .Where(p => p.FacilityId == request.FacilityId &&
                        !p.IsDeleted &&
                        p.IsActive &&
                        p.EffectiveFromUtc <= nowUtc &&
                        (!p.EffectiveToUtc.HasValue || p.EffectiveToUtc.Value >= nowUtc) &&
                        (p.ClientId == request.ClientId || p.ClientId == null))
            .OrderBy(p => p.ClientId.HasValue ? 0 : 1)
            .ThenBy(p => p.Priority)
            .ThenBy(p => p.Id)
            .FirstOrDefaultAsync(cancellationToken);

        if (wavePolicy != null)
        {
            if (wavePolicy.PickingMethod != PickingMethod.Discrete)
            {
                throw new ValidationException(nameof(wavePolicy.PickingMethod),
                    $"WavePolicy '{wavePolicy.Name}' specifies unsupported PickingMethod '{wavePolicy.PickingMethod}'.");
            }

            if (wavePolicy.AllowedWaveType.HasValue && request.WaveType != wavePolicy.AllowedWaveType.Value)
            {
                throw new ValidationException(nameof(request.WaveType),
                    $"Wave type '{request.WaveType}' is disallowed by active WavePolicy '{wavePolicy.Name}'. Only '{wavePolicy.AllowedWaveType.Value}' is permitted.");
            }
        }

        // 1. Identify orders already assigned to conflicting active waves (Planning, Released, InProgress)
        var activeWaveOrderIds = await _context.PickWaveOrders
            .Where(pwo => (pwo.PickWave.Status == PickWaveStatus.Planning ||
                           pwo.PickWave.Status == PickWaveStatus.Released ||
                           pwo.PickWave.Status == PickWaveStatus.InProgress) &&
                          !pwo.PickWave.IsDeleted)
            .Select(pwo => pwo.OutboundOrderId)
            .Distinct()
            .ToListAsync(cancellationToken);

        // 2. Query candidate orders with active allocations
        var ordersQuery = _context.OutboundOrders
            .Where(o => o.ClientId == request.ClientId &&
                        o.FacilityId == request.FacilityId &&
                        !o.IsDeleted &&
                        o.Status != OutboundOrderStatus.OnHold &&
                        o.Status != OutboundOrderStatus.Cancelled &&
                        o.Status != OutboundOrderStatus.Completed &&
                        o.Status != OutboundOrderStatus.Draft);

        if (request.OrderIds != null && request.OrderIds.Count > 0)
        {
            // Explicit order list requested
            ordersQuery = ordersQuery.Where(o => request.OrderIds.Contains(o.Id));
        }

        var candidateOrders = await ordersQuery
            .Include(o => o.Allocations)
                .ThenInclude(a => a.Item)
            .Include(o => o.Allocations)
                .ThenInclude(a => a.Location)
            .ToListAsync(cancellationToken);

        // Validate explicit requested orders against active waves and eligibility
        if (request.OrderIds != null && request.OrderIds.Count > 0)
        {
            foreach (var requestedId in request.OrderIds)
            {
                var matched = candidateOrders.FirstOrDefault(o => o.Id == requestedId);
                if (matched == null)
                {
                    // Check if order exists in another tenant or facility
                    var orderAnywhere = await _context.OutboundOrders
                        .IgnoreQueryFilters()
                        .FirstOrDefaultAsync(o => o.Id == requestedId, cancellationToken);

                    if (orderAnywhere != null && orderAnywhere.ClientId != request.ClientId)
                    {
                        throw new DomainException($"Cross-tenant order '{orderAnywhere.OrderNumber}' cannot be added to wave.");
                    }

                    if (orderAnywhere != null && orderAnywhere.FacilityId != request.FacilityId)
                    {
                        throw new DomainException($"Cross-facility order '{orderAnywhere.OrderNumber}' cannot be added to wave.");
                    }

                    throw new DomainException($"Order ID '{requestedId}' is not eligible for wave generation (may be OnHold, Cancelled, Completed, or non-existent).");
                }

                if (activeWaveOrderIds.Contains(requestedId))
                {
                    throw new InvalidDomainStateException(
                        $"Order '{matched.OrderNumber}' is already assigned to an active pick wave.");
                }
            }
        }
        else
        {
            // Filter out orders that are already assigned to active waves
            candidateOrders = candidateOrders
                .Where(o => !activeWaveOrderIds.Contains(o.Id))
                .ToList();
        }

        // Must have active allocations
        candidateOrders = candidateOrders
            .Where(o => o.Allocations.Any(a => a.ActiveAllocatedQuantity > 0 &&
                                              (a.Status == AllocationStatus.Allocated || a.Status == AllocationStatus.PartiallyPicked) &&
                                              !a.IsDeleted))
            .ToList();

        if (wavePolicy != null)
        {
            if (!wavePolicy.AllowPartialAllocatedOrders)
            {
                if (request.OrderIds is { Count: > 0 })
                {
                    var partialExplicit = candidateOrders.FirstOrDefault(o => o.Status == OutboundOrderStatus.PartiallyAllocated);
                    if (partialExplicit != null)
                    {
                        throw new ValidationException(nameof(wavePolicy.AllowPartialAllocatedOrders),
                            $"Order '{partialExplicit.OrderNumber}' is partially allocated and disallowed by WavePolicy '{wavePolicy.Name}'.");
                    }
                }

                candidateOrders = candidateOrders
                    .Where(o => o.Status != OutboundOrderStatus.PartiallyAllocated)
                    .ToList();
            }

            if (wavePolicy.ShippingCutoffTimeUtc.HasValue)
            {
                var cutoffUtc = nowUtc.Date + wavePolicy.ShippingCutoffTimeUtc.Value;
                if (cutoffUtc < nowUtc) cutoffUtc = cutoffUtc.AddDays(1);

                if (request.OrderIds is { Count: > 0 })
                {
                    var pastCutoff = candidateOrders.FirstOrDefault(o => o.RequiredShipDateUtc.HasValue && o.RequiredShipDateUtc.Value > cutoffUtc);
                    if (pastCutoff != null)
                    {
                        throw new ValidationException(nameof(wavePolicy.ShippingCutoffTimeUtc),
                            $"Order '{pastCutoff.OrderNumber}' RequiredShipDateUtc ({pastCutoff.RequiredShipDateUtc:O}) exceeds WavePolicy '{wavePolicy.Name}' shipping cutoff ({cutoffUtc:O}).");
                    }
                }

                candidateOrders = candidateOrders
                    .Where(o => !o.RequiredShipDateUtc.HasValue || o.RequiredShipDateUtc.Value <= cutoffUtc)
                    .ToList();
            }
        }

        // 3. Thermal zone segregation
        if (request.TempClass.HasValue)
        {
            candidateOrders = candidateOrders
                .Where(o => o.Allocations.Any(a => a.Item.StorageTempClass == request.TempClass.Value &&
                                                  a.ActiveAllocatedQuantity > 0))
                .ToList();
        }

        // 4. Warehouse zone segregation (for ZonePick)
        if (request.ZoneId.HasValue)
        {
            candidateOrders = candidateOrders
                .Where(o => o.Allocations.Any(a => a.Location.ZoneId == request.ZoneId.Value &&
                                                  a.ActiveAllocatedQuantity > 0))
                .ToList();
        }

        if (candidateOrders.Count == 0)
        {
            throw new DomainException("No eligible allocated orders found matching the wave generation criteria.");
        }

        // 5. Order Priority, Grouping (Segregation for ByZone/ByTempClass/ByZoneAndTempClass; Prioritization for ByPriority/None) & Date Sorting
        var groupingCriteria = wavePolicy?.GroupingCriteria ?? WaveGroupingCriteria.None;
        var prioritizedOrders = candidateOrders
            .OrderByDescending(o => o.Priority)
            .ThenBy(o => o.RequiredShipDateUtc ?? DateTime.MaxValue)
            .ThenBy(o => o.OrderDateUtc)
            .ToList();

        if (groupingCriteria is WaveGroupingCriteria.ByZone or WaveGroupingCriteria.ByTempClass or WaveGroupingCriteria.ByZoneAndTempClass)
        {
            IReadOnlyList<InventoryAllocation> GetWaveScopedAllocations(OutboundOrder o) =>
                o.Allocations
                    .Where(a => a.ActiveAllocatedQuantity > 0 &&
                                (a.Status == AllocationStatus.Allocated || a.Status == AllocationStatus.PartiallyPicked) &&
                                !a.IsDeleted &&
                                (!request.ZoneId.HasValue || a.Location?.ZoneId == request.ZoneId.Value) &&
                                (!request.TempClass.HasValue || a.Item?.StorageTempClass == request.TempClass.Value))
                    .ToList();

            bool IsOrderInternallyConsistent(OutboundOrder o, out Guid? singleZone, out StorageTempClass? singleTemp)
            {
                singleZone = null;
                singleTemp = null;
                var allocs = GetWaveScopedAllocations(o);
                if (allocs.Count == 0)
                {
                    return false;
                }

                if (groupingCriteria is WaveGroupingCriteria.ByZone or WaveGroupingCriteria.ByZoneAndTempClass)
                {
                    if (allocs.Any(a => a.Location?.ZoneId == null || a.Location.ZoneId == Guid.Empty))
                    {
                        return false;
                    }

                    var distinctZones = allocs.Select(a => a.Location!.ZoneId!.Value).Distinct().ToList();
                    if (distinctZones.Count != 1)
                    {
                        return false;
                    }

                    singleZone = distinctZones[0];
                }

                if (groupingCriteria is WaveGroupingCriteria.ByTempClass or WaveGroupingCriteria.ByZoneAndTempClass)
                {
                    if (allocs.Any(a => a.Item == null))
                    {
                        return false;
                    }

                    var distinctTemps = allocs.Select(a => a.Item!.StorageTempClass).Distinct().ToList();
                    if (distinctTemps.Count != 1)
                    {
                        return false;
                    }

                    singleTemp = distinctTemps[0];
                }

                return true;
            }

            if (request.OrderIds is { Count: > 0 })
            {
                foreach (var explicitOrder in prioritizedOrders)
                {
                    if (!IsOrderInternallyConsistent(explicitOrder, out _, out _))
                    {
                        throw new ValidationException(nameof(wavePolicy.GroupingCriteria),
                            $"Order '{explicitOrder.OrderNumber}' spans incompatible zones or temperature classes under WavePolicy '{wavePolicy!.Name}' grouping criteria '{groupingCriteria}'.");
                    }
                }
            }

            var consistentOrders = prioritizedOrders
                .Where(o => IsOrderInternallyConsistent(o, out _, out _))
                .ToList();

            if (consistentOrders.Count == 0)
            {
                throw new ValidationException(nameof(wavePolicy.GroupingCriteria),
                    $"No eligible allocated orders satisfy WavePolicy '{wavePolicy!.Name}' grouping criteria '{groupingCriteria}'.");
            }

            IsOrderInternallyConsistent(consistentOrders[0], out var seedZone, out var seedTemp);

            bool MatchesSeedGroup(OutboundOrder o)
            {
                if (!IsOrderInternallyConsistent(o, out var oz, out var ot))
                {
                    return false;
                }

                return groupingCriteria switch
                {
                    WaveGroupingCriteria.ByZone => oz == seedZone,
                    WaveGroupingCriteria.ByTempClass => ot == seedTemp,
                    WaveGroupingCriteria.ByZoneAndTempClass => oz == seedZone && ot == seedTemp,
                    _ => true
                };
            }

            if (request.OrderIds is { Count: > 0 } && prioritizedOrders.Any(o => !MatchesSeedGroup(o)))
            {
                throw new ValidationException(nameof(wavePolicy.GroupingCriteria),
                    $"Explicitly requested orders violate WavePolicy '{wavePolicy!.Name}' grouping segregation '{groupingCriteria}'.");
            }

            prioritizedOrders = consistentOrders.Where(MatchesSeedGroup).ToList();
        }

        // Limit order count based on wave type & effective WavePolicy (request cannot bypass policy limits)
        int policyMaxOrders = wavePolicy?.MaxOrdersPerWave ?? 20;
        int requestedMax = request.MaxOrders ?? policyMaxOrders;
        int maxOrdersToTake = request.WaveType switch
        {
            PickWaveType.DiscreteOrder => 1,
            _ => Math.Min(requestedMax, policyMaxOrders)
        };

        var selectedOrders = new List<OutboundOrder>();
        int runningLines = 0;
        decimal runningUnits = 0m;

        foreach (var ord in prioritizedOrders)
        {
            if (selectedOrders.Count >= maxOrdersToTake)
            {
                break;
            }

            var activeAllocs = ord.Allocations
                .Where(a => a.ActiveAllocatedQuantity > 0 &&
                            (a.Status == AllocationStatus.Allocated || a.Status == AllocationStatus.PartiallyPicked) &&
                            !a.IsDeleted &&
                            (!request.ZoneId.HasValue || a.Location.ZoneId == request.ZoneId.Value) &&
                            (!request.TempClass.HasValue || a.Item.StorageTempClass == request.TempClass.Value))
                .ToList();

            var orderLinesCount = activeAllocs.Select(a => a.OutboundOrderLineId).Distinct().Count();
            var orderUnits = activeAllocs.Sum(a => a.ActiveAllocatedQuantity);

            if (wavePolicy?.MaxOrderLinesPerWave.HasValue == true &&
                runningLines + orderLinesCount > wavePolicy.MaxOrderLinesPerWave.Value)
            {
                if (selectedOrders.Count == 0 && request.OrderIds?.Count > 0)
                {
                    throw new ValidationException(nameof(wavePolicy.MaxOrderLinesPerWave),
                        $"Order '{ord.OrderNumber}' ({orderLinesCount} lines) exceeds WavePolicy '{wavePolicy.Name}' MaxOrderLinesPerWave ({wavePolicy.MaxOrderLinesPerWave.Value}).");
                }
                continue;
            }

            if (wavePolicy?.MaxUnitsPerWave.HasValue == true &&
                runningUnits + orderUnits > wavePolicy.MaxUnitsPerWave.Value)
            {
                if (selectedOrders.Count == 0 && request.OrderIds?.Count > 0)
                {
                    throw new ValidationException(nameof(wavePolicy.MaxUnitsPerWave),
                        $"Order '{ord.OrderNumber}' ({orderUnits} units) exceeds WavePolicy '{wavePolicy.Name}' MaxUnitsPerWave ({wavePolicy.MaxUnitsPerWave.Value}).");
                }
                continue;
            }

            selectedOrders.Add(ord);
            runningLines += orderLinesCount;
            runningUnits += orderUnits;
        }

        if (selectedOrders.Count == 0)
        {
            throw new DomainException("No eligible orders fit within the active WavePolicy workload limits.");
        }

        // 6. Build PickWave Aggregate
        var waveNumber = string.IsNullOrWhiteSpace(request.WaveNumber)
            ? $"WAVE-{DateTime.UtcNow:yyyyMMdd}-{Guid.NewGuid().ToString("N")[..6].ToUpper()}"
            : request.WaveNumber.Trim();

        var wave = new PickWave
        {
            Id = Guid.NewGuid(),
            ClientId = request.ClientId,
            FacilityId = request.FacilityId,
            WaveNumber = waveNumber,
            WaveType = request.WaveType,
            Status = PickWaveStatus.Planning,
            Priority = request.Priority ?? selectedOrders.Max(o => o.Priority),
            ZoneId = request.ZoneId,
            TempClass = request.TempClass
        };

        // Add WaveOrders
        int seq = 1;
        foreach (var order in selectedOrders)
        {
            wave.WaveOrders.Add(new PickWaveOrder
            {
                Id = Guid.NewGuid(),
                PickWaveId = wave.Id,
                OutboundOrderId = order.Id,
                SequenceNumber = seq++,
                PickWave = wave,
                OutboundOrder = order
            });
        }

        // 7. Generate Tasks from Active Allocations
        var taskGenResult = await _taskGenerator.GenerateTasksForWaveAsync(wave, cancellationToken);
        foreach (var task in taskGenResult.GeneratedTasks)
        {
            task.PickWave = wave;
            wave.Tasks.Add(task);
        }

        if (wave.Tasks.Count == 0)
        {
            throw new DomainException($"No pick tasks could be generated for wave '{waveNumber}' from selected orders.");
        }

        // 8. Load authoritative task locations & items, enforce shared WavePolicy validation against actual generated tasks, and optimize route
        var locationIds = wave.Tasks.Select(t => t.SourceLocationId).Distinct().ToList();
        var locations = await _context.Locations
            .Where(l => locationIds.Contains(l.Id))
            .Include(l => l.Locks)
            .ToDictionaryAsync(l => l.Id, l => l, cancellationToken);

        Dictionary<Guid, Item>? itemsById = null;
        var missingItemIds = wave.Tasks.Where(t => t.Item == null).Select(t => t.ItemId).Distinct().ToList();
        if (missingItemIds.Count > 0)
        {
            itemsById = await _context.Items
                .IgnoreQueryFilters()
                .AsNoTracking()
                .Where(i => missingItemIds.Contains(i.Id))
                .ToDictionaryAsync(i => i.Id, i => i, cancellationToken);
        }

        WavePolicyValidator.ValidateWaveForPolicy(wave, wavePolicy, nowUtc, locations, itemsById);

        var routeResult = _routeOptimizer.OptimizeRoute(wave.Tasks.ToList(), locations);

        if (wavePolicy?.AutoReleaseOnCreate == true)
        {
            if (!request.ActorUserId.HasValue || request.ActorUserId.Value == Guid.Empty)
            {
                throw new ForbiddenException("WavePolicy AutoReleaseOnCreate requires an authenticated actor identity.");
            }

            wave.Release(request.ActorUserId.Value);
            wave.Version++;
        }

        _logger.LogInformation(
            "Generated Wave '{WaveNumber}' ({WaveType}) with {Orders} orders, {Tasks} tasks, {Units} units. Route Stops: {Stops}, Distance: {Distance:F1}m",
            wave.WaveNumber, wave.WaveType, wave.WaveOrders.Count, wave.Tasks.Count,
            wave.Tasks.Sum(t => t.QuantityToPick), routeResult.TotalStops, routeResult.EstimatedTravelMeters);

        return new PickWaveGenerationResult
        {
            Wave = wave,
            Tasks = wave.Tasks.ToList(),
            Route = routeResult
        };
    }
}

