using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.Tokens;
using Warehouse3PL.Application;
using Warehouse3PL.Application.Common.Interfaces;
using Warehouse3PL.Application.Common.Models;
using Warehouse3PL.Application.Common.Security;
using Warehouse3PL.Application.Features.Inbound.PurchaseOrders.Commands.CreatePurchaseOrder;
using Warehouse3PL.Application.Features.Inventory.Commands.ReserveInventory;
using Warehouse3PL.Application.Features.Items;
using Warehouse3PL.Application.Features.Items.Commands.CreateItem;
using Warehouse3PL.Application.Features.Items.Queries.GetItems;
using Warehouse3PL.Domain.Constants;
using Warehouse3PL.Domain.Entities.Catalog;
using Warehouse3PL.Domain.Entities.Facilities;
using Warehouse3PL.Domain.Entities.Inventory;
using Warehouse3PL.Domain.Entities.Outbound;
using Warehouse3PL.Domain.Entities.Reference;
using Warehouse3PL.Domain.Entities.Security;
using Warehouse3PL.Domain.Enums;
using Warehouse3PL.Domain.Exceptions;
using Warehouse3PL.Infrastructure.Authentication;
using Warehouse3PL.Infrastructure.Persistence;
using Warehouse3PL.Infrastructure.Persistence.Interceptors;
using Warehouse3PL.Infrastructure.Services;
using Warehouse3PL.Infrastructure.Services.Allocation;
using Warehouse3PL.UnitTests.Common;
using Warehouse3PL.WebApi.Controllers;
using Warehouse3PL.WebApi.Middleware;
using Xunit;
using ValidationException = Warehouse3PL.Domain.Exceptions.ValidationException;

namespace Warehouse3PL.UnitTests.Wms;

public sealed class Mdm23ItemCategoryPackagingTrackingTests
{
    private const string JwtSecret = "Nexus3PL-Mdm23-Unit-Security-Verification-Key-2026!";
    private const string JwtIssuer = "nexus3pl-mdm23-test";
    private const string JwtAudience = "nexus3pl-mdm23-api";

    private static async Task<(ApplicationDbContext Db, TestCurrentUserContext Admin, Guid FacilityA, Guid ClientA, Guid ClientB)>
        CreateSeededContextAsync()
    {
        var dbName = $"mdm23_{Guid.NewGuid():N}";
        var facA = Guid.NewGuid();
        var clientA = Guid.NewGuid();
        var clientB = Guid.NewGuid();
        var adminId = Guid.NewGuid();

        var tenant = new TestTenantProvider { BypassTenantFilter = true };
        var admin = new TestCurrentUserContext
        {
            UserId = adminId,
            FacilityId = facA,
            UserType = UserType.Staff,
            RolesList = [SystemRoles.SuperAdmin],
            PermissionsList = Permissions.GetAllPermissions().ToList()
        };

        var db = TestDbContextFactory.Create(tenant, admin, dbName);
        var saRole = new Role { RoleName = SystemRoles.SuperAdmin, IsSystemRole = true };
        db.Roles.Add(saRole);
        await db.SaveChangesAsync();

        var adminUser = new User
        {
            Id = adminId,
            Email = "admin@mdm23.test",
            PasswordHash = "hash",
            FirstName = "Super",
            LastName = "Admin",
            UserType = UserType.Staff,
            Status = UserStatus.Active
        };
        db.Users.Add(adminUser);
        db.UserRoles.Add(new UserRole { User = adminUser, Role = saRole });

        db.Currencies.Add(CurrencyMaster.Create("USD", "840", "US Dollar", "$", 2, true));
        db.UomDefinitions.AddRange(
            new UomDefinition { UomCode = "EA", UneceRec20Code = "EA", Name = "Each", Dimension = UomDimension.Count, SystemOfMeasure = UomSystemOfMeasure.Packaging, IsCanonicalBase = true, IsActive = true },
            new UomDefinition { UomCode = "KG", UneceRec20Code = "KGM", Name = "Kilogram", Dimension = UomDimension.Mass, SystemOfMeasure = UomSystemOfMeasure.SI, IsCanonicalBase = true, IsActive = true },
            new UomDefinition { UomCode = "G", UneceRec20Code = "GRM", Name = "Gram", Dimension = UomDimension.Mass, SystemOfMeasure = UomSystemOfMeasure.SI, IsCanonicalBase = false, IsActive = true },
            new UomDefinition { UomCode = "CS", UneceRec20Code = "CS", Name = "Case", Dimension = UomDimension.Count, SystemOfMeasure = UomSystemOfMeasure.Packaging, IsCanonicalBase = false, IsActive = true });
        db.UomConversions.Add(new UomConversion
        {
            FromUomCode = "G",
            ToUomCode = "KG",
            Dimension = UomDimension.Mass,
            ConversionFactor = 0.001m,
            InverseFactor = 1000m,
            IsExact = true,
            IsActive = true
        });
        db.CountryProfiles.Add(new CountryProfile
        {
            CountryCode = "US",
            IsoAlpha3Code = "USA",
            NumericCode = "840",
            Name = "United States",
            DefaultCurrencyCode = "USD",
            PrimaryTimeZoneId = "America/Chicago",
            IsActive = true
        });
        db.Facilities.Add(new Facility { Id = facA, FacilityCode = "FAC-M23", Name = "MDM23 Hub", IsActive = true });
        db.Clients.AddRange(
            new Client { Id = clientA, CompanyName = "Client Alpha", AccountCode = "ALPHA-23", NormalizedAccountCode = "ALPHA-23", Status = ClientStatus.Active, Currency = "USD" },
            new Client { Id = clientB, CompanyName = "Client Beta", AccountCode = "BETA-23", NormalizedAccountCode = "BETA-23", Status = ClientStatus.Active, Currency = "USD" });
        db.ClientFacilityAccesses.Add(new ClientFacilityAccess { ClientId = clientA, FacilityId = facA, Status = FacilityAccessStatus.Active });
        await db.SaveChangesAsync();

        return (db, admin, facA, clientA, clientB);
    }

