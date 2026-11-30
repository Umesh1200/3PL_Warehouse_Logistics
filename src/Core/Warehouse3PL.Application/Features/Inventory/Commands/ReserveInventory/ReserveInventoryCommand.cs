using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Warehouse3PL.Application.Common.Interfaces;
using Warehouse3PL.Application.Common.Security;
using Warehouse3PL.Domain.Entities.Inventory;
using Warehouse3PL.Domain.Enums;
using Warehouse3PL.Domain.Exceptions;
using ValidationException = Warehouse3PL.Domain.Exceptions.ValidationException;

namespace Warehouse3PL.Application.Features.Inventory.Commands.ReserveInventory;

public record ReserveInventoryCommand : IRequest<bool>
{
    public Guid ClientId { get; init; }
    public Guid FacilityId { get; init; }
    public Guid ItemId { get; init; }
    public Guid LocationId { get; init; }
    public Guid? LotId { get; init; }
    public decimal Quantity { get; init; }
    public string ReferenceType { get; init; } = "ORDER";
    public Guid? ReferenceId { get; init; }
}

public class ReserveInventoryCommandValidator : AbstractValidator<ReserveInventoryCommand>
{
    public ReserveInventoryCommandValidator()
    {
        RuleFor(x => x.ClientId).NotEmpty();
        RuleFor(x => x.FacilityId).NotEmpty();
        RuleFor(x => x.ItemId).NotEmpty();
        RuleFor(x => x.LocationId).NotEmpty();
        RuleFor(x => x.Quantity).GreaterThan(0);
    }
}

public class ReserveInventoryCommandHandler : IRequestHandler<ReserveInventoryCommand, bool>
{
    private readonly IApplicationDbContext _context;
    private readonly ICurrentUserContext _currentUser;
    private readonly WarehouseOperationalAuthorization _operationalAuth;

    public ReserveInventoryCommandHandler(
        IApplicationDbContext context,
        ICurrentUserContext currentUser,
        WarehouseOperationalAuthorization operationalAuth)
    {
        _context = context;
        _currentUser = currentUser;
        _operationalAuth = operationalAuth;
    }

    public async Task<bool> Handle(ReserveInventoryCommand request, CancellationToken cancellationToken)
    {
        await _operationalAuth.ValidateClientFacilityAccessAsync(
            request.ClientId, request.FacilityId, cancellationToken);

        return await _context.ExecuteWithItemLifecycleLockAsync(request.ClientId, request.ItemId, async () =>
        {
            var item = await _context.Items
                .IgnoreQueryFilters()
                .AsNoTracking()
                .FirstOrDefaultAsync(i => i.Id == request.ItemId && i.ClientId == request.ClientId && !i.IsDeleted, cancellationToken);

            if (item == null || item.Status != ItemStatus.Active)
            {
                throw new DomainException($"Item '{request.ItemId}' is inactive or deleted and cannot be reserved.", "ITEM_INACTIVE");
            }

            var stockId = await _context.StockOnHand
                .AsNoTracking()
                .Where(s =>
                    s.ClientId == request.ClientId &&
                    s.FacilityId == request.FacilityId &&
                    s.ItemId == request.ItemId &&
                    s.LocationId == request.LocationId &&
                    s.LotId == request.LotId)
                .Select(s => (Guid?)s.Id)
                .FirstOrDefaultAsync(cancellationToken);

            await using var stockLock = stockId.HasValue
                ? await _context.AcquireStockAllocationLocksAsync([stockId.Value], cancellationToken)
                : null;

            var stock = await _context.StockOnHand
                .Include(s => s.Lot)
                .FirstOrDefaultAsync(s =>
                    s.ClientId == request.ClientId &&
                    s.FacilityId == request.FacilityId &&
                    s.ItemId == request.ItemId &&
                    s.LocationId == request.LocationId &&
                    s.LotId == request.LotId, cancellationToken);

            if (stock == null)
            {
                throw new ValidationException(nameof(request.Quantity),
                    $"Cannot reserve inventory. Available: 0, Requested: {request.Quantity}.");
            }

            if (stock.Lot != null)
            {
                if (stock.Lot.QaStatus != LotQaStatus.Released)
                {
                    throw new DomainException($"Lot '{stock.Lot.LotNumber}' is in QA status '{stock.Lot.QaStatus}' and cannot be reserved.", "LOT_QA_HOLD");
                }
                if (stock.Lot.IsExpired)
                {
                    throw new DomainException($"Lot '{stock.Lot.LotNumber}' is expired and cannot be reserved.", "LOT_EXPIRED");
                }
            }

            if (stock.QtyAvailable < request.Quantity)
            {
                throw new ValidationException(nameof(request.Quantity),
                    $"Cannot reserve inventory. Available: {stock.QtyAvailable}, Requested: {request.Quantity}.");
            }

            // State transition
            stock.QtyAvailable -= request.Quantity;
            stock.QtyReserved += request.Quantity;
            stock.Version++;

            // Record transaction
            var transaction = new InventoryTransaction
            {
                ClientId = request.ClientId,
                FacilityId = request.FacilityId,
                ItemId = request.ItemId,
                LotId = request.LotId,
                FromLocationId = request.LocationId,
                ToLocationId = request.LocationId,
                TxType = InventoryTxType.StatusChange,
                Quantity = request.Quantity,
                ReferenceType = request.ReferenceType,
                ReferenceId = request.ReferenceId,
                UserId = _currentUser.UserId,
                Notes = $"Stock reserved for {request.ReferenceType} {request.ReferenceId}",
                TxTimestamp = DateTime.UtcNow
            };

            _context.InventoryTransactions.Add(transaction);
            await _context.SaveChangesAsync(cancellationToken);
            return true;
        }, cancellationToken);
    }
}
