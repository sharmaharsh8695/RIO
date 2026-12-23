using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Rio.Experience;
using Rio.Persistence;

namespace Rio.Runtime;

/// <summary>
/// Runtime composition root for automatic terminal-task experience recording. Registration is
/// explicit and safe by default: the feature remains disabled unless <c>Experience:Enabled</c> is
/// true, and the configured scope is ensured only during enabled runtime initialization.
/// </summary>
public static class ExperienceServiceCollectionExtensions
{
    public static ExperienceRuntimeOptions AddRioExperience(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        var options = new ExperienceRuntimeOptions
        {
            Enabled = configuration.GetValue<bool>("Experience:Enabled"),
            ScopeId = configuration["Experience:ScopeId"] ?? string.Empty
        };
        options.Validate();
        services.AddSingleton(options);
        services.AddSingleton<IExperienceStore, SqliteExperienceStore>();
        services.AddSingleton<IExperienceLifecycleJournal, SqliteExperienceLifecycleJournal>();
        services.AddSingleton<ExperienceRuntimeCoordinator>();
        return options;
    }
}