    [Fact]
    public async Task P0_ItemTenantIsolation_RejectsDriver_MissingScope_HeaderSpoof_AndUnauthorizedStaff()
    {
        var (db, admin, facA, clientA, clientB) = await CreateSeededContextAsync();
        await using var _ = db;

        var itemA = await new CreateItemCommandHandler(db, new TestTenantProvider { BypassTenantFilter = true }, admin).Handle(
            new CreateItemCommand
            {
                ClientId = clientA,
                Sku = "iso-sku-1",
                Description = "Tenant A Item",
                BaseUomCode = "EA",
                UnitPriceCurrencyCode = "USD",
                CountryOfOrigin = "US",
                PrimaryBarcode = "111222333444",
                AllowPlanarRotation = false,
                StackabilityFactor = 2,
                HazardClassification = HazardClassification.LithiumBattery
            }, CancellationToken.None);

        Assert.Equal("ISO-SKU-1", itemA.Sku);
        Assert.False(itemA.AllowPlanarRotation);
        Assert.Equal(2, itemA.StackabilityFactor);
        Assert.Equal(HazardClassification.LithiumBattery, itemA.HazardClassification);
        Assert.Equal("US", itemA.CountryOfOrigin);

        // Seed Driver, permissionless Client, ClientA with Items.View, and Staff without facility access to ClientB
        var driverId = Guid.NewGuid();
        var permLessClientUserId = Guid.NewGuid();
        var clientAUserId = Guid.NewGuid();
        var staffFacAId = Guid.NewGuid();

        var clientViewRole = new Role { RoleName = "ClientItemView" };
        clientViewRole.RolePermissions.Add(new RolePermission { Role = clientViewRole, PermissionKey = Permissions.Items.View });
        var staffViewRole = new Role { RoleName = "StaffItemView" };
        staffViewRole.RolePermissions.Add(new RolePermission { Role = staffViewRole, PermissionKey = Permissions.Items.View });
        staffViewRole.RolePermissions.Add(new RolePermission { Role = staffViewRole, PermissionKey = Permissions.Items.Edit });
        db.Roles.AddRange(clientViewRole, staffViewRole);

        var driverUser = new User { Id = driverId, Email = "drv@m23.test", PasswordHash = "h", FirstName = "D", LastName = "R", UserType = UserType.Driver, Status = UserStatus.Active };
        var permLessClient = new User { Id = permLessClientUserId, Email = "nol@m23.test", PasswordHash = "h", FirstName = "N", LastName = "P", UserType = UserType.Client, ClientId = clientA, Status = UserStatus.Active };
        var clientAUser = new User { Id = clientAUserId, Email = "ca@m23.test", PasswordHash = "h", FirstName = "C", LastName = "A", UserType = UserType.Client, ClientId = clientA, Status = UserStatus.Active };
        var staffUser = new User { Id = staffFacAId, Email = "st@m23.test", PasswordHash = "h", FirstName = "S", LastName = "T", UserType = UserType.Staff, AssignedFacilityId = facA, Status = UserStatus.Active };
        db.Users.AddRange(driverUser, permLessClient, clientAUser, staffUser);
        db.UserRoles.AddRange(
            new UserRole { User = clientAUser, Role = clientViewRole },
            new UserRole { User = staffUser, Role = staffViewRole });
        await db.SaveChangesAsync();

        // Driver rejected
        var driverCtx = new TestCurrentUserContext { UserId = driverId, UserType = UserType.Driver, PermissionsList = [Permissions.Items.View] };
        await Assert.ThrowsAsync<ForbiddenException>(() =>
            new GetItemsQueryHandler(db, new TestTenantProvider(), driverCtx).Handle(new GetItemsQuery(), CancellationToken.None));

        // Permissionless Client rejected (fail-closed)
        var permLessCtx = new TestCurrentUserContext { UserId = permLessClientUserId, TenantId = clientA, UserType = UserType.Client };
        await Assert.ThrowsAsync<ForbiddenException>(() =>
            new GetItemsQueryHandler(db, new TestTenantProvider { TenantId = clientA }, permLessCtx).Handle(new GetItemsQuery(), CancellationToken.None));

        // ClientA spoofing ClientB rejected
        var clientACtx = new TestCurrentUserContext { UserId = clientAUserId, TenantId = clientA, UserType = UserType.Client, PermissionsList = [Permissions.Items.View] };
        await Assert.ThrowsAsync<ForbiddenException>(() =>
            new GetItemsQueryHandler(db, new TestTenantProvider { TenantId = clientA }, clientACtx).Handle(new GetItemsQuery { ClientId = clientB }, CancellationToken.None));

        // ClientA spoofing X-Tenant-Id header rejected
        var spoofCtx = new TestCurrentUserContext { UserId = clientAUserId, TenantId = clientA, RequestedTenantId = clientB, UserType = UserType.Client, PermissionsList = [Permissions.Items.View] };
        await Assert.ThrowsAsync<ForbiddenException>(() =>
            new GetItemsQueryHandler(db, new TestTenantProvider { TenantId = clientB }, spoofCtx).Handle(new GetItemsQuery(), CancellationToken.None));

        // Facility-scoped Staff cannot access ClientB (no ClientFacilityAccess)
        var staffCtx = new TestCurrentUserContext { UserId = staffFacAId, FacilityId = facA, UserType = UserType.Staff, PermissionsList = [Permissions.Items.View, Permissions.Items.Edit] };
        await Assert.ThrowsAsync<ForbiddenException>(() =>
            new GetItemsQueryHandler(db, new TestTenantProvider { BypassTenantFilter = true }, staffCtx).Handle(new GetItemsQuery { ClientId = clientB }, CancellationToken.None));

        // Facility-scoped Staff listing with ClientId == null only sees ClientA
        var staffList = await new GetItemsQueryHandler(db, new TestTenantProvider { BypassTenantFilter = true }, staffCtx).Handle(new GetItemsQuery(), CancellationToken.None);
        Assert.Single(staffList.Items);
        Assert.Equal(clientA, staffList.Items[0].ClientId);
    }

