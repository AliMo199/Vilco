using System.Text.Json;
using Vilco.Domain.Operations;

namespace Vilco.Application.Common;

/// <summary>Adds audit records and events to the current unit of work. The caller saves.</summary>
public sealed class ActivityRecorder(IVilcoDbContext database, IRequestContext request, TimeProvider clock)
{
    public void Audit(
        string action,
        string resourceType,
        Guid resourceId,
        Guid? organizationId,
        Guid? projectId = null,
        object? metadata = null) =>
        database.AuditEvents.Add(new AuditEvent
        {
            Action = action,
            ResourceType = resourceType,
            ResourceId = resourceId,
            OrganizationId = organizationId,
            ProjectId = projectId,
            ActorUserId = request.UserId,
            CorrelationId = request.CorrelationId,
            OccurredAtUtc = clock.GetUtcNow().UtcDateTime,
            MetadataJson = metadata is null ? null : JsonSerializer.Serialize(metadata, JsonSerializerOptions.Web),
        });

    public void Publish(string type, Guid projectId, Guid? jobId, object payload) =>
        database.OutboxMessages.Add(new OutboxMessage
        {
            Type = type,
            OccurredAtUtc = clock.GetUtcNow().UtcDateTime,
            CorrelationId = request.CorrelationId,
            ProjectId = projectId,
            JobId = jobId,
            PayloadJson = JsonSerializer.Serialize(payload, JsonSerializerOptions.Web),
        });
}
