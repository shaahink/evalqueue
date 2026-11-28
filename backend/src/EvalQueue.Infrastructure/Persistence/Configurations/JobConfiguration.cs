using EvalQueue.Core.Jobs;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace EvalQueue.Infrastructure.Persistence.Configurations;

/// <summary>The jobs table: the submitted request, its queue state and outcome. This table is the queue.</summary>
internal sealed class JobConfiguration : IEntityTypeConfiguration<Job>
{
    public void Configure(EntityTypeBuilder<Job> builder)
    {
        builder.ToTable("jobs");
        builder.HasKey(j => j.Id);
        builder.Property(j => j.Id).ValueGeneratedNever();

        // Submitted request
        builder.Property(j => j.Prompt).IsRequired();
        builder.Property(j => j.Provider).HasConversion<string>().HasMaxLength(32);
        builder.Property(j => j.Model).HasMaxLength(128);
        builder.Property(j => j.ParametersJson).HasColumnName("parameters").HasColumnType("jsonb");
        builder.Property(j => j.EvaluatorMetric).HasMaxLength(64);
        builder.PrimitiveCollection(j => j.PromptRiskSignals).IsRequired();

        // Queue state
        builder.Property(j => j.Status).HasConversion<string>().HasMaxLength(32);

        // Lease guard: every UPDATE includes WHERE lease_token = <value when loaded>, so a worker whose
        // lease was recovered or re-claimed cannot overwrite the job (DbUpdateConcurrencyException).
        builder.Property(j => j.LeaseToken).IsConcurrencyToken();
        builder.Property(j => j.LastError).HasMaxLength(4000);

        // Outcome (columns on jobs; null until the job has run)
        builder.ComplexProperty(j => j.Response, response =>
        {
            response.Property(r => r.Text).HasColumnName("response_text");
            response.Property(r => r.PromptTokens).HasColumnName("response_prompt_tokens");
            response.Property(r => r.CompletionTokens).HasColumnName("response_completion_tokens");
            response.Property(r => r.Latency).HasColumnName("response_latency");
        });
        builder.ComplexProperty(j => j.Evaluation, evaluation =>
        {
            evaluation.Property(e => e.Metric).HasColumnName("evaluation_metric").HasMaxLength(64);
            evaluation.Property(e => e.Score).HasColumnName("evaluation_score");
            evaluation.Property(e => e.DetailsJson).HasColumnName("evaluation_details").HasColumnType("jsonb");
        });

        builder.HasMany(j => j.Attempts)
            .WithOne()
            .HasForeignKey(a => a.JobId)
            .OnDelete(DeleteBehavior.Cascade);
        builder.Navigation(j => j.Attempts).HasField("_attempts").UsePropertyAccessMode(PropertyAccessMode.Field);

        // Claim query: oldest due job first among queued jobs.
        builder.HasIndex(j => new { j.Status, j.NextAttemptAt });

        // Lease reclaim: processing jobs whose lease ran out.
        builder.HasIndex(j => j.LeaseExpiresAt);

        // Listing: newest first.
        builder.HasIndex(j => j.CreatedAt);
    }
}
