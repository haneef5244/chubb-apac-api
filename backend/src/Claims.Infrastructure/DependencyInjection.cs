using Claims.Infrastructure.Messaging;
using Claims.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Claims.Infrastructure;

public static class DependencyInjection
{
    public static IServiceCollection AddInfrastructure(this IServiceCollection services, IConfiguration configuration)
    {
        var connectionString = configuration.GetConnectionString("Claims")
            ?? throw new InvalidOperationException("Connection string 'Claims' is not configured.");

        services.AddDbContext<ClaimsDbContext>(options => options
            .UseNpgsql(connectionString)
            .UseSnakeCaseNamingConvention()); // ClaimNumber → claim_number

        services.Configure<KafkaOptions>(configuration.GetSection(KafkaOptions.SectionName));

        // Outbox publisher + notification consumer (BackgroundServices) are registered here in a later step.
        return services;
    }
}
