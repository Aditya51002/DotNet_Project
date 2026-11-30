using DotNet_Project.Data;
using DotNet_Project.DTOs;
using Microsoft.EntityFrameworkCore;

namespace DotNet_Project.Services.Capabilities;

public interface ICapabilityAuthorizationService
{
    Task<CapabilityAuthorizationResult> AuthorizeAsync(
        CapabilityExecutionContext context,
        CapabilityDefinition capability,
        CancellationToken cancellationToken = default);
}

public class CapabilityAuthorizationService(ApplicationDbContext db) : ICapabilityAuthorizationService
{
    public async Task<CapabilityAuthorizationResult> AuthorizeAsync(
        CapabilityExecutionContext context,
        CapabilityDefinition capability,
        CancellationToken cancellationToken = default)
    {
        if (!capability.IsEnabled)
        {
            return CapabilityAuthorizationResult.Deny("DISABLED", $"Capability '{capability.Id}' is disabled.");
        }

        if (string.IsNullOrWhiteSpace(context.UserId))
        {
            return CapabilityAuthorizationResult.Deny("UNAUTHENTICATED", "Authenticated user identity is required.");
        }

        if (!capability.AllowedRoles.Contains(context.Role, StringComparer.OrdinalIgnoreCase))
        {
            return CapabilityAuthorizationResult.Deny("ROLE_DENIED", $"Role '{context.Role}' cannot invoke '{capability.Id}'.");
        }

        if (!capability.AllowedBuddyModes.Contains(context.BuddyMode, StringComparer.OrdinalIgnoreCase))
        {
            return CapabilityAuthorizationResult.Deny("MODE_DENIED", $"Buddy mode '{context.BuddyMode}' cannot invoke '{capability.Id}'.");
        }

        if (capability.RequiresChildOwnership)
        {
            if (string.Equals(context.Role, "Child", StringComparison.OrdinalIgnoreCase))
            {
                var childProfile = await db.ChildProfiles
                    .AsNoTracking()
                    .Where(c => c.ChildUserId == context.UserId)
                    .Select(c => new { c.Id })
                    .FirstOrDefaultAsync(cancellationToken);

                if (childProfile is null)
                {
                    return CapabilityAuthorizationResult.Deny("OWNERSHIP_DENIED", "Child profile not found for authenticated user.");
                }

                if (context.ChildProfileId.HasValue && context.ChildProfileId.Value != childProfile.Id)
                {
                    return CapabilityAuthorizationResult.Deny("OWNERSHIP_DENIED", "Child cannot target another child's profile.");
                }
            }
            else if (string.Equals(context.Role, "Parent", StringComparison.OrdinalIgnoreCase))
            {
                if (!context.ChildProfileId.HasValue)
                {
                    return CapabilityAuthorizationResult.Deny("OWNERSHIP_REQUIRED", "A valid childProfileId owned by the parent is required.");
                }

                var ownsChild = await db.ChildProfiles
                    .AsNoTracking()
                    .AnyAsync(c => c.Id == context.ChildProfileId.Value && c.ParentUserId == context.UserId, cancellationToken);

                if (!ownsChild)
                {
                    return CapabilityAuthorizationResult.Deny("OWNERSHIP_DENIED", "Parent does not own the requested child profile.");
                }
            }
        }

        return CapabilityAuthorizationResult.Allow();
    }
}
