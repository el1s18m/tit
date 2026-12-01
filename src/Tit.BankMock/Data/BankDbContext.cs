using Microsoft.EntityFrameworkCore;
using Tit.BankMock.Data.Entities;

namespace Tit.BankMock.Data;

public class BankDbContext(DbContextOptions<BankDbContext> options) : DbContext(options)
{
    public DbSet<ClientEntity> Clients => Set<ClientEntity>();
    public DbSet<AccountEntity> Accounts => Set<AccountEntity>();
    public DbSet<CounterpartyEntity> Counterparties => Set<CounterpartyEntity>();
    public DbSet<DocumentEntity> Documents => Set<DocumentEntity>();
    public DbSet<DocumentAttributeEntity> DocumentAttributes => Set<DocumentAttributeEntity>();
    public DbSet<IdempotencyEntity> IdempotencyKeys => Set<IdempotencyEntity>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<ClientEntity>(e =>
        {
            e.ToTable("Clients");
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).ValueGeneratedNever();
            e.HasMany(x => x.Accounts).WithOne().HasForeignKey(a => a.ClientId);
        });

        modelBuilder.Entity<AccountEntity>(e =>
        {
            e.ToTable("Accounts");
            e.HasKey(x => x.AccountNumber);
            e.Property(x => x.Amount).HasColumnType("TEXT");
        });

        modelBuilder.Entity<CounterpartyEntity>(e =>
        {
            e.ToTable("Counterparties");
            e.HasKey(x => new { x.ClientId, x.CounterpartyId });
        });

        modelBuilder.Entity<DocumentEntity>(e =>
        {
            e.ToTable("Documents");
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).ValueGeneratedNever();
            e.HasMany(x => x.Attributes).WithOne().HasForeignKey(a => a.DocumentId);
        });

        modelBuilder.Entity<DocumentAttributeEntity>(e =>
        {
            e.ToTable("DocumentAttributes");
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).ValueGeneratedOnAdd();
            e.HasIndex(x => new { x.DocumentId, x.EnumName }).IsUnique();
        });

        modelBuilder.Entity<IdempotencyEntity>(e =>
        {
            e.ToTable("IdempotencyKeys");
            e.HasKey(x => x.Key);
            e.Property(x => x.Key).ValueGeneratedNever();
        });
    }
}
