using Microsoft.EntityFrameworkCore;
using Warehouse3PL.Application.Common.Interfaces;
using Warehouse3PL.Application.Features.Schemas;
using Warehouse3PL.Application.Features.Schemas.Queries.GetEntitySchema;
using Warehouse3PL.Domain.Constants;
using Warehouse3PL.Domain.Entities.Facilities;
using Warehouse3PL.Domain.Entities.Security;
using Warehouse3PL.Domain.Enums;
using Warehouse3PL.Domain.Exceptions;
using Warehouse3PL.Infrastructure.Persistence;
using Warehouse3PL.UnitTests.Common;
using Xunit;

namespace Warehouse3PL.UnitTests.Schemas;

public class TestCurrentUserContext : ICurrentUserContext
{
    public Guid? UserId { get; set; } = Guid.NewGuid();
    public string? Email { get; set; } = "test@nexus3pl.local";
    public Guid? TenantId { get; set; }
    public Guid? FacilityId { get; set; }
    public Guid? RequestedFacilityId { get; set; }
    public UserType? UserType { get; set; } = Warehouse3PL.Domain.Enums.UserType.Staff;
    public IReadOnlyList<string> Roles { get; set; } = new List<string> { "SuperAdmin" };
    public HashSet<string> GrantedPermissions { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public IReadOnlyList<string> Permissions => GrantedPermissions.ToList();
    public bool IsAuthenticated { get; set; } = true;
    public bool IsStaff { get; set; } = true;
    public bool IsSuperAdmin { get; set; } = false;

    public bool HasPermission(string permission) => GrantedPermissions.Contains(permission);
    public bool IsInRole(string role) => Roles.Contains(role);
}

public class GetEntitySchemaQueryTests
{
    private readonly TestCurrentUserContext _currentUser;

    public GetEntitySchemaQueryTests()
    {
        _currentUser = new TestCurrentUserContext();
    }

    private GetEntitySchemaQueryHandler CreateHandler(bool asSuperAdmin = false)
    {
        var userId = _currentUser.UserId ?? Guid.NewGuid();
        var facId = Guid.NewGuid();
        _currentUser.UserId = userId;
        _currentUser.FacilityId = facId;
        _currentUser.Roles = asSuperAdmin ? [SystemRoles.SuperAdmin] : ["TestStaffRole"];
        _currentUser.IsSuperAdmin = asSuperAdmin;

        var opts = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseInMemoryDatabase($"SchemaQueryTest_{Guid.NewGuid()}")
            .Options;
        var db = new ApplicationDbContext(
            opts,
            new TestTenantProvider { BypassTenantFilter = true },
            _currentUser,
            new Warehouse3PL.Infrastructure.Persistence.Interceptors.AuditableEntityInterceptor(_currentUser, new TestDateTimeProvider()));

        var role = new Role { RoleName = asSuperAdmin ? SystemRoles.SuperAdmin : "TestStaffRole", IsSystemRole = asSuperAdmin };
        db.Facilities.Add(new Facility { Id = facId, FacilityCode = "FAC-TST", Name = "Test Facility", CountryCode = "US", Timezone = "UTC", IsActive = true });
        db.Roles.Add(role);
        db.Users.Add(new User
        {
            Id = userId,
            Email = _currentUser.Email ?? "test@nexus3pl.local",
            FirstName = "Test",
            LastName = "Staff",
            PasswordHash = "h",
            UserType = UserType.Staff,
            AssignedFacilityId = facId,
            Status = UserStatus.Active
        });
        db.SaveChanges();

        db.UserRoles.Add(new UserRole { UserId = userId, RoleId = role.Id });
        foreach (var p in _currentUser.GrantedPermissions)
        {
            db.RolePermissions.Add(new RolePermission { RoleId = role.Id, PermissionKey = p, AccessLevel = AccessLevel.Admin });
        }
        db.SaveChanges();

        return new GetEntitySchemaQueryHandler(new SchemaEngineService(_currentUser, db));
    }

    [Fact]
    public async Task Handle_WhenCallerHasViewPermission_ReturnsAuthoritativeSchema()
    {
        // Arrange
        _currentUser.GrantedPermissions.Add(Permissions.Clients.View);
        _currentUser.GrantedPermissions.Add(Permissions.Clients.Create);
        _currentUser.GrantedPermissions.Add(Permissions.Clients.Edit);
        _currentUser.GrantedPermissions.Add(Permissions.Clients.Delete);

        var handler = CreateHandler(asSuperAdmin: true);

        // Act
        var result = await handler.Handle(new GetEntitySchemaQuery("Client"), CancellationToken.None);

        // Assert
        Assert.NotNull(result);
        Assert.Equal("Client", result.Name);
        Assert.Equal("1.0.0", result.Version);
        Assert.Equal("Client Tenant", result.Title);
        Assert.Equal("id", result.PrimaryKey);
        Assert.NotEmpty(result.Fields);
        Assert.Contains(result.Fields, f => f.Name == "accountCode");
        Assert.Contains(result.Fields, f => f.Name == "companyName");
        Assert.Contains(result.Fields, f => f.Name == "slaTier");
        Assert.NotEmpty(result.Views.List.Columns);
        Assert.Contains(result.Actions, a => a.Id == "create");
        Assert.Contains(result.Actions, a => a.Id == "edit");
    }

    [Fact]
    public async Task Handle_WhenCallerLacksViewPermission_ThrowsForbiddenException()
    {
        // Arrange: View permission omitted
        var handler = CreateHandler(asSuperAdmin: false);

        // Act & Assert
        var ex = await Assert.ThrowsAsync<ForbiddenException>(() =>
            handler.Handle(new GetEntitySchemaQuery("Client"), CancellationToken.None));
        Assert.Contains("clients:view", ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Handle_WhenCallerLacksCreatePermission_PrunesCreateActionFromSchema()
    {
        // Arrange: View and Edit granted, but Create and Delete omitted
        _currentUser.GrantedPermissions.Add(Permissions.Clients.View);
        _currentUser.GrantedPermissions.Add(Permissions.Clients.Edit);

        var handler = CreateHandler(asSuperAdmin: false);

        // Act
        var result = await handler.Handle(new GetEntitySchemaQuery("Client"), CancellationToken.None);

        // Assert: Create and deactivate actions pruned on server side
        Assert.NotNull(result);
        Assert.DoesNotContain(result.Actions, a => a.Id == "create");
        Assert.Contains(result.Actions, a => a.Id == "edit");
        Assert.DoesNotContain(result.Actions, a => a.Id == "deactivate");
    }

    [Fact]
    public async Task Handle_WhenSchemaDoesNotExist_ThrowsEntityNotFoundException()
    {
        // Arrange
        _currentUser.GrantedPermissions.Add(Permissions.Clients.View);
        var handler = CreateHandler(asSuperAdmin: false);

        // Act & Assert
        await Assert.ThrowsAsync<EntityNotFoundException>(() =>
            handler.Handle(new GetEntitySchemaQuery("NonExistentEntity_XYZ"), CancellationToken.None));
    }

    private sealed class TestDateTimeProvider : IDateTimeProvider
    {
        public DateTime UtcNow => DateTime.UtcNow;
    }
}