    [Fact]
    public async Task Item_Barcode_Packaging_Category_LotQa_And_OperationalGuards_Enforced()
    {
        var (db, admin, facA, clientA, clientB) = await CreateSeededContextAsync();
        await using var _ = db;

        var auth = new PartnerMasterAuthorization(db, admin);
        var tp = new TestTenantProvider { BypassTenantFilter = true };

        // 1. Create Lot-tracked item (RequiresExpiryDate without IsLotTracked fails)
        await Assert.ThrowsAsync<ValidationException>(() =>
            new CreateItemCommandHandler(db, tp, admin, auth).Handle(new CreateItemCommand
            {
                ClientId = clientA,
                Sku = "BAD-EXP",
                Description = "Invalid Expiry Config",
                RequiresExpiryDate = true,
                IsLotTracked = false
            }, CancellationToken.None));

        var item = await new CreateItemCommandHandler(db, tp, admin, auth).Handle(new CreateItemCommand
        {
            ClientId = clientA,
            Sku = "MED-LOT-01",
            Description = "Lot Tracked Item",
            BaseUomCode = "KG",
            UnitPriceCurrencyCode = "USD",
            IsLotTracked = true,
            RequiresExpiryDate = true,
            ShelfLifeDays = 365,
            MinReceivingShelfLifeDays = 60,
            MinShippingShelfLifeDays = 30,
            PrimaryBarcode = "BAR-MED-01"
        }, CancellationToken.None);

        // 2. Normalized SKU immutability on UpdateItem
        await Assert.ThrowsAsync<DomainException>(() =>
            new UpdateItemCommandHandler(db, auth).Handle(new UpdateItemCommand
            {
                Id = item.Id,
                Sku = "MED-LOT-RENAMED",
                Description = "Attempt Rename",
                BaseUomCode = "KG",
                UnitPriceCurrencyCode = "USD",
                IsLotTracked = true,
                RequiresExpiryDate = true
            }, CancellationToken.None));

        // 3. Barcodes: duplicate active/historical rejection, single active primary, lookup
        var b2 = await new AddItemBarcodeCommandHandler(db, auth).Handle(
            new AddItemBarcodeCommand(item.Id, "BAR-MED-02", BarcodeSymbology.CODE_128, null, IsPrimary: true), CancellationToken.None);
        Assert.True(b2.IsPrimary);

        var barcodes = await new GetItemBarcodesQueryHandler(db, auth).Handle(new GetItemBarcodesQuery(item.Id), CancellationToken.None);
        Assert.Equal(1, barcodes.Count(b => b.IsPrimary && b.IsActive));

        var lookedUp = await new LookupItemByBarcodeQueryHandler(db, auth).Handle(new LookupItemByBarcodeQuery("bar-med-02", clientA), CancellationToken.None);
        Assert.Equal(item.Id, lookedUp.Id);

        // Deactivate b2, then ensure historical barcode cannot be silently reassigned
        await new DeactivateItemBarcodeCommandHandler(db, auth).Handle(new DeactivateItemBarcodeCommand(item.Id, b2.Id), CancellationToken.None);
        await Assert.ThrowsAsync<DomainException>(() =>
            new AddItemBarcodeCommandHandler(db, auth).Handle(new AddItemBarcodeCommand(item.Id, "BAR-MED-02"), CancellationToken.None));

        // 4. PackagingUnit + Conversion (SKU-specific vs global UomConversion)
        var casePkg = await new UpsertPackagingUnitCommandHandler(db, auth).Handle(new UpsertPackagingUnitCommand
        {
            ItemId = item.Id,
            UnitLevel = PackagingUnitLevel.Case,
            UnitName = "Case of 10",
            UomCode = "CS",
            ConversionQty = 10m,
            WeightKg = 10m
        }, CancellationToken.None);

        var skuConv = await new ConvertPackagingQuantityQueryHandler(db, auth).Handle(
            new ConvertPackagingQuantityQuery(item.Id, casePkg.Id, null, 3m), CancellationToken.None);
        Assert.Equal(30m, skuConv.BaseQuantity);
        Assert.StartsWith("SKU_PACKAGING:", skuConv.ConversionSource);

        var globalConv = await new ConvertPackagingQuantityQueryHandler(db, auth).Handle(
            new ConvertPackagingQuantityQuery(item.Id, null, "G", 2500m), CancellationToken.None);
        Assert.Equal(2.5m, globalConv.BaseQuantity);
        Assert.StartsWith("GLOBAL_UOM_CONVERSION:", globalConv.ConversionSource);

        // 5. ItemCategory hierarchy, cycle prevention, assignment & policy dependency protection
        var rootCat = await new CreateItemCategoryCommandHandler(db, auth).Handle(
            new CreateItemCategoryCommand("PHARMA", "Pharmaceuticals"), CancellationToken.None);
        var childCat = await new CreateItemCategoryCommandHandler(db, auth).Handle(
            new CreateItemCategoryCommand("COLD-PHARMA", "Cold Pharma", rootCat.Id), CancellationToken.None);

        // Cycle prevention: reparent rootCat under childCat must throw
        await Assert.ThrowsAsync<DomainException>(() =>
            new UpdateItemCategoryCommandHandler(db, auth).Handle(
                new UpdateItemCategoryCommand(rootCat.Id, "PHARMA", "Pharmaceuticals", childCat.Id), CancellationToken.None));

        await new AssignItemCategoryCommandHandler(db, auth).Handle(new AssignItemCategoryCommand(item.Id, childCat.Id), CancellationToken.None);

        // Deactivate category with mapped items blocked
        await Assert.ThrowsAsync<DomainException>(() =>
            new SetItemCategoryStatusCommandHandler(db, auth).Handle(new SetItemCategoryStatusCommand(childCat.Id, false), CancellationToken.None));

        // Remove mapping, add active AllocationPolicy, verify still blocked
        await new RemoveItemCategoryCommandHandler(db, auth).Handle(new RemoveItemCategoryCommand(item.Id, childCat.Id), CancellationToken.None);
        db.AllocationPolicies.Add(new AllocationPolicy { ClientId = clientA, FacilityId = facA, ItemCategoryId = childCat.Id, IsActive = true });
        await db.SaveChangesAsync();
        await Assert.ThrowsAsync<DomainException>(() =>
            new SetItemCategoryStatusCommandHandler(db, auth).Handle(new SetItemCategoryStatusCommand(childCat.Id, false), CancellationToken.None));

        // 6. Stock + Lot QA Hold blocks AllocationCandidateFilter & ReserveInventory, blocks tracking change & item deactivation
        var locId = Guid.NewGuid();
        var zoneId = Guid.NewGuid();
        var lotId = Guid.NewGuid();
        var zone = new WarehouseZone { Id = zoneId, FacilityId = facA, ZoneCode = "ZN-STG", Name = "Bulk", ZoneType = WarehouseZoneType.BulkStorage, IsActive = true };
        var loc = new Location { Id = locId, FacilityId = facA, ZoneId = zoneId, Zone = zone, LocationCode = "A-01-01", Barcode = "LOC-A01", LocationType = LocationType.Bin, IsStorable = true, IsActive = true };
        var lot = new InventoryLot
        {
            Id = lotId,
            ClientId = clientA,
            ItemId = item.Id,
            LotNumber = "LOT-QA-01",
            ExpirationDate = DateTime.UtcNow.AddDays(180),
            QaStatus = LotQaStatus.Released
        };
        var stock = new StockOnHand { ClientId = clientA, FacilityId = facA, ItemId = item.Id, LocationId = locId, Location = loc, LotId = lotId, Lot = lot, QtyAvailable = 20m };
        db.WarehouseZones.Add(zone);
        db.Locations.Add(loc);
        db.InventoryLots.Add(lot);
        db.StockOnHand.Add(stock);
        await db.SaveChangesAsync();

        // Tracking flag change blocked while stock/lots exist
        await Assert.ThrowsAsync<DomainException>(() =>
            new UpdateItemCommandHandler(db, auth).Handle(new UpdateItemCommand
            {
                Id = item.Id,
                Description = "Try Change Tracking",
                BaseUomCode = "KG",
                UnitPriceCurrencyCode = "USD",
                IsLotTracked = false,
                RequiresExpiryDate = false
            }, CancellationToken.None));

        // Item deactivation blocked while stock exists
        await Assert.ThrowsAsync<DomainException>(() =>
            new SetItemStatusCommandHandler(db, auth).Handle(new SetItemStatusCommand(item.Id, ItemStatus.Inactive), CancellationToken.None));

        // Put Lot on QA Hold -> AllocationCandidateFilter & ReserveInventory must reject
        var heldLot = await new SetInventoryLotQaStatusCommandHandler(db, auth).Handle(
            new SetInventoryLotQaStatusCommand(lotId, LotQaStatus.Hold, "QA Hold"), CancellationToken.None);
        Assert.Equal(LotQaStatus.Hold, heldLot.QaStatus);

        var loadedStock = await db.StockOnHand.Include(s => s.Item).Include(s => s.Lot).Include(s => s.Location).ThenInclude(l => l.Zone).FirstAsync(s => s.Id == stock.Id);
        var filterResult = new AllocationCandidateFilter().Evaluate(loadedStock, new AllocationRequest
        {
            ClientId = clientA,
            FacilityId = facA,
            ItemId = item.Id,
            QuantityRequested = 5m
        });
        Assert.False(filterResult.IsEligible);

        await Assert.ThrowsAsync<DomainException>(() =>
            new ReserveInventoryCommandHandler(db, admin, new WarehouseOperationalAuthorization(db, admin)).Handle(new ReserveInventoryCommand
            {
                ClientId = clientA,
                FacilityId = facA,
                ItemId = item.Id,
                LocationId = locId,
                LotId = lotId,
                Quantity = 5m,
                ReferenceType = "Test",
                ReferenceId = Guid.NewGuid()
            }, CancellationToken.None));

        // 7. Inactive Item blocked from new PurchaseOrder
        var inactiveItem = await new CreateItemCommandHandler(db, tp, admin, auth).Handle(new CreateItemCommand
        {
            ClientId = clientA,
            Sku = "INACT-01",
            Description = "To Deactivate"
        }, CancellationToken.None);
        await new SetItemStatusCommandHandler(db, auth).Handle(new SetItemStatusCommand(inactiveItem.Id, ItemStatus.Inactive), CancellationToken.None);

        await Assert.ThrowsAsync<DomainException>(() =>
            new CreatePurchaseOrderCommandHandler(db, admin).Handle(new CreatePurchaseOrderCommand
            {
                ClientId = clientA,
                FacilityId = facA,
                PoNumber = "PO-INACT-ITEM",
                Lines = [new CreatePoLineItemDto { LineNumber = 1, ItemId = inactiveItem.Id, ExpectedQty = 1m, UnitPrice = 1m }]
            }, CancellationToken.None));
    }

