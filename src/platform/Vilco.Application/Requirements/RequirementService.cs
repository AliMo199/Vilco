using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Vilco.Application.Common;
using Vilco.Domain.Analysis;
using Vilco.Domain.Organizations;
using Vilco.Domain.Projects;
using Vilco.Domain.Requirements;

namespace Vilco.Application.Requirements;

public sealed record QuestionDto(
    Guid Id,
    string Prompt,
    string Reason,
    IReadOnlyList<QuestionOption> Options,
    QuestionStatus Status,
    string? AnswerValue,
    string? AnswerText,
    string RowVersion);

/// <summary>Value is null to leave the question undecided.</summary>
public sealed record AnswerRequest(string? Value, string? Text, string? RowVersion);

public sealed record RequirementDto(
    Guid Id,
    string Key,
    string Title,
    string Description,
    RequirementType Type,
    RequirementPriority Priority,
    EvidenceStatus EvidenceStatus,
    ReviewStatus ReviewStatus,
    bool IsFromQuestion,
    string RowVersion);

public sealed record RequirementRequest(
    string? Title,
    string? Description,
    RequirementType Type,
    RequirementPriority Priority,
    ReviewStatus ReviewStatus,
    string? RowVersion);

public sealed record RequirementDecisionDto(
    string Title,
    string Description,
    RequirementType Type,
    RequirementPriority Priority,
    ReviewStatus ReviewStatus,
    string? DecidedByName,
    DateTime DecidedAtUtc);

/// <summary>Loads what the user kept from the latest finished analysis.</summary>
public sealed class ReviewedDesignReader(IVilcoDbContext database)
{
    public async Task<(Guid RunId, ReviewedDesign Design)> ReadAsync(Guid projectId, CancellationToken cancellationToken)
    {
        var runId = await database.AnalysisRuns
            .Where(run => run.ProjectId == projectId && run.Status == AnalysisRunStatus.Completed)
            .OrderByDescending(run => run.CreatedAtUtc)
            .Select(run => (Guid?)run.Id)
            .FirstOrDefaultAsync(cancellationToken)
            ?? throw new ConflictException("no_analysis", "Analyze your designs first.");
        var screens = await database.DesignScreens.AsNoTracking()
            .Where(screen => screen.RunId == runId
                && screen.Status == ScreenStatus.Ready
                && screen.ReviewStatus != ReviewStatus.Rejected)
            .OrderBy(screen => screen.Position)
            .ToListAsync(cancellationToken);
        if (screens.Count == 0)
        {
            throw new ConflictException("no_screens", "The latest analysis has no usable screens.");
        }

        var screenIds = screens.ConvertAll(screen => screen.Id);
        var elements = await database.DesignElements.AsNoTracking()
            .Where(element => screenIds.Contains(element.ScreenId) && element.ReviewStatus != ReviewStatus.Rejected)
            // Reading order, so that questions and record fields follow the screen.
            .OrderBy(element => element.Y)
            .ThenBy(element => element.X)
            .ThenBy(element => element.Position)
            .ToListAsync(cancellationToken);
        var links = await database.ScreenLinks.AsNoTracking()
            .Where(link => link.RunId == runId && link.ReviewStatus != ReviewStatus.Rejected)
            .ToListAsync(cancellationToken);
        var elementIds = elements.Select(element => element.Id).ToHashSet();
        links.RemoveAll(link => !elementIds.Contains(link.ElementId) || !screenIds.Contains(link.ToScreenId));

        var byScreen = elements.ToLookup(element => element.ScreenId);
        return (runId, new ReviewedDesign(
            [.. screens.Select(screen => new ReviewedScreen(screen, [.. byScreen[screen.Id]]))],
            links));
    }
}

