using Microsoft.EntityFrameworkCore;
using Portaria.Portal.Domain;

namespace Portaria.Portal.Data;

public class PortalDbContext(DbContextOptions<PortalDbContext> options) : DbContext(options)
{
    public DbSet<Office> Offices => Set<Office>();
    public DbSet<Person> People => Set<Person>();
    public DbSet<PersonPhoto> PersonPhotos => Set<PersonPhoto>();
    public DbSet<Turnstile> Turnstiles => Set<Turnstile>();
    public DbSet<AccessEvent> AccessEvents => Set<AccessEvent>();
    public DbSet<AppUser> Users => Set<AppUser>();
    public DbSet<Message> Messages => Set<Message>();
    public DbSet<ReadMarker> ReadMarkers => Set<ReadMarker>();
    public DbSet<AccessRequest> AccessRequests => Set<AccessRequest>();
    public DbSet<OutboxCommand> Outbox => Set<OutboxCommand>();
    public DbSet<ProcessedReport> ProcessedReports => Set<ProcessedReport>();
    public DbSet<PushSubscription> PushSubscriptions => Set<PushSubscription>();
    public DbSet<SystemSetting> Settings => Set<SystemSetting>();

    protected override void OnModelCreating(ModelBuilder b)
    {
        b.Entity<Office>(e =>
        {
            e.Property(x => x.Name).HasMaxLength(120).IsRequired();
            e.Property(x => x.Floor).HasMaxLength(40);
            e.Property(x => x.Room).HasMaxLength(40);
            e.Property(x => x.Rule).HasConversion<string>().HasMaxLength(20);
        });

        b.Entity<Person>(e =>
        {
            e.HasIndex(x => x.Cpf).IsUnique();
            e.HasIndex(x => x.Name);
            e.Property(x => x.Cpf).HasMaxLength(11).IsFixedLength().IsRequired();
            e.Property(x => x.Name).HasMaxLength(120).IsRequired();
            e.Property(x => x.Phone).HasMaxLength(40);
            e.Property(x => x.CreatedByName).HasMaxLength(120);
            e.HasOne(x => x.PhotoData).WithOne().HasForeignKey<PersonPhoto>(x => x.PersonId).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<PersonPhoto>(e =>
        {
            e.HasKey(x => x.PersonId);
            e.Property(x => x.ContentType).HasMaxLength(40);
        });

        b.Entity<Turnstile>(e =>
        {
            e.Property(x => x.Id).ValueGeneratedNever();
            e.Property(x => x.Name).HasMaxLength(120).IsRequired();
            e.Property(x => x.Direction).HasConversion<string>().HasMaxLength(10);
        });

        b.Entity<AccessEvent>(e =>
        {
            e.HasIndex(x => new { x.PersonId, x.OccurredAtUtc });
            e.HasIndex(x => x.AccessRequestId);
            e.Property(x => x.Direction).HasConversion<string>().HasMaxLength(10);
            e.Property(x => x.TurnstileName).HasMaxLength(120);
        });

        b.Entity<AppUser>(e =>
        {
            e.HasIndex(x => x.Username).IsUnique();
            e.Property(x => x.Username).HasMaxLength(60).IsRequired();
            e.Property(x => x.DisplayName).HasMaxLength(120).IsRequired();
            e.Property(x => x.Role).HasConversion<string>().HasMaxLength(20);
            e.HasOne(x => x.Office).WithMany().HasForeignKey(x => x.OfficeId).OnDelete(DeleteBehavior.Restrict);
        });

        b.Entity<Message>(e =>
        {
            e.HasIndex(x => new { x.OfficeId, x.Id });
            e.Property(x => x.Body).HasMaxLength(4000);
            e.Property(x => x.Kind).HasConversion<string>().HasMaxLength(20);
            e.HasOne(x => x.Sender).WithMany().HasForeignKey(x => x.SenderUserId).OnDelete(DeleteBehavior.SetNull);
        });

        b.Entity<ReadMarker>().HasKey(x => new { x.UserId, x.OfficeId });

        b.Entity<AccessRequest>(e =>
        {
            e.HasIndex(x => new { x.OfficeId, x.CreatedAtUtc });
            e.HasIndex(x => x.SelfieToken).IsUnique();
            e.HasIndex(x => new { x.Status, x.ValidUntilUtc });
            e.Property(x => x.VisitorName).HasMaxLength(120).IsRequired();
            e.Property(x => x.Document).HasMaxLength(40);
            e.Property(x => x.Phone).HasMaxLength(40);
            e.Property(x => x.Notes).HasMaxLength(500);
            e.Property(x => x.DecisionNote).HasMaxLength(500);
            e.Property(x => x.AccessMessage).HasMaxLength(500);
            e.Property(x => x.ExitReleasedByName).HasMaxLength(120);
            e.Property(x => x.Rule).HasConversion<string>().HasMaxLength(20);
            e.HasIndex(x => x.PersonId);
            e.HasOne(x => x.Person).WithMany().HasForeignKey(x => x.PersonId).OnDelete(DeleteBehavior.SetNull);
            e.Property(x => x.SelfieToken).HasMaxLength(64);
            e.Property(x => x.Origin).HasConversion<string>().HasMaxLength(20);
            e.Property(x => x.Status).HasConversion<string>().HasMaxLength(20);
            e.Property(x => x.AccessStatus).HasConversion<string>().HasMaxLength(20);
            e.Property(x => x.Version).IsConcurrencyToken();
            e.HasOne(x => x.Office).WithMany().HasForeignKey(x => x.OfficeId).OnDelete(DeleteBehavior.Restrict);
        });

        b.Entity<OutboxCommand>(e =>
        {
            e.HasIndex(x => x.AckedAtUtc);
            e.Property(x => x.Type).HasConversion<string>().HasMaxLength(30);
        });

        b.Entity<PushSubscription>(e =>
        {
            e.HasIndex(x => x.Endpoint).IsUnique();
            e.HasIndex(x => x.UserId);
            e.Property(x => x.Endpoint).HasMaxLength(1000);
        });

        b.Entity<SystemSetting>().HasKey(x => x.Key);
    }
}
