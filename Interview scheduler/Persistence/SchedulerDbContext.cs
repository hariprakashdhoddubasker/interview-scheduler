using InterviewScheduler.Domain;
using InterviewScheduler.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace InterviewScheduler.Persistence;

/// <summary>
/// Organisations are kept apart in three layers:
/// 1. A global query filter on every <see cref="ITenantOwned"/> entity limits reads to the current organisation.
///    With no tenant the filter matches nothing, so a missing tenant fails closed.
/// 2. SaveChanges refuses to add, change or delete a row of another organisation.
/// 3. Foreign keys include OrgId, so the database itself rejects an interview that points at
///    another organisation's candidate or user.
/// </summary>
public sealed class SchedulerDbContext(
    DbContextOptions<SchedulerDbContext> options,
    ITenantContextAccessor tenantAccessor) : DbContext(options)
{
    public DbSet<Organisation> Organisations => Set<Organisation>();

    public DbSet<User> Users => Set<User>();

    public DbSet<Candidate> Candidates => Set<Candidate>();

    public DbSet<Interview> Interviews => Set<Interview>();

    public DbSet<OutboxMessage> OutboxMessages => Set<OutboxMessage>();

    // Read by the query filters each time a query runs, not when the model is built.
    private Guid CurrentOrgId => tenantAccessor.Current?.OrgId ?? Guid.Empty;

    public override int SaveChanges(bool acceptAllChangesOnSuccess)
    {
        EnforceTenantBoundary();
        return base.SaveChanges(acceptAllChangesOnSuccess);
    }

    public override Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default)
    {
        EnforceTenantBoundary();
        return base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
    }

    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
    {
        configurationBuilder.Properties<DateTime>().HaveConversion<UtcDateTimeConverter>();
        configurationBuilder.Properties<DateTime?>().HaveConversion<UtcDateTimeConverter>();
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Organisation>(org =>
        {
            org.HasKey(o => o.Id);
            org.Property(o => o.Id).ValueGeneratedNever();
            org.Property(o => o.Name).HasMaxLength(200).IsRequired();
        });

        modelBuilder.Entity<User>(user =>
        {
            ConfigureTenantOwned(user);
            user.HasKey(u => u.Id);
            user.Property(u => u.Id).ValueGeneratedNever();
            user.HasAlternateKey(u => new { u.OrgId, u.Id });
            user.Property(u => u.Name).HasMaxLength(200).IsRequired();
            user.Property(u => u.Role).HasConversion<string>().HasMaxLength(32);
            user.Property(u => u.Email).HasMaxLength(320).IsRequired();
            user.Property(u => u.Phone).HasMaxLength(32);
            user.HasIndex(u => new { u.OrgId, u.Role });
        });

        modelBuilder.Entity<Candidate>(candidate =>
        {
            ConfigureTenantOwned(candidate);
            candidate.HasKey(c => c.Id);
            candidate.Property(c => c.Id).ValueGeneratedNever();
            candidate.HasAlternateKey(c => new { c.OrgId, c.Id });
            candidate.Property(c => c.Name).HasMaxLength(200).IsRequired();
            candidate.Property(c => c.Email).HasMaxLength(320);
            candidate.Property(c => c.Phone).HasMaxLength(32);
        });

        modelBuilder.Entity<Interview>(interview =>
        {
            ConfigureTenantOwned(interview);
            interview.HasKey(i => i.Id);
            interview.Property(i => i.Id).ValueGeneratedNever();

            // Composite (OrgId, Id) keys: a reference can only point inside the same organisation.
            interview.HasOne<Candidate>().WithMany()
                .HasForeignKey(i => new { i.OrgId, i.CandidateId })
                .HasPrincipalKey(c => new { c.OrgId, c.Id })
                .OnDelete(DeleteBehavior.Restrict);
            interview.HasOne<User>().WithMany()
                .HasForeignKey(i => new { i.OrgId, i.InterviewerId })
                .HasPrincipalKey(u => new { u.OrgId, u.Id })
                .OnDelete(DeleteBehavior.Restrict);
            interview.HasOne<User>().WithMany()
                .HasForeignKey(i => new { i.OrgId, i.CreatedByUserId })
                .HasPrincipalKey(u => new { u.OrgId, u.Id })
                .OnDelete(DeleteBehavior.Restrict);

            interview.HasIndex(i => new { i.OrgId, i.CandidateId, i.ScheduledAtUtc });

            // An interviewer cannot be booked twice for the same start time.
            interview.HasIndex(i => new { i.OrgId, i.InterviewerId, i.ScheduledAtUtc }).IsUnique();
        });

        modelBuilder.Entity<OutboxMessage>(outbox =>
        {
            ConfigureTenantOwned(outbox);
            outbox.HasKey(m => m.Id);
            outbox.Property(m => m.Id).ValueGeneratedNever();
            outbox.Property(m => m.Type).HasMaxLength(100).IsRequired();
            outbox.Property(m => m.PayloadJson).IsRequired();
            outbox.Property(m => m.LastError).HasMaxLength(2000);
            outbox.HasIndex(m => new { m.ProcessedAtUtc, m.NextAttemptAtUtc });
            outbox.HasIndex(m => m.LockToken);
        });
    }

    private void ConfigureTenantOwned<TEntity>(EntityTypeBuilder<TEntity> entity)
        where TEntity : class, ITenantOwned
    {
        entity.HasOne<Organisation>().WithMany().HasForeignKey(e => e.OrgId).OnDelete(DeleteBehavior.Restrict);
        entity.HasQueryFilter(e => e.OrgId == CurrentOrgId);
    }

    private void EnforceTenantBoundary()
    {
        var tenant = tenantAccessor.Current;

        foreach (var entry in ChangeTracker.Entries<ITenantOwned>())
        {
            if (entry.State is EntityState.Unchanged or EntityState.Detached)
            {
                continue;
            }

            var entityName = entry.Metadata.ClrType.Name;

            if (tenant is null)
            {
                throw new TenantBoundaryViolationException(
                    $"Cannot save {entityName} without a tenant context.");
            }

            if (entry.Entity.OrgId != tenant.OrgId)
            {
                throw new TenantBoundaryViolationException(
                    $"Cannot save {entityName} belonging to another organisation.");
            }

            if (entry.State == EntityState.Modified && entry.Property(nameof(ITenantOwned.OrgId)).IsModified)
            {
                throw new TenantBoundaryViolationException(
                    $"Cannot move {entityName} to another organisation.");
            }
        }
    }
}
