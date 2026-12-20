using Claims.Application.Interfaces;
using Claims.Infrastructure.Messaging;
using Claims.Infrastructure.Outbox;
using Claims.Infrastructure.Persistence;
using Claims.Infrastructure.Persistence.Repositories;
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

        // All scoped: they share the request's DbContext, so one SaveChanges commits everything.
        services.AddScoped<IClaimRepository, ClaimRepository>();
        services.AddScoped<IUserRepository, UserRepository>();
        services.AddScoped<IOutbox, EfOutbox>();
        services.AddScoped<IUnitOfWork, UnitOfWork>();

        services.Configure<KafkaOptions>(configuration.GetSection(KafkaOptions.SectionName));

        // Outbox publisher + notification consumer (BackgroundServices) are registered here in a later step.
        return services;
    }
}
