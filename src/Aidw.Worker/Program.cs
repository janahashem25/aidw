using Aidw.Infrastructure;
using Aidw.Infrastructure.Jobs;
using Aidw.Infrastructure.Persistence;
using Hangfire;
using Hangfire.PostgreSql;

var builder = Host.CreateApplicationBuilder(args);
var connectionString = builder.Configuration.GetConnectionString("Aidw")
    ?? throw new InvalidOperationException("Connection string 'ConnectionStrings:Aidw' (the aidw_app role) is missing.");

builder.Services.AddAidwInfrastructure(builder.Configuration);
builder.Services.AddAidwWorkflow(builder.Configuration);

// Same storage and serializer settings as the Api, which enqueues the jobs.
builder.Services.AddHangfire(c => c
    .UseSimpleAssemblyNameTypeSerializer()
    .UseRecommendedSerializerSettings()
    .UsePostgreSqlStorage(o => o.UseNpgsqlConnection(PlatformDataSources.ForJobs(connectionString, builder.Configuration)), new PostgreSqlStorageOptions { SchemaName = "hangfire", QueuePollInterval = TimeSpan.FromSeconds(1) }));

builder.Services.AddHangfireServer(o =>
{
    o.ServerName = WorkerIdentity.Id;
    o.WorkerCount = builder.Configuration.GetValue("Worker:WorkerCount", 10);
    o.Queues = ["steps", "default"];
});
builder.Services.AddHostedService<RecurringJobsRegistration>();

var host = builder.Build();

// Read-only security checks as the runtime role. Refuses to start when one fails (Security:StartupCheck = Enforce).
await DatabaseInitializer.VerifyAsync(host.Services, builder.Configuration);

host.Run();

/// <summary>Registers the platform jobs that run every minute: recovery (expired leases, expired approvals) and admission.</summary>
internal sealed class RecurringJobsRegistration(IRecurringJobManager recurring) : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken)
    {
        recurring.AddOrUpdate<RecoveryJob>("recovery", j => j.RunAsync(CancellationToken.None), Cron.Minutely(), new RecurringJobOptions());
        recurring.AddOrUpdate<AdmissionJob>("admission", j => j.RunAsync(CancellationToken.None), Cron.Minutely(), new RecurringJobOptions());
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
