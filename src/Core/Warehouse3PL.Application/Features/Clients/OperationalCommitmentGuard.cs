using Microsoft.EntityFrameworkCore;
using Warehouse3PL.Application.Common.Interfaces;
using Warehouse3PL.Domain.Entities.Facilities;
using Warehouse3PL.Domain.Entities.Inbound;
using Warehouse3PL.Domain.Entities.Outbound;
using Warehouse3PL.Domain.Entities.Security;
using Warehouse3PL.Domain.Enums;
using Warehouse3PL.Domain.Exceptions;
using ValidationException = Warehouse3PL.Domain.Exceptions.ValidationException;

namespace Warehouse3PL.Application.Features.Clients;

/// <summary>
/// Authoritative operational commitment guard (MDM22-R02).
/// Validates active Client, active Facility, active ClientFacilityAccess, and optional active Supplier/Customer
/// inside the shared CLIENT_LIFECYCLE -> FACILITY_LIFECYCLE -> CLIENT_FACILITY_ACCESS advisory lock boundary.
/// Applies uniformly to Staff, SuperAdmin, and Client-originated operational commitments.
/// </summary>
public static class OperationalCommitmentGuard
{
    public static async Task<(Client Client, Facility Facility, Facility? DestinationFacility, Supplier? Supplier, Customer? Customer)>
        ValidateActiveCommitmentAsync(
            IApplicationDbContext db,
            Guid clientId,
            Guid facilityId,
            Guid? destinationFacilityId = null,
            Guid? supplierId = null,
            Guid? customerId = null,
            CancellationToken ct = default)
    {
        var client = await db.Clients
            .IgnoreQueryFilters()
            .AsNoTracking()
            .FirstOrDefaultAsync(c => c.Id == clientId && !c.IsDeleted, ct)
            ?? throw new EntityNotFoundException(nameof(Client), clientId);

        if (client.Status != ClientStatus.Active)
        {
            throw new DomainException(
                $"Client '{client.AccountCode}' is '{client.Status}' and cannot accept new operational commitments.",
                "CLIENT_INACTIVE");
        }

        var facility = await db.Facilities
            .IgnoreQueryFilters()
            .AsNoTracking()
            .FirstOrDefaultAsync(f => f.Id == facilityId && !f.IsDeleted, ct)
            ?? throw new EntityNotFoundException(nameof(Facility), facilityId);

        if (!facility.IsActive)
        {
            throw new DomainException(
                $"Facility '{facility.FacilityCode}' is inactive and cannot accept new operational commitments.",
                "FACILITY_INACTIVE");
        }

        var hasSourceAccess = await db.ClientFacilityAccesses
            .IgnoreQueryFilters()
            .AsNoTracking()
            .AnyAsync(a => a.ClientId == clientId &&
                           a.FacilityId == facilityId &&
                           a.Status == FacilityAccessStatus.Active, ct);

        if (!hasSourceAccess)
        {
            throw new ForbiddenException(
                $"Client '{client.AccountCode}' does not have active authorized access to facility '{facility.FacilityCode}'.");
        }

        Facility? destFacility = null;
        if (destinationFacilityId.HasValue && destinationFacilityId.Value != Guid.Empty)
        {
            destFacility = await db.Facilities
                .IgnoreQueryFilters()
                .AsNoTracking()
                .FirstOrDefaultAsync(f => f.Id == destinationFacilityId.Value && !f.IsDeleted, ct)
                ?? throw new EntityNotFoundException(nameof(Facility), destinationFacilityId.Value);

            if (!destFacility.IsActive)
            {
                throw new DomainException(
                    $"Destination facility '{destFacility.FacilityCode}' is inactive and cannot accept new stock transfers.",
                    "FACILITY_INACTIVE");
            }

            var hasDestAccess = await db.ClientFacilityAccesses
                .IgnoreQueryFilters()
                .AsNoTracking()
                .AnyAsync(a => a.ClientId == clientId &&
                               a.FacilityId == destinationFacilityId.Value &&
                               a.Status == FacilityAccessStatus.Active, ct);

            if (!hasDestAccess)
            {
                throw new ForbiddenException(
                    $"Client '{client.AccountCode}' does not have active authorized access to destination facility '{destFacility.FacilityCode}'.");
            }
        }

        Supplier? supplier = null;
        if (supplierId.HasValue)
        {
            supplier = await db.Suppliers
                .IgnoreQueryFilters()
                .AsNoTracking()
                .FirstOrDefaultAsync(s => s.Id == supplierId.Value && s.ClientId == clientId && !s.IsDeleted, ct);

            if (supplier == null)
            {
                throw new ValidationException(nameof(supplierId), $"Supplier '{supplierId}' does not belong to this client or does not exist.");
            }

            if (!supplier.IsActive)
            {
                throw new DomainException(
                    $"Supplier '{supplier.SupplierCode}' is inactive and cannot be used for new inbound commitments.",
                    "SUPPLIER_INACTIVE");
            }
        }

        Customer? customer = null;
        if (customerId.HasValue)
        {
            customer = await db.Customers
                .IgnoreQueryFilters()
                .AsNoTracking()
                .FirstOrDefaultAsync(c => c.Id == customerId.Value && c.ClientId == clientId && !c.IsDeleted, ct);

            if (customer == null)
            {
                throw new ValidationException(nameof(customerId), $"Customer '{customerId}' does not exist or belong to the client.");
            }

            if (!customer.IsActive)
            {
                throw new DomainException(
                    $"Customer '{customer.CustomerCode}' is inactive and cannot be used for new outbound commitments.",
                    "CUSTOMER_INACTIVE");
            }
        }

        return (client, facility, destFacility, supplier, customer);
    }
}
