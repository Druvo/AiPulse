using AiPulse.Services.Productivity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace AiPulse.Services.Data;

// Used only by `dotnet ef migrations add ...`. Without these the EF tools would start the whole web app (Program.cs does real
// startup work against App_Data) just to obtain a context. The connection string is never opened when scaffolding migrations.

internal sealed class AiPulseDesignTimeFactory : IDesignTimeDbContextFactory<AiPulseDbContext>
{
    public AiPulseDbContext CreateDbContext(string[] args)
        => new(new DbContextOptionsBuilder<AiPulseDbContext>().UseSqlite("Data Source=design-time-never-created.db").Options);
}

internal sealed class ProductivityDesignTimeFactory : IDesignTimeDbContextFactory<ProductivityDbContext>
{
    public ProductivityDbContext CreateDbContext(string[] args)
        => new(new DbContextOptionsBuilder<ProductivityDbContext>().UseSqlite("Data Source=design-time-never-created.db").Options);
}
