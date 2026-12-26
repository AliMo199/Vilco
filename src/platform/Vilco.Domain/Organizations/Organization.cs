using Vilco.Domain.Common;

namespace Vilco.Domain.Organizations;

/// <summary>Ordered by privilege, so roles can be compared.</summary>
public enum OrganizationRole
{
    Viewer = 1,
    Member = 2,
    Admin = 3,
    Owner = 4,
}

public sealed class OrganizationMember
{
    private OrganizationMember()
    {
    }

    internal OrganizationMember(Guid organizationId, Guid userId, OrganizationRole role, DateTime nowUtc)
    {
        OrganizationId = organizationId;
        UserId = userId;
        Role = role;
        CreatedAtUtc = nowUtc;
    }

    public Guid OrganizationId { get; private set; }

    public Guid UserId { get; private set; }

    public OrganizationRole Role { get; internal set; }

    public DateTime CreatedAtUtc { get; private set; }
}

public sealed class Organization
{
    public const int NameMaxLength = 120;

    private readonly List<OrganizationMember> _members = [];

    private Organization()
    {
    }

    public Guid Id { get; private set; }

    public string Name { get; private set; } = string.Empty;

    public Guid CreatedByUserId { get; private set; }

    public DateTime CreatedAtUtc { get; private set; }

    public DateTime UpdatedAtUtc { get; private set; }

    /// <summary>The AI provider this organization allows its screens to be sent to, if any.</summary>
    public string? ExternalAiProvider { get; private set; }

    public Guid? ExternalAiConsentByUserId { get; private set; }

    public DateTime? ExternalAiConsentAtUtc { get; private set; }

    public DateTime? DeletedAtUtc { get; private set; }

    public byte[] RowVersion { get; private set; } = [];

    public IReadOnlyCollection<OrganizationMember> Members => _members;

    public static Organization Create(string name, Guid ownerUserId, DateTime nowUtc)
    {
        var organization = new Organization
        {
            Id = Guid.CreateVersion7(),
            Name = name.Trim(),
            CreatedByUserId = ownerUserId,
            CreatedAtUtc = nowUtc,
            UpdatedAtUtc = nowUtc,
        };
        organization._members.Add(
            new OrganizationMember(organization.Id, ownerUserId, OrganizationRole.Owner, nowUtc));
        return organization;
    }

    public OrganizationMember AddMember(Guid userId, OrganizationRole role, OrganizationRole actorRole, DateTime nowUtc)
    {
        EnsureCanManage(actorRole, role);
        if (_members.Any(member => member.UserId == userId))
        {
            throw new DomainRuleException("member_exists", "This person is already a member.");
        }

        var member = new OrganizationMember(Id, userId, role, nowUtc);
        _members.Add(member);
        Touch(nowUtc);
        return member;
    }

    public void ChangeRole(Guid userId, OrganizationRole newRole, OrganizationRole actorRole, DateTime nowUtc)
    {
        var member = Find(userId);
        EnsureCanManage(actorRole, member.Role);
        EnsureCanManage(actorRole, newRole);
        if (newRole != OrganizationRole.Owner)
        {
            EnsureNotLastOwner(member);
        }

        member.Role = newRole;
        Touch(nowUtc);
    }

    public void RemoveMember(Guid userId, OrganizationRole actorRole, DateTime nowUtc)
    {
        var member = Find(userId);
        EnsureCanManage(actorRole, member.Role);
        EnsureNotLastOwner(member);
        _members.Remove(member);
        Touch(nowUtc);
    }

    /// <summary>For people who remove themselves. It needs no role, but the last owner has to stay.</summary>
    public void Leave(Guid userId, DateTime nowUtc)
    {
        var member = Find(userId);
        EnsureNotLastOwner(member);
        _members.Remove(member);
        Touch(nowUtc);
    }

    public void MarkDeleted(DateTime nowUtc)
    {
        Name = "Deleted organization";
        _members.Clear();
        SetExternalAiConsent(null, CreatedByUserId, nowUtc);
        DeletedAtUtc = nowUtc;
    }

    /// <summary>
    /// Marks that the organization uses up part of a limit. Two starts at the same moment then conflict on this row, so
    /// they cannot both take the last free place.
    /// </summary>
    public void ReserveUsage(DateTime nowUtc) => Touch(nowUtc);

    /// <summary>Consent names one provider, so switching providers needs new consent.</summary>
    public void SetExternalAiConsent(string? provider, Guid userId, DateTime nowUtc)
    {
        ExternalAiProvider = provider;
        ExternalAiConsentByUserId = userId;
        ExternalAiConsentAtUtc = nowUtc;
        Touch(nowUtc);
    }

    private static void EnsureCanManage(OrganizationRole actorRole, OrganizationRole affectedRole)
    {
        if (actorRole < OrganizationRole.Admin || affectedRole > actorRole)
        {
            throw new DomainRuleException("role_not_permitted", "Your role does not allow this membership change.");
        }
    }

    private OrganizationMember Find(Guid userId) =>
        _members.FirstOrDefault(member => member.UserId == userId)
        ?? throw new DomainRuleException("member_not_found", "This person is not a member.");

    private void EnsureNotLastOwner(OrganizationMember member)
    {
        if (member.Role == OrganizationRole.Owner
            && _members.Count(candidate => candidate.Role == OrganizationRole.Owner) == 1)
        {
            throw new DomainRuleException("last_owner", "An organization must keep at least one owner.");
        }
    }

    // Updating the parent row bumps its RowVersion, so concurrent membership edits
    // cannot both pass the last-owner check.
    private void Touch(DateTime nowUtc) => UpdatedAtUtc = nowUtc;
}