public sealed class RequirementService(
    IVilcoDbContext database,
    AccessControl access,
    ActivityRecorder activity,
    IRequestContext request,
    ReviewedDesignReader designs,
    IUserDirectory users,
    TimeProvider clock)
{
    private DateTime NowUtc => clock.GetUtcNow().UtcDateTime;

    public async Task<IReadOnlyList<QuestionDto>> ListQuestionsAsync(Guid projectId, CancellationToken cancellationToken)
    {
        await access.RequireProjectAsync(projectId, OrganizationRole.Viewer, cancellationToken);
        var questions = await database.RequirementQuestions.AsNoTracking()
            .Where(question => question.ProjectId == projectId && question.IsCurrent)
            .OrderBy(question => question.Position)
            .ToListAsync(cancellationToken);
        return questions.ConvertAll(ToDto);
    }

    /// <summary>Brings the questions in line with the latest reviewed analysis, and keeps answers that still apply.</summary>
    public async Task<IReadOnlyList<QuestionDto>> RefreshQuestionsAsync(
        Guid projectId,
        CancellationToken cancellationToken)
    {
        var project = await RequireEditableAsync(projectId, cancellationToken);
        var (_, design) = await designs.ReadAsync(projectId, cancellationToken);
        await SyncQuestionsAsync(projectId, design, cancellationToken);
        if (project.Status == ProjectStatus.AnalysisReady)
        {
            project.TransitionTo(ProjectStatus.NeedsInput, NowUtc);
        }

        await database.SaveChangesAsync(cancellationToken);
        return await ListQuestionsAsync(projectId, cancellationToken);
    }

    /// <summary>Adds the changes to the current unit of work. The caller saves.</summary>
    public async Task<IReadOnlyList<RequirementQuestion>> SyncQuestionsAsync(
        Guid projectId,
        ReviewedDesign design,
        CancellationToken cancellationToken)
    {
        var existing = await database.RequirementQuestions
            .Where(question => question.ProjectId == projectId)
            .ToDictionaryAsync(question => question.Key, StringComparer.Ordinal, cancellationToken);
        var requirements = await database.Requirements
            .Where(requirement => requirement.ProjectId == projectId && requirement.QuestionId != null)
            .ToDictionaryAsync(requirement => requirement.QuestionId!.Value, cancellationToken);
        var current = new List<RequirementQuestion>();
        foreach (var plan in QuestionPlanner.Plan(design))
        {
            if (!existing.Remove(plan.Key, out var question))
            {
                question = RequirementQuestion.Create(projectId, plan.Key);
                database.RequirementQuestions.Add(question);
            }

            question.Describe(
                current.Count,
                plan.Subject,
                plan.Prompt,
                plan.Reason,
                JsonSerializer.Serialize(plan.Options, JsonSerializerOptions.Web),
                JsonSerializer.Serialize(plan.SubjectIds, JsonSerializerOptions.Web));
            if (question.Status == QuestionStatus.Answered
                && plan.Options.All(option => option.Value != question.AnswerValue))
            {
                question.Reopen();
                Withdraw(requirements, question.Id);
            }

            current.Add(question);
        }

        foreach (var outdated in existing.Values.Where(question => question.IsCurrent))
        {
            outdated.Retire();
            Withdraw(requirements, outdated.Id);
        }

        // A question that returns with its old answer brings its requirement back.
        foreach (var question in current.Where(question => question.Status != QuestionStatus.Open))
        {
            if (requirements.TryGetValue(question.Id, out var requirement)
                && requirement is { ReviewStatus: ReviewStatus.Rejected, EvidenceStatus: not EvidenceStatus.ManuallyEdited })
            {
                ApplyAnswer(requirement, question);
            }
        }

        return current;
    }

    public async Task<QuestionDto> AnswerAsync(
        Guid projectId,
        Guid questionId,
        AnswerRequest input,
        CancellationToken cancellationToken)
    {
        await RequireEditableAsync(projectId, cancellationToken);
        var question = await database.RequirementQuestions.FirstOrDefaultAsync(
            candidate => candidate.Id == questionId && candidate.ProjectId == projectId && candidate.IsCurrent,
            cancellationToken)
            ?? throw new ResourceNotFoundException("Question");
        EnsureCurrent(input.RowVersion, question.RowVersion);
        if (input.Value is null)
        {
            question.LeaveUndecided(request.UserId, NowUtc);
        }
        else
        {
            var option = ReadOptions(question).FirstOrDefault(candidate => candidate.Value == input.Value)
                ?? throw new RequestInvalidException("value", "Choose one of the listed answers.");
            var text = option.TextLabel is null
                ? null
                : Validate.RequiredText(input.Text, "text", RequirementQuestion.AnswerTextMaxLength);
            question.Answer(option.Value, text, request.UserId, NowUtc);
        }

        var requirement = await database.Requirements.FirstOrDefaultAsync(
            candidate => candidate.QuestionId == questionId,
            cancellationToken);
        if (requirement is null)
        {
            requirement = await CreateRequirementAsync(projectId, questionId, cancellationToken);
        }

        ApplyAnswer(requirement, question);
        RecordDecision(requirement);
        await database.SaveChangesAsync(cancellationToken);
        return ToDto(question);
    }

    public async Task<IReadOnlyList<RequirementDto>> ListAsync(Guid projectId, CancellationToken cancellationToken)
    {
        await access.RequireProjectAsync(projectId, OrganizationRole.Viewer, cancellationToken);
        var requirements = await database.Requirements.AsNoTracking()
            .Where(requirement => requirement.ProjectId == projectId)
            .OrderBy(requirement => requirement.Number)
            .Take(500)
            .ToListAsync(cancellationToken);
        return requirements.ConvertAll(ToDto);
    }

    public async Task<RequirementDto> AddAsync(
        Guid projectId,
        RequirementRequest input,
        CancellationToken cancellationToken)
    {
        var project = await RequireEditableAsync(projectId, cancellationToken);
        var requirement = await CreateRequirementAsync(projectId, null, cancellationToken);
        Edit(requirement, input);
        activity.Audit("requirement.added", "requirement", requirement.Id, project.OrganizationId, projectId);
        await database.SaveChangesAsync(cancellationToken);
        return ToDto(requirement);
    }

    public async Task<RequirementDto> UpdateAsync(
        Guid projectId,
        Guid requirementId,
        RequirementRequest input,
        CancellationToken cancellationToken)
    {
        await RequireEditableAsync(projectId, cancellationToken);
        var requirement = await FindAsync(projectId, requirementId, cancellationToken);
        if (requirement.QuestionId is not null)
        {
            throw new ConflictException("answered_by_question", "Change the answer to the question instead.");
        }

        EnsureCurrent(input.RowVersion, requirement.RowVersion);
        Edit(requirement, input);
        await database.SaveChangesAsync(cancellationToken);
        return ToDto(requirement);
    }

    public async Task<IReadOnlyList<RequirementDecisionDto>> ListHistoryAsync(
        Guid projectId,
        Guid requirementId,
        CancellationToken cancellationToken)
    {
        await access.RequireProjectAsync(projectId, OrganizationRole.Viewer, cancellationToken);
        await FindAsync(projectId, requirementId, cancellationToken);
        var decisions = await database.RequirementDecisions.AsNoTracking()
            .Where(decision => decision.RequirementId == requirementId)
            .OrderByDescending(decision => decision.DecidedAtUtc)
            .Take(100)
            .ToListAsync(cancellationToken);
        var people = await users.GetAsync(
            [.. decisions.Select(decision => decision.DecidedByUserId).Distinct()],
            cancellationToken);
        return decisions.ConvertAll(decision => new RequirementDecisionDto(
            decision.Title,
            decision.Description,
            decision.Type,
            decision.Priority,
            decision.ReviewStatus,
            people.GetValueOrDefault(decision.DecidedByUserId)?.DisplayName,
            decision.DecidedAtUtc));
    }

    public static IReadOnlyList<QuestionOption> ReadOptions(RequirementQuestion question) =>
        JsonSerializer.Deserialize<IReadOnlyList<QuestionOption>>(question.OptionsJson, JsonSerializerOptions.Web)!;

    private static void EnsureCurrent(string? supplied, byte[] current)
    {
        if (!string.Equals(supplied, Convert.ToBase64String(current), StringComparison.Ordinal))
        {
            throw new ConflictException("stale_version", "Someone else changed this. Reload and try again.");
        }
    }

    private static QuestionDto ToDto(RequirementQuestion question) => new(
        question.Id,
        question.Prompt,
        question.Reason,
        ReadOptions(question),
        question.Status,
        question.AnswerValue,
        question.AnswerText,
        Convert.ToBase64String(question.RowVersion));

    private static RequirementDto ToDto(ProjectRequirement requirement) => new(
        requirement.Id,
        requirement.Key,
        requirement.Title,
        requirement.Description,
        requirement.Type,
        requirement.Priority,
        requirement.EvidenceStatus,
        requirement.ReviewStatus,
        requirement.QuestionId is not null,
        Convert.ToBase64String(requirement.RowVersion));

    private void ApplyAnswer(ProjectRequirement requirement, RequirementQuestion question)
    {
        var isDecided = question.Status == QuestionStatus.Answered;
        var answer = "Not decided yet";
        if (isDecided)
        {
            var label = ReadOptions(question).First(option => option.Value == question.AnswerValue).Label;
            answer = question.AnswerText is null ? label : $"{label} ({question.AnswerText})";
        }

        var type = !isDecided ? RequirementType.Assumption
            : question.Key is QuestionPlanner.AccessKey or QuestionPlanner.PaymentsKey ? RequirementType.Constraint
            : RequirementType.Functional;
        requirement.SetFromAnswer($"{question.Subject}: {answer}", type, isDecided, NowUtc);
    }

    private void Withdraw(Dictionary<Guid, ProjectRequirement> requirements, Guid questionId)
    {
        if (requirements.TryGetValue(questionId, out var requirement)
            && requirement.ReviewStatus != ReviewStatus.Rejected)
        {
            requirement.Reject(NowUtc);
            RecordDecision(requirement);
        }
    }

    private void Edit(ProjectRequirement requirement, RequirementRequest input)
    {
        requirement.Edit(
            Validate.RequiredText(input.Title, "title", ProjectRequirement.TitleMaxLength),
            Validate.OptionalText(input.Description, "description", ProjectRequirement.DescriptionMaxLength),
            Validate.DefinedEnum(input.Type, "type"),
            Validate.DefinedEnum(input.Priority, "priority"),
            Validate.DefinedEnum(input.ReviewStatus, "reviewStatus"),
            NowUtc);
        RecordDecision(requirement);
    }

    private void RecordDecision(ProjectRequirement requirement) =>
        database.RequirementDecisions.Add(new RequirementDecision
        {
            RequirementId = requirement.Id,
            Title = requirement.Title,
            Description = requirement.Description,
            Type = requirement.Type,
            Priority = requirement.Priority,
            ReviewStatus = requirement.ReviewStatus,
            DecidedByUserId = request.UserId,
            DecidedAtUtc = NowUtc,
        });

    private async Task<ProjectRequirement> CreateRequirementAsync(
        Guid projectId,
        Guid? questionId,
        CancellationToken cancellationToken)
    {
        // A unique index rejects the loser if two people add one at the same moment.
        var last = await database.Requirements
            .Where(requirement => requirement.ProjectId == projectId)
            .MaxAsync(requirement => (int?)requirement.Number, cancellationToken) ?? 0;
        var requirement = ProjectRequirement.Create(projectId, last + 1, questionId, NowUtc);
        database.Requirements.Add(requirement);
        return requirement;
    }

    private async Task<ProjectRequirement> FindAsync(
        Guid projectId,
        Guid requirementId,
        CancellationToken cancellationToken) =>
        await database.Requirements.FirstOrDefaultAsync(
            requirement => requirement.Id == requirementId && requirement.ProjectId == projectId,
            cancellationToken)
        ?? throw new ResourceNotFoundException("Requirement");

    private async Task<Project> RequireEditableAsync(Guid projectId, CancellationToken cancellationToken)
    {
        var project = await access.RequireProjectAsync(projectId, OrganizationRole.Member, cancellationToken);
        project.EnsureDesignChangeAllowed();
        return project;
    }
}
