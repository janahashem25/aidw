using Aidw.Domain.Patches;
using Aidw.Infrastructure.Ai;
using Aidw.Infrastructure.Jobs;
using Microsoft.Extensions.AI;
using Aidw.Domain.Policy;
using Aidw.Domain.Projects;
using Aidw.Infrastructure.Persistence;
using Aidw.Infrastructure.Workflow;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Aidw.Infrastructure;

public static class DependencyInjection
{
    /// <summary>Registers the database, project scope and workflow services. Used by both the Api and the Worker.</summary>
    public static IServiceCollection AddAidwInfrastructure(this IServiceCollection services, IConfiguration config)
    {
        var connectionString = config.GetConnectionString("Aidw")
            ?? throw new InvalidOperationException("Connection string 'ConnectionStrings:Aidw' is missing.");

        // Two runtime pools, both connecting as the runtime role (aidw_app):
        //  - the app pool is used only by EF Core, whose interceptor sets and clears the project on every connection;
        //  - the platform pool is used by raw platform code (scan functions, AI slots, events), which never sets a project.
        // Different Application Names give different pools, so a connection never moves between EF and raw code.
        // Every pool has a cap. Npgsql's default is 100 per pool, which alone equals PostgreSQL's default max_connections.
        // When a pool is full, callers wait for a free connection instead of the server refusing them.
        var appPoolSize = config.GetValue("Database:AppPoolSize", 20);
        var platformPoolSize = config.GetValue("Database:PlatformPoolSize", 10);
        services.AddSingleton(_ => PlatformDataSources.Build(connectionString, PlatformDataSources.AppName, appPoolSize));
        services.AddKeyedSingleton<NpgsqlDataSource>(PlatformDataSources.PlatformKey,
            (_, _) => PlatformDataSources.Build(connectionString, PlatformDataSources.PlatformName, platformPoolSize));
        services.AddSingleton(TimeProvider.System);

        // One project scope per request and per job: concurrent work never shares a project.
        services.AddScoped<IProjectScope, ProjectScope>();
        services.AddScoped<ProjectRlsInterceptor>();
        services.AddDbContext<AidwDbContext>((sp, options) =>
        {
            options.UseNpgsql(sp.GetRequiredService<NpgsqlDataSource>(), npgsql =>
                npgsql.MigrationsHistoryTable("__ef_migrations", AidwDbContext.Schema));
            options.AddInterceptors(sp.GetRequiredService<ProjectRlsInterceptor>());
        });

        services.AddSingleton<IPolicyEngine, PolicyEngine>();
        services.AddSingleton<PatchValidator>();
        services.AddSingleton<PlatformQueries>();
        services.AddScoped<AuditWriter>();
        services.AddScoped<TransitionService>();
        services.AddScoped<LeaseService>();
        services.AddScoped<StepResultStore>();
        services.AddScoped<ArtifactService>();
        services.AddSingleton<IEventPublisher, PgNotifyEventPublisher>();
        return services;
    }

    /// <summary>Registers the workflow engine: scheduler, jobs, step handlers and the model gateway.</summary>
    public static IServiceCollection AddAidwWorkflow(this IServiceCollection services, IConfiguration config)
    {
        services.Configure<AiOptions>(config.GetSection(AiOptions.Section));
        services.Configure<CapacityOptions>(config.GetSection(CapacityOptions.Section));

        services.AddScoped<IWorkflowScheduler, HangfireWorkflowScheduler>();
        services.AddSingleton<AiConcurrencyLimiter>();
        services.AddScoped<IModelGateway, ModelGateway>();

        // Ai:Provider = Ollama makes the Planner and the Coder use a model on this machine. Everything else is still simulated;
        // Phase 3 registers the Anthropic and OpenAI clients.
        var ollama = string.Equals(config["Ai:Provider"], "Ollama", StringComparison.OrdinalIgnoreCase);
        if (ollama)
        {
            var url = new Uri(config["Ai:Ollama:Url"] ?? "http://127.0.0.1:11434");
            // Project code is sent to this address, so it must be this machine.
            if (!url.IsLoopback) throw new InvalidOperationException("Ai:Ollama:Url must be a local (loopback) address.");
            var model = config["Ai:Ollama:Model"] ?? "qwen2.5-coder:3b";
            services.AddSingleton<IChatClient>(_ => new OllamaChatClient(url, model));
            services.AddScoped<IStepHandler, PlanningHandler>();
            services.AddScoped<IStepHandler, CodingHandler>();
        }
        else
        {
            services.AddSingleton<IChatClient, SimulatedChatClient>();
            services.AddScoped<IStepHandler, SimulatedPlanningHandler>();
            services.AddScoped<IStepHandler, SimulatedCodingHandler>();
        }
        services.AddScoped<IStepHandler, SimulatedBaselineHandler>();
        services.AddScoped<IStepHandler, SimulatedTestingHandler>();
        services.AddScoped<IStepHandler, SimulatedReviewHandler>();
        services.AddScoped<IStepHandler, SimulatedPublishingHandler>();

        services.AddScoped<StepJob>();
        services.AddScoped<AdmissionJob>();
        services.AddScoped<RecoveryJob>();
        return services;
    }
}

public static class PlatformDataSources
{
    public const string PlatformKey = "platform";
    public const string AppName = "aidw-app";
    public const string PlatformName = "aidw-platform";

    public static NpgsqlDataSource Build(string connectionString, string applicationName, int? maxPoolSize = null) =>
        new NpgsqlDataSourceBuilder(Named(connectionString, applicationName, maxPoolSize)).Build();

    /// <summary>The connection string Hangfire uses: its own capped pool.</summary>
    public static string ForJobs(string connectionString, IConfiguration config) =>
        Named(connectionString, "aidw-jobs", config.GetValue("Database:JobPoolSize", 5));

    private static string Named(string connectionString, string applicationName, int? maxPoolSize)
    {
        var csb = new NpgsqlConnectionStringBuilder(connectionString) { ApplicationName = applicationName };
        if (maxPoolSize is { } max) csb.MaxPoolSize = max;
        return csb.ConnectionString;
    }
}

/// <summary>Lets `dotnet ef` build the model without starting the Api.</summary>
public sealed class DesignTimeDbContextFactory : IDesignTimeDbContextFactory<AidwDbContext>
{
    public AidwDbContext CreateDbContext(string[] args)
    {
        // Design-time tools create migrations; they use the owner connection (never the runtime role).
        var cs = Environment.GetEnvironmentVariable("ConnectionStrings__AidwOwner")
            ?? "Host=localhost;Port=5432;Database=aidw_sec;Username=aidw_owner";
        var options = new DbContextOptionsBuilder<AidwDbContext>()
            .UseNpgsql(cs, npgsql => npgsql.MigrationsHistoryTable("__ef_migrations", AidwDbContext.Schema))
            .Options;
        return new AidwDbContext(options, new ProjectScope());
    }
}
