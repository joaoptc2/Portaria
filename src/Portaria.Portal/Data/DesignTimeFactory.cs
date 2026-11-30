using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace Portaria.Portal.Data;

/// <summary>
/// Usado só pelo "dotnet ef migrations add": as migrações versionadas são do PostgreSQL (produção).
/// O SQLite de desenvolvimento cria o banco direto pelo modelo (EnsureCreated).
/// </summary>
public sealed class DesignTimeFactory : IDesignTimeDbContextFactory<PortalDbContext>
{
    public PortalDbContext CreateDbContext(string[] args) =>
        new(new DbContextOptionsBuilder<PortalDbContext>()
            .UseNpgsql("Host=localhost;Database=portaria;Username=portaria;Password=design-time")
            .Options);
}
