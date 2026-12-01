using Warehouse3PL.Domain.Entities.Catalog;
using Warehouse3PL.Domain.Entities.Facilities;
using Warehouse3PL.Domain.Entities.Outbound;
using Warehouse3PL.Domain.Enums;
using Warehouse3PL.Domain.Exceptions;

namespace Warehouse3PL.Application.Features.Outbound.Picking;

/// <summary>
/// Shared wave policy validation helper enforced consistently across wave planning,
/// automatic release (AutoReleaseOnCreate), and manual release (ReleasePickWaveCommand).
/// Validates eligibility, workload ceilings, and task-level grouping segregation.
/// </summary>
public static class WavePolicyValidator
{
    public static void ValidateWaveForPolicy(
        PickWave wave,
        WavePolicy? effectivePolicy,
        DateTime nowUtc,
        IReadOnlyDictionary<Guid, Location>? locationsById = null,
        IReadOnlyDictionary<Guid, Item>? itemsById = null)
    {
        ArgumentNullException.ThrowIfNull(wave);

        var activeTasks = wave.Tasks
            .Where(t => !t.IsDeleted && t.Status != PickTaskStatus.Cancelled)
            .ToList();

        if (activeTasks.Count == 0)
        {
            throw new InvalidDomainStateException($"Pick wave '{wave.WaveNumber}' has no active pick tasks and cannot be planned or released.");
        }

        // Always enforce explicit wave ZoneId / TempClass boundaries against actual tasks
        if (wave.ZoneId.HasValue)
        {
            foreach (var task in activeTasks)
            {
                var loc = ResolveLocation(task, locationsById, wave.WaveNumber);
                if (loc.ZoneId != wave.ZoneId.Value)
                {
                    throw new ValidationException(nameof(wave.ZoneId),
                        $"Pick wave '{wave.WaveNumber}' contains pick task '{task.Id}' outside wave ZoneId '{wave.ZoneId.Value}'.");
                }
            }
        }

        if (wave.TempClass.HasValue)
        {
            foreach (var task in activeTasks)
            {
                var item = ResolveItem(task, itemsById, wave.WaveNumber);
                if (item.StorageTempClass != wave.TempClass.Value)
                {
                    throw new ValidationException(nameof(wave.TempClass),
                        $"Pick wave '{wave.WaveNumber}' contains pick task '{task.Id}' with StorageTempClass '{item.StorageTempClass}' outside wave TempClass '{wave.TempClass.Value}'.");
                }
            }
        }

        if (effectivePolicy == null)
        {
            return;
        }

        if (effectivePolicy.PickingMethod != PickingMethod.Discrete)
        {
            throw new ValidationException(nameof(effectivePolicy.PickingMethod),
                $"WavePolicy '{effectivePolicy.Name}' specifies unsupported PickingMethod '{effectivePolicy.PickingMethod}'.");
        }

        if (effectivePolicy.AllowedWaveType.HasValue && wave.WaveType != effectivePolicy.AllowedWaveType.Value)
        {
            throw new ValidationException(nameof(wave.WaveType),
                $"Wave type '{wave.WaveType}' is disallowed by effective WavePolicy '{effectivePolicy.Name}'. Only '{effectivePolicy.AllowedWaveType.Value}' is permitted.");
        }

        if (!effectivePolicy.AllowPartialAllocatedOrders &&
            wave.WaveOrders.Any(wo => wo.OutboundOrder?.Status == OutboundOrderStatus.PartiallyAllocated))
        {
            throw new ValidationException(nameof(effectivePolicy.AllowPartialAllocatedOrders),
                $"Pick wave '{wave.WaveNumber}' contains a partially allocated order disallowed by effective WavePolicy '{effectivePolicy.Name}'.");
        }

        if (effectivePolicy.ShippingCutoffTimeUtc.HasValue)
        {
            var cutoffUtc = nowUtc.Date + effectivePolicy.ShippingCutoffTimeUtc.Value;
            if (cutoffUtc < nowUtc) cutoffUtc = cutoffUtc.AddDays(1);
            var lateOrder = wave.WaveOrders
                .Select(wo => wo.OutboundOrder)
                .FirstOrDefault(o => o?.RequiredShipDateUtc.HasValue == true && o.RequiredShipDateUtc.Value > cutoffUtc);
            if (lateOrder != null)
            {
                throw new ValidationException(nameof(effectivePolicy.ShippingCutoffTimeUtc),
                    $"Order '{lateOrder.OrderNumber}' exceeds effective WavePolicy '{effectivePolicy.Name}' shipping cutoff ({cutoffUtc:O}).");
            }
        }

        if (wave.WaveOrders.Count > effectivePolicy.MaxOrdersPerWave)
        {
            throw new ValidationException(nameof(effectivePolicy.MaxOrdersPerWave),
                $"Pick wave '{wave.WaveNumber}' ({wave.WaveOrders.Count} orders) exceeds effective WavePolicy '{effectivePolicy.Name}' MaxOrdersPerWave ({effectivePolicy.MaxOrdersPerWave}).");
        }

        var distinctLines = activeTasks.Select(t => t.OutboundOrderLineId).Distinct().Count();
        if (effectivePolicy.MaxOrderLinesPerWave.HasValue && distinctLines > effectivePolicy.MaxOrderLinesPerWave.Value)
        {
            throw new ValidationException(nameof(effectivePolicy.MaxOrderLinesPerWave),
                $"Pick wave '{wave.WaveNumber}' ({distinctLines} lines) exceeds effective WavePolicy '{effectivePolicy.Name}' MaxOrderLinesPerWave ({effectivePolicy.MaxOrderLinesPerWave.Value}).");
        }

        var totalUnits = activeTasks.Sum(t => t.QuantityToPick);
        if (effectivePolicy.MaxUnitsPerWave.HasValue && totalUnits > effectivePolicy.MaxUnitsPerWave.Value)
        {
            throw new ValidationException(nameof(effectivePolicy.MaxUnitsPerWave),
                $"Pick wave '{wave.WaveNumber}' ({totalUnits} units) exceeds effective WavePolicy '{effectivePolicy.Name}' MaxUnitsPerWave ({effectivePolicy.MaxUnitsPerWave.Value}).");
        }

        // C01: Enforce grouping restrictions against EVERY actual generated pick task
        if (effectivePolicy.GroupingCriteria is WaveGroupingCriteria.ByZone or WaveGroupingCriteria.ByZoneAndTempClass)
        {
            var taskZones = new HashSet<Guid>();
            foreach (var task in activeTasks)
            {
                var loc = ResolveLocation(task, locationsById, wave.WaveNumber);
                if (!loc.ZoneId.HasValue || loc.ZoneId.Value == Guid.Empty)
                {
                    throw new ValidationException(nameof(effectivePolicy.GroupingCriteria),
                        $"Pick wave '{wave.WaveNumber}' contains pick task '{task.Id}' at unzoned location '{loc.LocationCode}', violating WavePolicy '{effectivePolicy.Name}' zone grouping '{effectivePolicy.GroupingCriteria}'.");
                }

                taskZones.Add(loc.ZoneId.Value);
            }

            if (taskZones.Count > 1)
            {
                throw new ValidationException(nameof(effectivePolicy.GroupingCriteria),
                    $"Pick wave '{wave.WaveNumber}' pick tasks span {taskZones.Count} zones, violating effective WavePolicy '{effectivePolicy.Name}' grouping criteria '{effectivePolicy.GroupingCriteria}'.");
            }
        }

        if (effectivePolicy.GroupingCriteria is WaveGroupingCriteria.ByTempClass or WaveGroupingCriteria.ByZoneAndTempClass)
        {
            var taskTempClasses = new HashSet<StorageTempClass>();
            foreach (var task in activeTasks)
            {
                var item = ResolveItem(task, itemsById, wave.WaveNumber);
                taskTempClasses.Add(item.StorageTempClass);
            }

            if (taskTempClasses.Count > 1)
            {
                throw new ValidationException(nameof(effectivePolicy.GroupingCriteria),
                    $"Pick wave '{wave.WaveNumber}' pick tasks span {taskTempClasses.Count} temperature classes ({string.Join(", ", taskTempClasses)}), violating effective WavePolicy '{effectivePolicy.Name}' grouping criteria '{effectivePolicy.GroupingCriteria}'.");
            }
        }
    }

    private static Location ResolveLocation(
        PickTask task,
        IReadOnlyDictionary<Guid, Location>? locationsById,
        string waveNumber)
    {
        if (task.SourceLocation != null)
        {
            return task.SourceLocation;
        }

        if (locationsById != null && locationsById.TryGetValue(task.SourceLocationId, out var loc))
        {
            return loc;
        }

        throw new InvalidDomainStateException(
            $"Pick wave '{waveNumber}' task '{task.Id}' is missing authoritative SourceLocation metadata required for policy validation.");
    }

    private static Item ResolveItem(
        PickTask task,
        IReadOnlyDictionary<Guid, Item>? itemsById,
        string waveNumber)
    {
        if (task.Item != null)
        {
            return task.Item;
        }

        if (itemsById != null && itemsById.TryGetValue(task.ItemId, out var item))
        {
            return item;
        }

        throw new InvalidDomainStateException(
            $"Pick wave '{waveNumber}' task '{task.Id}' is missing authoritative Item metadata required for policy validation.");
    }
}
