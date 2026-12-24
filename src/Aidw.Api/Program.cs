using System.Text.Json.Serialization;
using Aidw.Api.Auth;
using Aidw.Api.Endpoints;
using Aidw.Api.Realtime;
using Aidw.Infrastructure;
using Aidw.Infrastructure.Persistence;
using Hangfire;
using Hangfire.PostgreSql;

var builder = WebApplication.CreateBuilder(args);

// ---- Migration mode: `dotnet run --project src/Aidw.Api -- --migrate` ----
// Connects as the owner role (ConnectionStrings:AidwOwner), applies EF migrations and the security scripts, then exits.
// The owner connection string is read only here; a normal start never loads or uses it.
if (args.Contains("--migrate"))
{
    using var loggerFactory = LoggerFactory.Create(b => b.AddSimpleConsole(o => o.SingleLine = true));
    var migrateLog = loggerFactory.CreateLogger("Migrate");
    var ownerConnection = builder.Configuration.GetConnectionString("AidwOwner")
        ?? throw new InvalidOperationException("Migration mode needs ConnectionStrings:AidwOwner (the aidw_owner role). Set it in user secrets.");
    await DatabaseInitializer.MigrateAsync(ownerConnection, migrateLog);
    migrateLog.LogInformation("Migration mode finished.");
    return;
}

var connectionString = builder.Configuration.GetConnectionString("Aidw")
    ?? throw new InvalidOperationException("Connection string 'ConnectionStrings:Aidw' (the aidw_app role) is missing.");

builder.Services.AddAidwInfrastructure(builder.Configuration);
builder.Services.AddAidwWorkflow(builder.Configuration);

// The Api only enqueues jobs; the Worker process runs them.
builder.Services.AddHangfire(c => c
    .UseSimpleAssemblyNameTypeSerializer()
    .UseRecommendedSerializerSettings()
    .UsePostgreSqlStorage(o => o.UseNpgsqlConnection(PlatformDataSources.ForJobs(connectionString, builder.Configuration)), new PostgreSqlStorageOptions { SchemaName = "hangfire", QueuePollInterval = TimeSpan.FromSeconds(1) }));

builder.Services.AddAidwAuth(builder.Configuration);
builder.Services.AddSignalR();
builder.Services.AddSingleton<ProjectGroupTracker>();
builder.Services.AddOpenApi();
builder.Services.AddProblemDetails();
builder.Services.AddHostedService<EventRelay>();
builder.Services.ConfigureHttpJsonOptions(o => o.SerializerOptions.Converters.Add(new JsonStringEnumConverter()));

var app = builder.Build();

// Read-only security checks as the runtime role. Refuses to start when one fails (Security:StartupCheck = Enforce).
await DatabaseInitializer.VerifyAsync(app.Services, builder.Configuration);
if (AuthSetup.DevLoginEnabledByEnvironment && app.Environment.IsDevelopment())
    app.Logger.LogWarning("Dev login is enabled ({Variable}=1). Never set this on a shared or test server.", AuthSetup.DevLoginVariable);

app.UseExceptionHandler();
app.UseStatusCodePages();
app.UseAuthentication();
app.UseAuthorization();

app.MapOpenApi();
app.MapGet("/health", () => Results.Ok(new { status = "ok" }));
app.MapAuthEndpoints();
app.MapPlatformEndpoints();

var project = app.MapProjectGroup();
project.MapProjectEndpoints();
project.MapTaskEndpoints();
project.MapSearchEndpoints();

app.MapHub<TaskHub>("/hubs/tasks");

app.Run();

public partial class Program;
