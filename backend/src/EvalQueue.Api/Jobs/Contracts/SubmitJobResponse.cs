using System.ComponentModel;
using EvalQueue.Core.Jobs;

namespace EvalQueue.Api.Jobs.Contracts;

/// <summary>Body of the 202 response to POST /jobs.</summary>
public sealed record SubmitJobResponse(
    [property: Description("Id of the new job (UUID v7).")] Guid JobId,
    [property: Description("Always \"Queued\" on submission.")] JobStatus Status);
