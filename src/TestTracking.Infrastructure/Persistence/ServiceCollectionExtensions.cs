using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace TestTracking.Infrastructure.Persistence;

public static class ServiceCollectionExtensions
{
    public static IServiceCollection AddTrackingSqlServer(this IServiceCollection services, string connectionString)
    {
        ArgumentNullException.ThrowIfNull(services);
        if (string.IsNullOrWhiteSpace(connectionString)) throw new ArgumentException("A connection string is required.", nameof(connectionString));
        services.AddDbContextFactory<TrackingDbContext>((_, options) => options.UseSqlServer(connectionString));
        return services;
    }
}
