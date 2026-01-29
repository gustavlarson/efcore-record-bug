using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using Testcontainers.MsSql;

namespace RecordBug;

public class TestDbContext : DbContext
{
    public TestDbContext(DbContextOptions<TestDbContext> options) : base(options)
    {
    }

    public DbSet<Product> Products => Set<Product>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Product>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Name).IsRequired().HasMaxLength(200);
            entity.Property(e => e.Price).HasPrecision(18, 2);
        });
    }
}

public class TestDbContextFactory : IDesignTimeDbContextFactory<TestDbContext>
{
    public TestDbContext CreateDbContext(string[] args)
    {
        var optionsBuilder = new DbContextOptionsBuilder<TestDbContext>();
        // Use a temporary connection string for design-time migrations
        optionsBuilder.UseSqlServer("Server=(localdb)\\mssqllocaldb;Database=DesignTimeDb;Trusted_Connection=True;");
        return new TestDbContext(optionsBuilder.Options);
    }
}

public class Product
{
    public int Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public decimal Price { get; set; }
}

public class UnitTest1 : IAsyncLifetime
{
    private readonly MsSqlContainer _msSqlContainer = new MsSqlBuilder()
        .WithImage("mcr.microsoft.com/mssql/server:2022-latest")
        .Build();

    public async ValueTask InitializeAsync()
    {
        await _msSqlContainer.StartAsync();
    }

    public async ValueTask DisposeAsync()
    {
        await _msSqlContainer.DisposeAsync();
    }

    [Fact]
    public async Task TestDatabaseInitializationWithMigrations()
    {
        // Arrange
        var options = new DbContextOptionsBuilder<TestDbContext>()
            .UseSqlServer(_msSqlContainer.GetConnectionString())
            .Options;

        await using var context = new TestDbContext(options);

        // Act - Apply migrations to initialize database
        await context.Database.MigrateAsync();

        // Assert - Verify database and table were created
        var canConnect = await context.Database.CanConnectAsync();
        Assert.True(canConnect);

        // Verify we can insert and retrieve data
        var product = new Product { Name = "Test Product", Price = 99.99m };
        context.Products.Add(product);
        await context.SaveChangesAsync();

        var retrievedProduct = await context.Products.FirstOrDefaultAsync(p => p.Name == "Test Product");
        Assert.NotNull(retrievedProduct);
        Assert.Equal("Test Product", retrievedProduct.Name);
        Assert.Equal(99.99m, retrievedProduct.Price);
    }
}