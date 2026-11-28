using EvalQueue.Core.Jobs;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace EvalQueue.Infrastructure.Persistence.Configurations;

/// <summary>The job_attempts table: one row per processing attempt (audit trail for retries).</summary>
internal sealed class JobAttemptConfiguration : IEntityTypeConfiguration<JobAttempt>
{
    public void Configure(EntityTypeBuilder<JobAttempt> builder)
    {
        builder.ToTable("job_attempts");
        builder.HasKey(a => a.Id);
        builder.Property(a => a.Id).ValueGeneratedNever();
        builder.Property(a => a.Outcome).HasConversion<string>().HasMaxLength(32);
        builder.Property(a => a.FailureKind).HasConversion<string>().HasMaxLength(32);
        builder.Property(a => a.Error).HasMaxLength(4000);

        // Not unique: a Released attempt gives its number back to the next attempt.
        builder.HasIndex(a => new { a.JobId, a.AttemptNumber });
    }
}