    [Fact]
    public async Task RealHttpJwt_ItemsAndCategoriesEndpoints_EnforceRbacAndTenantIsolation()
    {
        var dbName = $"mdm23_http_{Guid.NewGuid():N}";
        var facA = Guid.NewGuid();
        var clientA = Guid.NewGuid();
        var clientB = Guid.NewGuid();
        var clientAUserId = Guid.NewGuid();
        var driverId = Guid.NewGuid();

        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Testing" });
        builder.WebHost.UseTestServer();
        builder.Services.AddHttpContextAccessor();
        builder.Services.AddScoped<ICurrentUserContext, CurrentUserContext>();
        builder.Services.AddScoped<ITenantProvider, TenantProvider>();
        builder.Services.AddSingleton<IDateTimeProvider, DateTimeProvider>();
        builder.Services.AddScoped<AuditableEntityInterceptor>();
        builder.Services.AddDbContext<ApplicationDbContext>(opts => opts.UseInMemoryDatabase(dbName));
        builder.Services.AddScoped<IApplicationDbContext>(sp => sp.GetRequiredService<ApplicationDbContext>());
        builder.Services.AddApplicationServices();
        builder.Services.AddScoped<PartnerMasterAuthorization>();

        builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
            .AddJwtBearer(options =>
            {
                options.TokenValidationParameters = new TokenValidationParameters
                {
                    ValidateIssuer = true,
                    ValidIssuer = JwtIssuer,
                    ValidateAudience = true,
                    ValidAudience = JwtAudience,
                    ValidateIssuerSigningKey = true,
                    IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(JwtSecret)),
                    ValidateLifetime = true
                };
            });
        builder.Services.AddAuthorization(options =>
        {
            foreach (var perm in Permissions.GetAllPermissions())
            {
                options.AddPolicy(perm, policy => policy.RequireAssertion(ctx =>
                    ctx.User.IsInRole(SystemRoles.SuperAdmin) ||
                    ctx.User.Claims.Any(c => (c.Type == "permissions" || c.Type == "permission") && c.Value == perm)));
            }
        });
        builder.Services.AddControllers()
            .AddApplicationPart(typeof(ItemsController).Assembly)
            .AddJsonOptions(o => o.JsonSerializerOptions.Converters.Add(new System.Text.Json.Serialization.JsonStringEnumConverter()));

