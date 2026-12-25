using Microsoft.EntityFrameworkCore;
using Vilco.Application.Common;
using Vilco.Domain.Organizations;

namespace Vilco.Application.Organizations;

public sealed record OrganizationDto(Guid Id, string Name, OrganizationRole Role, DateTime CreatedAtUtc);

public sealed record MemberDto(
    Guid UserId,
    string Email,
    string DisplayName,
    OrganizationRole Role,
    DateTime CreatedAtUtc);

public sealed record CreateOrganizationRequest(string? Name);

public sealed record AddMemberRequest(string? Email, OrganizationRole Role);

public sealed record ChangeRoleRequest(OrganizationRole Role);

public sealed class OrganizationService(
    IVilcoDbContext database,
    AccessControl access,
    ActivityRecorder activity,
    IRequestContext request,
    IUserDirectory users,
    TimeProvider clock)
{
    private DateTime NowUtc => clock.GetUtcNow().UtcDateTime;

    public async Task<IReadOnlyList<OrganizationDto>> ListAsync(CancellationToken cancellationToken)
    {
        var userId = request.UserId;
        return await database.Organizations
            .SelectMany(
                organization => organization.Members.Where(member => member.UserId == userId),
                (organization, member) => new { organization, member.Role })
            .OrderBy(row => row.organization.Name)
            .Select(row => new OrganizationDto(
                row.organization.Id,
                row.organization.Name,
                row.Role,
                row.organization.CreatedAtUtc))
            .Take(Paging.MaxPageSize)
            .ToListAsync(cancellationToken);
    }

    public async Task<OrganizationDto> CreateAsync(CreateOrganizationRequest input, CancellationToken cancellationToken)
    {
        var name = Validate.RequiredText(input.Name, "name", Organization.NameMaxLength);
        var organization = Organization.Create(name, request.UserId, NowUtc);
        database.Organizations.Add(organization);
        activity.Audit("organization.created", "organization", organization.Id, organization.Id);
        await database.SaveChangesAsync(cancellationToken);
        return new OrganizationDto(
            organization.Id,
            organization.Name,
            OrganizationRole.Owner,
            organization.CreatedAtUtc);
    }

    public async Task<IReadOnlyList<MemberDto>> ListMembersAsync(
        Guid organizationId,
        CancellationToken cancellationToken)
    {
        await access.RequireOrganizationAsync(organizationId, OrganizationRole.Viewer, cancellationToken);
        var members = await database.Organizations
            .Where(organization => organization.Id == organizationId)
            .SelectMany(organization => organization.Members)
            .OrderBy(member => member.CreatedAtUtc)
            .Take(500)
            .Select(member => new { member.UserId, member.Role, member.CreatedAtUtc })
            .ToListAsync(cancellationToken);
        var profiles = await users.GetAsync([.. members.Select(member => member.UserId)], cancellationToken);
        return [.. members.Select(member =>
        {
            var profile = profiles.GetValueOrDefault(member.UserId);
            return new MemberDto(
                member.UserId,
                profile?.Email ?? string.Empty,
                profile?.DisplayName ?? "Unknown user",
                member.Role,
                member.CreatedAtUtc);
        })];
    }

    public async Task AddMemberAsync(
        Guid organizationId,
        AddMemberRequest input,
        CancellationToken cancellationToken)
    {
        var actorRole = await access.RequireOrganizationAsync(
            organizationId,
            OrganizationRole.Admin,
            cancellationToken);
        var email = Validate.RequiredText(input.Email, "email", 254);
        var role = Validate.DefinedEnum(input.Role, "role");
        var user = await users.FindConfirmedByEmailAsync(email, cancellationToken)
            ?? throw new RequestInvalidException("email", "No confirmed Vilco account uses this email address.");
        var organization = await LoadAsync(organizationId, cancellationToken);
        organization.AddMember(user.Id, role, actorRole, NowUtc);
        activity.Audit("member.added", "user", user.Id, organizationId, metadata: new { role = role.ToString() });
        await database.SaveChangesAsync(cancellationToken);
    }

    public async Task ChangeRoleAsync(
        Guid organizationId,
        Guid userId,
        ChangeRoleRequest input,
        CancellationToken cancellationToken)
    {
        var actorRole = await access.RequireOrganizationAsync(
            organizationId,
            OrganizationRole.Admin,
            cancellationToken);
        var role = Validate.DefinedEnum(input.Role, "role");
        var organization = await LoadAsync(organizationId, cancellationToken);
        organization.ChangeRole(userId, role, actorRole, NowUtc);
        activity.Audit("member.role_changed", "user", userId, organizationId, metadata: new { role = role.ToString() });
        await database.SaveChangesAsync(cancellationToken);
    }

    public async Task RemoveMemberAsync(Guid organizationId, Guid userId, CancellationToken cancellationToken)
    {
        var actorRole = await access.RequireOrganizationAsync(
            organizationId,
            OrganizationRole.Admin,
            cancellationToken);
        var organization = await LoadAsync(organizationId, cancellationToken);
        organization.RemoveMember(userId, actorRole, NowUtc);
        activity.Audit("member.removed", "user", userId, organizationId);
        await database.SaveChangesAsync(cancellationToken);
    }

    private Task<Organization> LoadAsync(Guid organizationId, CancellationToken cancellationToken) =>
        database.Organizations
            .Include(organization => organization.Members)
            .FirstAsync(organization => organization.Id == organizationId, cancellationToken);
}
