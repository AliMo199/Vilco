using Vilco.Domain.Common;
using Vilco.Domain.Jobs;
using Vilco.Domain.Organizations;
using Vilco.Domain.Projects;

namespace Vilco.UnitTests;

public sealed class DomainTests
{
    private static readonly DateTime Now = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void Organization_keeps_at_least_one_owner()
    {
        var ownerId = Guid.NewGuid();
        var organization = Organization.Create("Acme", ownerId, Now);

        var removal = Assert.Throws<DomainRuleException>(
            () => organization.RemoveMember(ownerId, OrganizationRole.Owner, Now));
        var demotion = Assert.Throws<DomainRuleException>(
            () => organization.ChangeRole(ownerId, OrganizationRole.Admin, OrganizationRole.Owner, Now));

        Assert.Equal("last_owner", removal.Code);
        Assert.Equal("last_owner", demotion.Code);
    }

    [Fact]
    public void Admin_cannot_grant_or_change_ownership()
    {
        var ownerId = Guid.NewGuid();
        var memberId = Guid.NewGuid();
        var organization = Organization.Create("Acme", ownerId, Now);
        organization.AddMember(memberId, OrganizationRole.Member, OrganizationRole.Admin, Now);

        Assert.Throws<DomainRuleException>(
            () => organization.ChangeRole(memberId, OrganizationRole.Owner, OrganizationRole.Admin, Now));
        Assert.Throws<DomainRuleException>(
            () => organization.RemoveMember(ownerId, OrganizationRole.Admin, Now));
        Assert.Throws<DomainRuleException>(
            () => organization.AddMember(Guid.NewGuid(), OrganizationRole.Viewer, OrganizationRole.Member, Now));
    }

    [Theory]
    [InlineData(ProjectStatus.Draft, ProjectStatus.Uploading, true)]
    [InlineData(ProjectStatus.BlueprintReview, ProjectStatus.BlueprintApproved, true)]
    [InlineData(ProjectStatus.Draft, ProjectStatus.BlueprintApproved, false)]
    [InlineData(ProjectStatus.BlueprintReview, ProjectStatus.Generating, false)]
    [InlineData(ProjectStatus.Generating, ProjectStatus.ExportReady, false)]
    [InlineData(ProjectStatus.Generating, ProjectStatus.Archived, false)]
    [InlineData(ProjectStatus.Archived, ProjectStatus.Draft, false)]
    [InlineData(ProjectStatus.Archived, ProjectStatus.Archived, false)]
    public void Project_transitions_are_enforced(ProjectStatus from, ProjectStatus to, bool allowed) =>
        Assert.Equal(allowed, ProjectStatusTransitions.CanTransition(from, to));

    [Fact]
    public void Every_status_has_a_transition_rule()
    {
        foreach (var from in Enum.GetValues<ProjectStatus>())
        {
            foreach (var to in Enum.GetValues<ProjectStatus>())
            {
                ProjectStatusTransitions.CanTransition(from, to);
            }
        }
    }

    [Fact]
    public void Archived_project_is_read_only()
    {
        var project = Project.Create(Guid.NewGuid(), Guid.NewGuid(), "Shop", "", GenerationScope.Ui, Now);
        project.TransitionTo(ProjectStatus.Archived, Now);

        Assert.Equal(Now, project.ArchivedAtUtc);
        Assert.Throws<DomainRuleException>(() => project.Update("New", "", GenerationScope.Ui, Now));
        Assert.Throws<DomainRuleException>(project.EnsureDesignChangeAllowed);
    }

    [Fact]
    public void Queued_job_cancels_immediately_and_only_once()
    {
        var job = PlatformJob.Create(Guid.NewGuid(), "test", Guid.NewGuid(), "key", "correlation", Now);

        job.RequestCancellation(Now);

        Assert.Equal(JobStatus.Cancelled, job.Status);
        Assert.Throws<DomainRuleException>(() => job.RequestCancellation(Now));
        Assert.Throws<DomainRuleException>(() => job.Succeed(Now));
    }
}
