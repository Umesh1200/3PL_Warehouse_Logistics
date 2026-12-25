using Microsoft.EntityFrameworkCore;
using Warehouse3PL.Application.Common.Interfaces;
using Warehouse3PL.Application.Common.Security;
using Warehouse3PL.Domain.Constants;
using Warehouse3PL.Domain.Entities.Security;
using Warehouse3PL.Domain.Enums;
using Warehouse3PL.Infrastructure.Persistence;
using Warehouse3PL.Infrastructure.Services.Analytics;

namespace Warehouse3PL.UnitTests.Common;

/// <summary>
/// Phase 7.5.1A (P751A-F05): Helper for legacy unit tests that directly instantiate analytics controllers
/// or TransportationAnalyticsAuthorization. Seeds real authoritative User, Role, RolePermission, and UserRole
/// records into the test DbContext so fail-closed DB-authoritative authorization is always exercised.
/// </summary>
public static class AnalyticsTestAuthHelper
{
    public static AnalyticsAuthorization CreateAnalyticsAuth(
        ApplicationDbContext db,
        ICurrentUserContext user,
        bool seedUserIfMissing = true)
    {
        if (seedUserIfMissing && user.IsAuthenticated && user.UserId.HasValue && user.UserId.Value != Guid.Empty)
        {
            SeedUserFromContext(db, user);
        }

        return new AnalyticsAuthorization(db, user, new PartnerMasterAuthorization(db, user));
    }

    public static PolicyMasterAuthorization CreatePolicyAuth(
        ApplicationDbContext db,
        ICurrentUserContext user,
        bool seedUserIfMissing = true)
    {
        if (seedUserIfMissing && user.IsAuthenticated && user.UserId.HasValue && user.UserId.Value != Guid.Empty)
        {
            SeedUserFromContext(db, user);
        }

        return new PolicyMasterAuthorization(db, user);
    }

    public static TransportationAnalyticsAuthorization CreateTransportAuth(
        ApplicationDbContext db,
        ICurrentUserContext user,
        bool seedUserIfMissing = true)
    {
        var auth = CreateAnalyticsAuth(db, user, seedUserIfMissing);
        return new TransportationAnalyticsAuthorization(db, user, auth);
    }

    public static Warehouse3PL.WebApi.Controllers.SlottingOptimizationController CreateSlottingController(
        ApplicationDbContext db,
        ICurrentUserContext user,
        ISlottingOptimizationService slottingService,
        IRelocationRecommendationService? relocationService = null,
        IPolicyMasterService? policyService = null)
    {
        var policyAuth = CreatePolicyAuth(db, user);
        var analyticsAuth = CreateAnalyticsAuth(db, user);
        return new Warehouse3PL.WebApi.Controllers.SlottingOptimizationController(
            slottingService,
            relocationService ?? new RelocationRecommendationService(db, user, Microsoft.Extensions.Logging.Abstractions.NullLogger<RelocationRecommendationService>.Instance),
            policyService ?? new Warehouse3PL.Application.Common.Services.PolicyMasterService(db, policyAuth, user),
            policyAuth,
            analyticsAuth);
    }

    public static void SeedUserFromContext(ApplicationDbContext db, ICurrentUserContext user)
    {
        var userId = user.UserId!.Value;
        var existing = db.Users.IgnoreQueryFilters()
            .Include(u => u.UserRoles)
            .FirstOrDefault(u => u.Id == userId);

        var effectiveType = user.UserType ?? (user.TenantId.HasValue ? UserType.Client : UserType.Staff);
        var roleName = user.IsSuperAdmin ? SystemRoles.SuperAdmin : $"TestRole_{userId:N}";
        var role = db.Roles.IgnoreQueryFilters().FirstOrDefault(r => r.RoleName == roleName);
        if (role == null)
        {
            var nextRoleId = (db.Roles.IgnoreQueryFilters().Select(r => (int?)r.Id).Max() ?? 1000) + 1;
            role = new Role
            {
                Id = nextRoleId,
                RoleName = roleName,
                Description = roleName,
                IsSystemRole = user.IsSuperAdmin
            };
            var perms = user.IsSuperAdmin
                ? Permissions.GetAllPermissions()
                : (user.Permissions.Count > 0
                    ? user.Permissions
                    : Permissions.GetAllPermissions().Where(p => !string.Equals(p, Permissions.Analytics.MultiFacilityView, StringComparison.OrdinalIgnoreCase)));
            var nextRpId = (db.RolePermissions.IgnoreQueryFilters().Select(rp => (long?)rp.Id).Max() ?? 10000) + 1;
            foreach (var p in perms.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                role.RolePermissions.Add(new RolePermission
                {
                    Id = nextRpId++,
                    RoleId = nextRoleId,
                    PermissionKey = p,
                    AccessLevel = AccessLevel.Write
                });
            }
            db.Roles.Add(role);
        }

        if (existing != null)
        {
            if (user.FacilityId.HasValue && !existing.AssignedFacilityId.HasValue)
                existing.AssignedFacilityId = user.FacilityId;
            if (!existing.UserRoles.Any())
                existing.UserRoles.Add(new UserRole { UserId = userId, RoleId = role.Id });
            db.SaveChanges();
            return;
        }

        var dbUser = new User
        {
            Id = userId,
            Email = user.Email ?? $"{userId:N}@test.local",
            PasswordHash = "TEST_HASH",
            FirstName = "Test",
            LastName = effectiveType.ToString(),
            UserType = effectiveType,
            AssignedFacilityId = user.FacilityId,
            ClientId = user.TenantId,
            Status = UserStatus.Active
        };
        dbUser.UserRoles.Add(new UserRole { UserId = userId, RoleId = role.Id });
        db.Users.Add(dbUser);
        db.SaveChanges();
    }
}
