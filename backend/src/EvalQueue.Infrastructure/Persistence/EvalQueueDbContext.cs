using EvalQueue.Core.Jobs;
using Microsoft.EntityFrameworkCore;

namespace EvalQueue.Infrastructure.Persistence;

public sealed class EvalQueueDbContext(DbContextOptions<EvalQueueDbContext> options) : DbContext(options)
{
    public DbSet<Job> Jobs => Set<Job>();

    public DbSet<JobAttempt> JobAttempts => Set<JobAttempt>();

    protected override void OnModelCreating(ModelBuilder modelBuilder) =>
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(EvalQueueDbContext).Assembly);
}