        await using var app = builder.Build();
        app.UseMiddleware<ExceptionHandlingMiddleware>();
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapControllers();
        await app.StartAsync();

        var facB = Guid.NewGuid();
        var staffUserId = Guid.NewGuid();
        var permLessClientId = Guid.NewGuid();
        var clientBItemId = Guid.NewGuid();
        var nonExistentItemId = Guid.NewGuid();

        using (var scope = app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            db.Facilities.AddRange(
                new Facility { Id = facA, FacilityCode = "FAC-H23", Name = "HTTP Hub", IsActive = true },
                new Facility { Id = facB, FacilityCode = "FAC-H23-B", Name = "HTTP Hub B", IsActive = true });
            db.Clients.AddRange(
                new Client { Id = clientA, CompanyName = "HTTP A", AccountCode = "HTTP-A", NormalizedAccountCode = "HTTP-A", Status = ClientStatus.Active, Currency = "USD" },
                new Client { Id = clientB, CompanyName = "HTTP B", AccountCode = "HTTP-B", NormalizedAccountCode = "HTTP-B", Status = ClientStatus.Active, Currency = "USD" });
            db.ClientFacilityAccesses.Add(new ClientFacilityAccess { ClientId = clientA, FacilityId = facA, Status = FacilityAccessStatus.Active });
            db.ClientFacilityAccesses.Add(new ClientFacilityAccess { ClientId = clientB, FacilityId = facA, Status = FacilityAccessStatus.Revoked });

            var role = new Role { RoleName = "ClientItemMgr" };
            role.RolePermissions.Add(new RolePermission { Role = role, PermissionKey = Permissions.Items.View });
            role.RolePermissions.Add(new RolePermission { Role = role, PermissionKey = Permissions.Items.Create });
            role.RolePermissions.Add(new RolePermission { Role = role, PermissionKey = Permissions.Items.Edit });
            var staffRole = new Role { RoleName = "StaffItemMgr" };
            staffRole.RolePermissions.Add(new RolePermission { Role = staffRole, PermissionKey = Permissions.Items.View });
            staffRole.RolePermissions.Add(new RolePermission { Role = staffRole, PermissionKey = Permissions.Items.Edit });
            db.Roles.AddRange(role, staffRole);

            var cu = new User { Id = clientAUserId, Email = "cu@m23.test", PasswordHash = "h", FirstName = "C", LastName = "U", UserType = UserType.Client, ClientId = clientA, Status = UserStatus.Active };
            var permLess = new User { Id = permLessClientId, Email = "pl@m23.test", PasswordHash = "h", FirstName = "P", LastName = "L", UserType = UserType.Client, ClientId = clientA, Status = UserStatus.Active };
            var drv = new User { Id = driverId, Email = "dr@m23.test", PasswordHash = "h", FirstName = "D", LastName = "V", UserType = UserType.Driver, Status = UserStatus.Active };
            var staff = new User { Id = staffUserId, Email = "st@m23.test", PasswordHash = "h", FirstName = "S", LastName = "T", UserType = UserType.Staff, AssignedFacilityId = facA, Status = UserStatus.Active };
            db.Users.AddRange(cu, permLess, drv, staff);
            db.UserRoles.AddRange(
                new UserRole { User = cu, Role = role },
                new UserRole { User = staff, Role = staffRole });
            db.Items.Add(new Item
            {
                Id = clientBItemId,
                ClientId = clientB,
                Sku = "HTTP-B-SKU",
                NormalizedSku = "HTTP-B-SKU",
                Description = "Foreign Item",
                Status = ItemStatus.Active
            });
            await db.SaveChangesAsync();
        }

        using var http = app.GetTestClient();

        // 1. Unauthenticated -> 401
        using (var r = await http.GetAsync("/api/v1/items"))
            Assert.Equal(HttpStatusCode.Unauthorized, r.StatusCode);

        // 2. Driver -> 403
        using (var req = new HttpRequestMessage(HttpMethod.Get, "/api/v1/items"))
        {
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", IssueJwt(driverId, UserType.Driver, null, null, [], [Permissions.Items.View]));
            using var r = await http.SendAsync(req);
            Assert.Equal(HttpStatusCode.Forbidden, r.StatusCode);
        }

        // 3. ClientA spoofing X-Tenant-Id = ClientB -> 403
        using (var req = new HttpRequestMessage(HttpMethod.Get, "/api/v1/items"))
        {
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", IssueJwt(clientAUserId, UserType.Client, clientA, null, [], [Permissions.Items.View]));
            req.Headers.Add("X-Tenant-Id", clientB.ToString());
            using var r = await http.SendAsync(req);
            Assert.Equal(HttpStatusCode.Forbidden, r.StatusCode);
        }

