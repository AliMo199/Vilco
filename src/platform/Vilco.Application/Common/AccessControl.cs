using Microsoft.EntityFrameworkCore;
using Vilco.Domain.Organizations;
using Vilco.Domain.Projects;

namespace Vilco.Application.Common;

/// <summary>
/// The single place that resolves tenant access. Non-members get "not found"; members without
/// the required role get "forbidden".
/// </summary>
public sealed class AccessControl(IVilcoDbContext database, IRequestContext request)
{
    public async Task<OrganizationRole> RequireOrganizationAsync(
        Guid organizationId,
        OrganizationRole minimumRole,
        CancellationToken cancellationToken)
    {
        var role = await FindRoleAsync(organizationId, cancellationToken)
            ?? throw new ResourceNotFoundException("Organization");
        return role >= minimumRole ? role : throw new AccessDeniedException();
    }

    public async Task<Project> RequireProjectAsync(
        Guid projectId,
        OrganizationRole minimumRole,
        CancellationToken cancellationToken)
    {
        var project = await database.Projects
            .FirstOrDefaultAsync(candidate => candidate.Id == projectId, cancellationToken)
            ?? throw new ResourceNotFoundException("Project");
        var role = await FindRoleAsync(project.OrganizationId, cancellationToken)
            ?? throw new ResourceNotFoundException("Project");
        return role >= minimumRole ? project : throw new AccessDeniedException();
    }

    private async Task<OrganizationRole?> FindRoleAsync(Guid organizationId, CancellationToken cancellationToken)
    {
        var userId = request.UserId;
        return await database.Organizations
            .Where(organization => organization.Id == organizationId)
            .SelectMany(organization => organization.Members)
            .Where(member => member.UserId == userId)
            .Select(member => (OrganizationRole?)member.Role)
            .FirstOrDefaultAsync(cancellationToken);
    }
}
