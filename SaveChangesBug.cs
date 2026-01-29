using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using Testcontainers.MsSql;

namespace RecordBug;

// Define some test classes
public class Product
{
    public int Id { get; set; }
    public required string Name { get; set; }
    public ProductMetadata? Metadata { get; set; }
}

public record ProductMetadata
{
    public Weight? Weight { get; init; }
    public string? Color { get; init; }
    public Manufacturer? Manufacturer { get; init; }
}

public record Weight
{
    public int Value { get; init; }
    public string Unit { get; init; }
}

public record Manufacturer
{
    public string Name { get; init; }
    public string Country { get; init; }
}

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
            entity.OwnsOne(e => e.Metadata, metadata =>
            {
                metadata.ToJson();
                metadata.OwnsOne(e => e.Weight);
                metadata.OwnsOne(e => e.Manufacturer);
            });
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

public class SaveChangesBug : IAsyncLifetime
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
    public async Task CorruptedAfterSaveChanges()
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
        var product = new Product { Name = "Test Product", Metadata = new ProductMetadata()
        {
            Weight = new Weight()
            {
                Value = 5
            }
        }};
        context.Products.Add(product);
        await context.SaveChangesAsync();
        
        product.Metadata = product.Metadata with { Color = product.Metadata.Color };
        
        Assert.Equal(5, product.Metadata.Weight.Value);
        await context.SaveChangesAsync();
        Assert.Equal(5, product.Metadata.Weight.Value);
        
        var retrievedProduct = await context.Products.FirstOrDefaultAsync(p => p.Name == "Test Product");
    }
    
    [Fact]
    public async Task RetrieveObjectWorks()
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
        var product = new Product { Name = "Test Product", Metadata = new ProductMetadata()
        {
            Weight = new Weight()
            {
                Value = 5
            }
        }};
        context.Products.Add(product);
        await context.SaveChangesAsync();
        
        product.Metadata = product.Metadata with { Color = product.Metadata.Color };
        
        Assert.Equal(5, product.Metadata.Weight.Value);
        await context.SaveChangesAsync();
        
        var retrievedProduct = await context.Products.FirstOrDefaultAsync(p => p.Name == "Test Product");

        Assert.Equal(5, retrievedProduct.Metadata.Weight.Value);
    }
}