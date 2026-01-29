using System.Diagnostics.CodeAnalysis;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using Testcontainers.MsSql;

namespace RecordBug;

/*
 * BUG REPRODUCTION: EF Core In-Memory Corruption with Record 'with' Expression
 * 
 * This file demonstrates a bug in EF Core 10.0.2 where using C# record's 'with' expression
 * on an owned entity stored as JSON causes in-memory corruption after SaveChanges().
 * 
 * Scenario:
 * 1. Create a Product with nested owned entities (ProductMetadata -> Weight) stored as JSON
 * 2. Save to database (first SaveChanges)
 * 3. Use 'with' expression to create a modified copy of the Metadata record
 * 4. Call SaveChanges again
 * 
 * Expected: The in-memory object should remain intact with all nested properties accessible
 * Actual: The nested Weight object becomes null in memory (NullReferenceException)
 * 
 * Note: The data is persisted correctly in the database - this is purely an in-memory corruption issue.
 */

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

[SuppressMessage("Usage", "xUnit1051:Calls to methods which accept CancellationToken should use TestContext.Current.CancellationToken")]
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
        var options = new DbContextOptionsBuilder<TestDbContext>()
            .UseSqlServer(_msSqlContainer.GetConnectionString())
            .Options;

        await using var context = new TestDbContext(options);

        await context.Database.MigrateAsync();

        // Step 1: Create a product with nested metadata containing a Weight object
        var product = new Product { Name = "Test Product", Metadata = new()
        {
            Weight = new()
            {
                Value = 5
            }
        }};
        context.Products.Add(product);
        
        // Step 2: Save the product to database (first SaveChanges)
        Console.WriteLine("=== BEFORE First SaveChanges ===");
        Console.WriteLine($"Product.Metadata.Weight.Value: {product.Metadata.Weight.Value}");
        await context.SaveChangesAsync();
        Console.WriteLine("First SaveChanges completed successfully\n");
        
        // Step 3: Use 'with' expression to create a modified copy of the Metadata record
        // This creates a new ProductMetadata instance with the same Color value (null in this case)
        Console.WriteLine("=== Using 'with' expression on Metadata ===");
        Console.WriteLine($"BEFORE 'with': Product.Metadata.Weight.Value = {product.Metadata.Weight.Value}");
        product.Metadata = product.Metadata with { Color = product.Metadata.Color };
        Console.WriteLine($"AFTER 'with': Product.Metadata.Weight.Value = {product.Metadata.Weight.Value}");
        
        // Step 4: Verify the object is still intact before second SaveChanges
        Assert.Equal(5, product.Metadata.Weight.Value);
        
        // Step 5: Call SaveChanges again - this triggers the bug
        Console.WriteLine("=== Calling Second SaveChanges ===");
        await context.SaveChangesAsync();
        
        // Step 6: BUG OCCURS HERE - The nested Weight object is now null in memory
        Console.WriteLine("=== AFTER Second SaveChanges (BUG MANIFESTS) ===");
        Console.WriteLine($"Product.Metadata is null: {product.Metadata == null}");
        Console.WriteLine($"Product.Metadata.Weight is null: {product.Metadata.Weight == null}");
        
        // EXPECTED: This assertion should pass (Weight.Value should still be 5)
        // ACTUAL: Throws NullReferenceException because Weight is now null
        // NOTE: The data IS correctly persisted in the database - this is purely in-memory corruption
        Assert.Equal(5, product.Metadata.Weight.Value);
    }
    
    [Fact]
    public async Task RetrieveObjectWorks()
    {
        // This test demonstrates that the bug is purely an in-memory corruption issue
        // When we re-query the database, the data is correctly persisted and retrieved
        // This can serve as a workaround: re-query entities after using 'with' + SaveChanges
        
        var options = new DbContextOptionsBuilder<TestDbContext>()
            .UseSqlServer(_msSqlContainer.GetConnectionString())
            .Options;

        await using var context = new TestDbContext(options);

        await context.Database.MigrateAsync();

        // Step 1: Create and save product (same as first test)
        var product = new Product { Name = "Test Product", Metadata = new()
        {
            Weight = new Weight
            {
                Value = 5
            }
        }};
        context.Products.Add(product);
        
        await context.SaveChangesAsync();
        
        // Step 2: Use 'with' expression and save again (triggering the bug conditions)
        product.Metadata = product.Metadata with { Color = product.Metadata.Color };
        
        Assert.Equal(5, product.Metadata.Weight.Value);
        await context.SaveChangesAsync();
        
        // Step 3: WORKAROUND - Re-query the database to get a fresh instance
        Console.WriteLine("Re-querying the product from database...");
        var retrievedProduct = await context.Products.SingleAsync(p => p.Name == "Test Product");
        
        // Step 4: The retrieved object has all data intact because it was persisted correctly
        // This proves the bug is in-memory corruption, not a database persistence issue
        Console.WriteLine($"Retrieved Product.Metadata.Weight.Value: {retrievedProduct.Metadata?.Weight?.Value}");
        Assert.Equal(5, retrievedProduct.Metadata?.Weight?.Value);
        Console.WriteLine("SUCCESS: Re-queried object is intact, proving data was persisted correctly\n");
    }
}