        // 4. ClientA cannot create platform ItemCategory -> 403
        using (var req = new HttpRequestMessage(HttpMethod.Post, "/api/v1/item-categories")
        {
            Content = JsonContent.Create(new { categoryCode = "HACK", categoryName = "Hack" })
        })
        {
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", IssueJwt(clientAUserId, UserType.Client, clientA, null, [], [Permissions.Items.Edit]));
            using var r = await http.SendAsync(req);
            Assert.Equal(HttpStatusCode.Forbidden, r.StatusCode);
        }

        // 5. ClientA creates own item -> 201 Created
        Guid clientAItemId;
        using (var req = new HttpRequestMessage(HttpMethod.Post, "/api/v1/items")
        {
            Content = JsonContent.Create(new { sku = "HTTP-SKU-1", description = "HTTP Item" })
        })
        {
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", IssueJwt(clientAUserId, UserType.Client, clientA, null, [], [Permissions.Items.Create]));
            using var r = await http.SendAsync(req);
            Assert.Equal(HttpStatusCode.Created, r.StatusCode);
            var jsonOpts = new System.Text.Json.JsonSerializerOptions { PropertyNameCaseInsensitive = true };
            jsonOpts.Converters.Add(new System.Text.Json.Serialization.JsonStringEnumConverter());
            var created = await r.Content.ReadFromJsonAsync<ItemDto>(jsonOpts);
            clientAItemId = created!.Id;
        }

        // 6. R01: Staff with omitted ClientId + conflicting X-Facility-Id -> 400
        using (var req = new HttpRequestMessage(HttpMethod.Get, "/api/v1/items"))
        {
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", IssueJwt(staffUserId, UserType.Staff, null, facA, [], [Permissions.Items.View]));
            req.Headers.Add("X-Facility-Id", facB.ToString());
            using var r = await http.SendAsync(req);
            Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
        }

        // 7. R01: Staff with omitted ClientId + X-Tenant-Id = ClientB (Revoked access) -> 403 on mutation
        using (var req = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/items/{clientBItemId}/barcodes")
        {
            Content = JsonContent.Create(new { barcodeValue = "REVOKED-B1", symbology = "CODE_128" })
        })
        {
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", IssueJwt(staffUserId, UserType.Staff, null, facA, [], [Permissions.Items.Edit]));
            req.Headers.Add("X-Tenant-Id", clientB.ToString());
            using var r = await http.SendAsync(req);
            Assert.Equal(HttpStatusCode.Forbidden, r.StatusCode);
        }

        // 8. R01: Foreign existing vs nonexistent item IDs -> identical 404 (no existence oracle)
        using (var req1 = new HttpRequestMessage(HttpMethod.Get, $"/api/v1/items/{clientBItemId}"))
        using (var req2 = new HttpRequestMessage(HttpMethod.Get, $"/api/v1/items/{nonExistentItemId}"))
        {
            var jwt = IssueJwt(clientAUserId, UserType.Client, clientA, null, [], [Permissions.Items.View]);
            req1.Headers.Authorization = new AuthenticationHeaderValue("Bearer", jwt);
            req2.Headers.Authorization = new AuthenticationHeaderValue("Bearer", jwt);
            using var r1 = await http.SendAsync(req1);
            using var r2 = await http.SendAsync(req2);
            Assert.Equal(HttpStatusCode.NotFound, r1.StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, r2.StatusCode);
        }

        // 9. R01: Permissionless Client caller rejected with 403 even on nonexistent item ID
        using (var req = new HttpRequestMessage(HttpMethod.Get, $"/api/v1/items/{nonExistentItemId}"))
        {
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", IssueJwt(permLessClientId, UserType.Client, clientA, null, [], [Permissions.Items.View]));
            using var r = await http.SendAsync(req);
            Assert.Equal(HttpStatusCode.Forbidden, r.StatusCode);
        }

