using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Options;

namespace InterviewScheduler.Persistence;

public static class DatabaseServiceCollectionExtensions
{
    public static IServiceCollection AddSchedulerDatabase(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<DatabaseOptions>()
            .Bind(configuration.GetSection(DatabaseOptions.SectionName))
            .ValidateDataAnnotations()
            .ValidateOnStart();

        services.AddDbContext<SchedulerDbContext>((sp, db) =>
        {
            var options = sp.GetRequiredService<IOptions<DatabaseOptions>>().Value;
            _ = options.Provider switch
            {
                DatabaseProvider.SqlServer => db.UseSqlServer(options.ConnectionString, sql => sql.EnableRetryOnFailure()),
                DatabaseProvider.Sqlite => db.UseSqlite(options.ConnectionString),
                _ => throw new InvalidOperationException($"Unsupported database provider '{options.Provider}'."),
            };

            // Any EF Core interceptors registered in DI (none by default; the tests use one).
            db.AddInterceptors(sp.GetServices<IInterceptor>());
        });

        return services;
    }

    public static async Task InitialiseDatabaseAsync(this WebApplication app)
    {
        var options = app.Services.GetRequiredService<IOptions<DatabaseOptions>>().Value;
        if (!options.InitialiseOnStartup && !options.SeedDemoData)
        {
            return;
        }

        if (options.SeedDemoData && !app.Environment.IsDevelopment())
        {
            throw new InvalidOperationException("Demo data can only be seeded in the Development environment.");
        }

        await using var scope = app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SchedulerDbContext>();

        if (options.InitialiseOnStartup)
        {
            // Migrations are written for SQL Server; the SQLite development database is created from the model.
            if (db.Database.IsSqlite())
            {
                await db.Database.EnsureCreatedAsync();
            }
            else
            {
                await db.Database.MigrateAsync();
            }
        }

        if (options.SeedDemoData)
        {
            await DemoData.SeedAsync(scope.ServiceProvider);
        }
    }
}