        // 10. R01: POST packaging-units with unexpected body Id -> 400 BadRequest
        using (var req = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/items/{clientAItemId}/packaging-units")
        {
            Content = JsonContent.Create(new { id = Guid.NewGuid(), unitLevel = "Case", unitName = "Case", uomCode = "EA", conversionQty = 12 })
        })
        {
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", IssueJwt(clientAUserId, UserType.Client, clientA, null, [], [Permissions.Items.Edit]));
            using var r = await http.SendAsync(req);
            Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
        }
    }

    [Fact]
    public async Task Mdm23_R03_R04_Packaging_Barcode_And_SerialBoundary_Enforced()
    {
        var (db, admin, _, clientA, _) = await CreateSeededContextAsync();
        var auth = new PartnerMasterAuthorization(db, admin);
        var tenant = new TestTenantProvider { BypassTenantFilter = true };

        // R04: Serialized item creation rejected while serial execution is deferred
        var serialEx = await Assert.ThrowsAsync<DomainException>(() =>
            new CreateItemCommandHandler(db, tenant, admin, auth).Handle(new CreateItemCommand
            {
                ClientId = clientA,
                Sku = "SER-BLOCK-1",
                Description = "Serialized",
                IsSerialized = true
            }, CancellationToken.None));
        Assert.Equal("SERIAL_TRACKING_NOT_ENABLED", serialEx.Code);

        var created = await new CreateItemCommandHandler(db, tenant, admin, auth).Handle(new CreateItemCommand
        {
            ClientId = clientA,
            Sku = "PKG-INV-1",
            Description = "Packaging Invariants",
            BaseUomCode = "EA",
            PrimaryBarcode = "BASE-BAR-1"
        }, CancellationToken.None);

        var baseUnit = created.PackagingUnits.Single(u => u.UnitLevel == PackagingUnitLevel.Each);

        // R03: Cannot mutate base Each ConversionQty away from 1 or UomCode away from BaseUomCode
        var baseConvEx = await Assert.ThrowsAsync<DomainException>(() =>
            new UpsertPackagingUnitCommandHandler(db, auth).Handle(new UpsertPackagingUnitCommand
            {
                Id = baseUnit.Id,
                ItemId = created.Id,
                ClientId = clientA,
                UnitLevel = PackagingUnitLevel.Each,
                UnitName = "Each",
                UomCode = "EA",
                ConversionQty = 12m,
                WeightKg = 1m
            }, CancellationToken.None));
        Assert.Equal("PACKAGING_BASE_CONVERSION_INVALID", baseConvEx.Code);

        // R03: Cannot reuse ItemBarcode on PackagingUnit (cross-table collision)
        var crossTblEx = await Assert.ThrowsAsync<DomainException>(() =>
            new UpsertPackagingUnitCommandHandler(db, auth).Handle(new UpsertPackagingUnitCommand
            {
                ItemId = created.Id,
                ClientId = clientA,
                UnitLevel = PackagingUnitLevel.Case,
                UnitName = "Case",
                UomCode = "CS",
                ConversionQty = 24m,
                Barcode = "base-bar-1"
            }, CancellationToken.None));
        Assert.Equal("ITEM_BARCODE_ALREADY_EXISTS", crossTblEx.Code);

        // R03: Ambiguous UOM conversion rejected when multiple active packaging units share UOM
        await new UpsertPackagingUnitCommandHandler(db, auth).Handle(new UpsertPackagingUnitCommand
        {
            ItemId = created.Id,
            ClientId = clientA,
            UnitLevel = PackagingUnitLevel.InnerPack,
            UnitName = "Inner",
            UomCode = "CS",
            ConversionQty = 6m,
            Barcode = "CS-INNER"
        }, CancellationToken.None);
        await new UpsertPackagingUnitCommandHandler(db, auth).Handle(new UpsertPackagingUnitCommand
        {
            ItemId = created.Id,
            ClientId = clientA,
            UnitLevel = PackagingUnitLevel.Case,
            UnitName = "Case",
            UomCode = "CS",
            ConversionQty = 24m,
            Barcode = "CS-OUTER"
        }, CancellationToken.None);

        var ambigEx = await Assert.ThrowsAsync<DomainException>(() =>
            new ConvertPackagingQuantityQueryHandler(db, auth).Handle(
                new ConvertPackagingQuantityQuery(created.Id, null, "CS", 2m, clientA), CancellationToken.None));
        Assert.Equal("PACKAGING_UOM_AMBIGUOUS", ambigEx.Code);

        // F01: Replacing or clearing a packaging barcode permanently archives the old barcode
        var innerPkg = await db.PackagingUnits.AsNoTracking().FirstAsync(p => p.ItemId == created.Id && p.UnitLevel == PackagingUnitLevel.InnerPack);
        await new UpsertPackagingUnitCommandHandler(db, auth).Handle(new UpsertPackagingUnitCommand
        {
            Id = innerPkg.Id,
            ItemId = created.Id,
            ClientId = clientA,
            UnitLevel = PackagingUnitLevel.InnerPack,
            UnitName = "Inner",
            UomCode = "CS",
            ConversionQty = 6m,
            Barcode = null
        }, CancellationToken.None);

        var reuseCleared = await Assert.ThrowsAsync<DomainException>(() =>
            new CreateItemCommandHandler(db, tenant, admin, auth).Handle(new CreateItemCommand
            {
                ClientId = clientA,
                Sku = "REUSE-CLEARED-1",
                Description = "Reuse",
                PrimaryBarcode = "CS-INNER"
            }, CancellationToken.None));
        Assert.Equal("ITEM_BARCODE_ALREADY_EXISTS", reuseCleared.Code);

        // F01: Legitimate same-item Each alias resolves unambiguously via LookupItemByBarcodeQuery
        var lookup = await new LookupItemByBarcodeQueryHandler(db, auth).Handle(
            new LookupItemByBarcodeQuery("BASE-BAR-1", clientA), CancellationToken.None);
        Assert.Equal(created.Id, lookup.Id);
    }

    [Fact]
    public async Task Mdm23_F02_LotQaProvenance_PartialAllocationReconciliation_And_FacilityAuth_Enforced()
    {
        var (db, admin, facA, clientA, _) = await CreateSeededContextAsync();
        var facB = Guid.NewGuid();
        db.Facilities.Add(new Facility { Id = facB, FacilityCode = "FAC-M23-B", Name = "Hub B", IsActive = true });

        var auth = new PartnerMasterAuthorization(db, admin);
        var tenant = new TestTenantProvider { BypassTenantFilter = true };
        var item = await new CreateItemCommandHandler(db, tenant, admin, auth).Handle(new CreateItemCommand
        {
            ClientId = clientA,
            Sku = "F02-LOT-ITEM",
            Description = "F02 Lot",
            IsLotTracked = true
        }, CancellationToken.None);

        var binA = new Location { Id = Guid.NewGuid(), FacilityId = facA, LocationCode = "BIN-F02-A", Barcode = "BIN-F02-A", LocationType = LocationType.Bin, IsStorable = true, IsPickable = true, IsActive = true };
        var binB = new Location { Id = Guid.NewGuid(), FacilityId = facB, LocationCode = "BIN-F02-B", Barcode = "BIN-F02-B", LocationType = LocationType.Bin, IsStorable = true, IsPickable = true, IsActive = true };
        var lot = new InventoryLot { Id = Guid.NewGuid(), ClientId = clientA, ItemId = item.Id, LotNumber = "F02-LOT", QaStatus = LotQaStatus.Released };
        var sohA = new StockOnHand { Id = Guid.NewGuid(), ClientId = clientA, FacilityId = facA, ItemId = item.Id, LocationId = binA.Id, LotId = lot.Id, QtyAvailable = 5m, QtyAllocated = 5m, QtyOnHold = 3m, QtyQuarantined = 2m };
        var order = new OutboundOrder { Id = Guid.NewGuid(), ClientId = clientA, FacilityId = facA, OrderNumber = "OB-F02-1", OrderType = OutboundOrderType.B2BSalesOrder, Status = OutboundOrderStatus.Allocated, CustomerName = "Cust" };
        var line = new OutboundOrderLine { Id = Guid.NewGuid(), OutboundOrderId = order.Id, LineNumber = 1, ItemId = item.Id, QuantityOrdered = 8m, QuantityAllocated = 8m };
        order.Lines.Add(line);
        // Partially picked allocation: 8 allocated, 3 already picked -> RemainingToPickQuantity = 5
        var alloc = new InventoryAllocation { Id = Guid.NewGuid(), ClientId = clientA, OutboundOrderId = order.Id, OutboundOrderLineId = line.Id, ItemId = item.Id, LocationId = binA.Id, LotId = lot.Id, StockOnHandId = sohA.Id, QuantityAllocated = 8m, QuantityPicked = 3m, Status = AllocationStatus.PartiallyPicked };

        db.Locations.AddRange(binA, binB);
        db.InventoryLots.Add(lot);
        db.StockOnHand.Add(sohA);
        db.OutboundOrders.Add(order);
        db.InventoryAllocations.Add(alloc);

        // Facility-scoped Staff (non-SuperAdmin) in facA
        var facStaffId = Guid.NewGuid();
        var qaRole = new Role { RoleName = "QaStaff" };
        qaRole.RolePermissions.Add(new RolePermission { Role = qaRole, PermissionKey = Permissions.Inbound.QualityInspect });
        db.Roles.Add(qaRole);
        var facStaff = new User { Id = facStaffId, Email = "qa@m23.test", PasswordHash = "h", FirstName = "Q", LastName = "A", UserType = UserType.Staff, AssignedFacilityId = facA, Status = UserStatus.Active };
        db.Users.Add(facStaff);
        db.UserRoles.Add(new UserRole { User = facStaff, Role = qaRole });
        await db.SaveChangesAsync();

        // Hold -> reconciles RemainingToPickQuantity (5) + QtyAvailable (5) -> QtyQaHeld = 10, QtyOnHold = 13 (3 pre-existing preserved!)
        await new SetInventoryLotQaStatusCommandHandler(db, auth).Handle(
            new SetInventoryLotQaStatusCommand(lot.Id, LotQaStatus.Hold, "F02 Hold", clientA), CancellationToken.None);

        var heldStock = await db.StockOnHand.AsNoTracking().FirstAsync(s => s.Id == sohA.Id);
        var heldAlloc = await db.InventoryAllocations.AsNoTracking().FirstAsync(a => a.Id == alloc.Id);
        var heldOrder = await db.OutboundOrders.Include(o => o.Lines).AsNoTracking().FirstAsync(o => o.Id == order.Id);
        Assert.Equal(0m, heldStock.QtyAvailable);
        Assert.Equal(0m, heldStock.QtyAllocated);
        Assert.Equal(13m, heldStock.QtyOnHold);
        Assert.Equal(10m, heldStock.QtyQaHeld);
        Assert.Equal(2m, heldStock.QtyQuarantined);
        Assert.False(heldAlloc.IsDeleted);
        Assert.Equal(5m, heldAlloc.QuantityReleased);
        Assert.Equal(3m, heldOrder.Lines.Single().QuantityAllocated);
        Assert.Equal(OutboundOrderStatus.PartiallyAllocated, heldOrder.Status);

        // Release -> ONLY releases QtyQaHeld (10), preserving pre-existing QtyOnHold (3) and QtyQuarantined (2)!
        await new SetInventoryLotQaStatusCommandHandler(db, auth).Handle(
            new SetInventoryLotQaStatusCommand(lot.Id, LotQaStatus.Released, "F02 Release", clientA), CancellationToken.None);

        var relStock = await db.StockOnHand.AsNoTracking().FirstAsync(s => s.Id == sohA.Id);
        Assert.Equal(10m, relStock.QtyAvailable);
        Assert.Equal(3m, relStock.QtyOnHold);
        Assert.Equal(0m, relStock.QtyQaHeld);
        Assert.Equal(2m, relStock.QtyQuarantined);

        // Facility-scoped Staff in facA cannot mutate lot if stock exists in facB
        db.StockOnHand.Add(new StockOnHand { Id = Guid.NewGuid(), ClientId = clientA, FacilityId = facB, ItemId = item.Id, LocationId = binB.Id, LotId = lot.Id, QtyAvailable = 4m });
        await db.SaveChangesAsync();

        var facStaffCtx = new TestCurrentUserContext
        {
            UserId = facStaffId,
            FacilityId = facA,
            UserType = UserType.Staff,
            RolesList = ["QaStaff"],
            PermissionsList = [Permissions.Inbound.QualityInspect]
        };
        await Assert.ThrowsAsync<ForbiddenException>(() =>
            new SetInventoryLotQaStatusCommandHandler(db, new PartnerMasterAuthorization(db, facStaffCtx)).Handle(
                new SetInventoryLotQaStatusCommand(lot.Id, LotQaStatus.Hold, "Cross-fac attempt", clientA), CancellationToken.None));
    }

    private static string IssueJwt(Guid userId, UserType userType, Guid? tenantId, Guid? facilityId, IEnumerable<string> roles, IEnumerable<string> permissions)
    {
        var claims = new List<Claim>
        {
            new(ClaimTypes.NameIdentifier, userId.ToString()),
            new("sub", userId.ToString()),
            new("user_type", userType.ToString())
        };
        if (tenantId.HasValue) claims.Add(new Claim("tenant_id", tenantId.Value.ToString()));
        if (facilityId.HasValue) claims.Add(new Claim("facility_id", facilityId.Value.ToString()));
        foreach (var r in roles) claims.Add(new Claim(ClaimTypes.Role, r));
        foreach (var p in permissions) claims.Add(new Claim("permissions", p));

        var creds = new SigningCredentials(new SymmetricSecurityKey(Encoding.UTF8.GetBytes(JwtSecret)), SecurityAlgorithms.HmacSha256);
        var token = new JwtSecurityToken(JwtIssuer, JwtAudience, claims, expires: DateTime.UtcNow.AddHours(1), signingCredentials: creds);
        return new JwtSecurityTokenHandler().WriteToken(token);
    }
}
