using Azure.Monitor.OpenTelemetry.Exporter;
using Jibo.Cloud.Api.Hosting;
using Jibo.Cloud.Api.Hosting.Config;
using Jibo.Cloud.Application.Abstractions;
using Jibo.Cloud.Application.Services;
using Jibo.Cloud.Infrastructure.DependencyInjection;
using Jibo.Cloud.Infrastructure.Telemetry;
using Microsoft.AspNetCore.HttpOverrides;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using Serilog;
using Serilog.Events;
using Serilog.Sinks.SystemConsole.Themes;
using System.Diagnostics;
using System.Text;

OpenJiboEnvLoader.Load();

var builder = WebApplication.CreateBuilder(args);
// Robot websockets never close on their own, so the default 30 s drain was pure downtime on every restart.
builder.Services.Configure<HostOptions>(options => options.ShutdownTimeout = TimeSpan.FromSeconds(5));

var adminConfigOverlayPath = ResolveAdminConfigOverlayPath(builder);
if (File.Exists(adminConfigOverlayPath))
    builder.Configuration.AddJsonFile(adminConfigOverlayPath, optional: true, reloadOnChange: false);

builder.Services.Configure<ForwardedHeadersOptions>(options =>
    TrustedProxyConfiguration.Configure(options, builder.Configuration));

ConfigureOperationalMetrics(builder);

if (ShouldResetDiagnosticsOnStartup(builder.Configuration))
    ResetDiagnosticsDirectories(builder.Configuration);

builder.Host.UseSerilog((context, _, loggerConfiguration) =>
{
    var minimumLevel = ParseLogEventLevel(context.Configuration["OpenJibo:Logging:MinimumLevel"]);
    var logDirectory = ResolveConfiguredPath(context.Configuration,
        "OpenJibo:Logging:DirectoryPath",
        "captures/logs");
    var logFileName = context.Configuration["OpenJibo:Logging:FileName"] ?? "openjibo-.log";
    Directory.CreateDirectory(logDirectory);

    loggerConfiguration
        .MinimumLevel.Is(minimumLevel)
        .MinimumLevel.Override("Microsoft.AspNetCore.Hosting.Diagnostics", LogEventLevel.Warning)
        .Enrich.FromLogContext()
        .Enrich.WithProperty("Application", "OpenJibo.Cloud.Api")
        .Filter.ByExcluding(e =>
            PortalLogPollingDiagnosticsState.DisableServerLogsEndpointLogging &&
            e.RenderMessage().Contains("/api/portal/server/logs"))
        .WriteTo.Console(
            theme: AnsiConsoleTheme.Code,
            outputTemplate: "[{Timestamp:HH:mm:ss} {Level:u3}] {SourceContext} {Message:lj}{NewLine}{Exception}")
        .WriteTo.File(
            Path.Combine(logDirectory, logFileName),
            rollingInterval: RollingInterval.Day,
            // hard cap 20 x 30 MB = 600 MB whatever the traffic; history drops below 14 days under heavy load
            retainedFileCountLimit: 20,
            fileSizeLimitBytes: 30 * 1024 * 1024,
            rollOnFileSizeLimit: true,
            shared: true,
            restrictedToMinimumLevel: minimumLevel,
            outputTemplate:
            "{Timestamp:yyyy-MM-dd HH:mm:ss.fff zzz} [{Level:u3}] {SourceContext} {Message:lj}{NewLine}{Exception}");
});

builder.Services.AddOpenJiboCloud(builder.Configuration);
builder.Services.AddSingleton<IConversationHistory>(provider =>
{
    var configuration = provider.GetRequiredService<IConfiguration>();
    var path = configuration["OpenJibo:History:PersistencePath"]
        ?? Path.ChangeExtension(configuration["OpenJibo:State:PersistencePath"] ?? "App_Data/cloud-state.json", ".history.sqlite");
    var legacy = configuration["OpenJibo:History:LegacySnapshotPath"]
        ?? Environment.GetEnvironmentVariable("ETCO_history_dataFile")
        ?? "conversation/packages/history/data/store.json";
    return new Jibo.Cloud.Infrastructure.Persistence.SqliteConversationHistory(path,
        configuration.GetValue<bool?>("OpenJibo:History:RecordSpeech")
            ?? string.Equals(Environment.GetEnvironmentVariable("ETCO_hub_recordSpeechHistory"), "true", StringComparison.OrdinalIgnoreCase), legacy);
});
builder.Services.AddSingleton<AdminConfigOverlayStore>();
builder.Services.AddSingleton<HomeAssistantWebSocketHandler>();
builder.Services.AddSingleton<SingleRobotHttpHubAccessGuard>();
builder.Services.AddSingleton<WebSocketTransportPolicy>();
builder.Services.AddSingleton<WebSocketRequestCoordinator>();
builder.Services.AddFreeAgent(builder.Configuration);
builder.Services.AddSingleton<BeefyErWebSocketHandler>();
builder.Services.AddHttpClient(JoapUpdateProxy.ClientName, client =>
{
    client.BaseAddress = new Uri(JoapUpdateProxy.BaseUrl);
    client.Timeout = TimeSpan.FromSeconds(8);
});
builder.Services.AddSingleton<JoapUpdateProxy>();
builder.Services.AddCors(options => options.AddDefaultPolicy(policy =>
    policy.AllowAnyOrigin().AllowAnyHeader().AllowAnyMethod()));
builder.Services.AddSingleton<RobotDiagnosticBeaconStore>();

var app = builder.Build();

PortalLogPollingDiagnosticsState.DisableServerLogsEndpointLogging =
    bool.TryParse(builder.Configuration["OpenJibo:Logging:DisableServerLogsEndpointLogging"], out var disableLogs) && disableLogs;

app.Logger.LogInformation("Starting BEefy version {Version}", OpenJiboCloudBuildInfo.Version);
app.Logger.LogInformation(
    "Protocol auth diagnostics effectiveEnabled={Enabled} containerAppRevision={Revision}",
    bool.TryParse(builder.Configuration["OpenJibo:ProtocolAuthDiagnostics:Enabled"], out var protocolAuthDiagnosticsEnabled) &&
    protocolAuthDiagnosticsEnabled,
    Environment.GetEnvironmentVariable("CONTAINER_APP_REVISION") ?? "local");

// Reject missing transport identity before forwarded headers can supply one.
app.UseFreeAgentTransportGuard();
app.UseForwardedHeaders();
app.UseCors();
app.UseDefaultFiles();
app.UseStaticFiles();
app.UseWebSockets();

app.Use(async (context, next) =>
{
    var skipLogging = context.Request.Path.StartsWithSegments("/api/agent/free", StringComparison.OrdinalIgnoreCase) ||
        (PortalLogPollingDiagnosticsState.DisableServerLogsEndpointLogging &&
        context.Request.Path.StartsWithSegments("/api/portal/server/logs"));

    if (skipLogging)
    {
        await next();
        return;
    }

    var started = Stopwatch.GetTimestamp();
    var logger = context.RequestServices.GetRequiredService<ILoggerFactory>()
        .CreateLogger("Jibo.Cloud.Api.RequestDiagnostics");
    var remoteIp = context.Connection.RemoteIpAddress?.ToString();
    var userAgent = context.Request.Headers.UserAgent.ToString();
    var socketKind = context.WebSockets.IsWebSocketRequest
        ? SocketKindResolver.Resolve(context.Request.Host.Host, context.Request.Path)
        : "http";
    var safePath = RequestLogSanitizer.RedactWebSocketPath(socketKind, context.Request.Path);
    var safeQuery = RequestLogSanitizer.RedactQuery(context.Request.QueryString,
        context.WebSockets.IsWebSocketRequest);

    logger.LogInformation(
        "HTTP request started traceId={TraceId} method={Method} host={Host} path={Path} " +
        "query={Query} remoteIp={RemoteIp} userAgent={UserAgent} webSocket={WebSocket}",
        context.TraceIdentifier,
        context.Request.Method,
        context.Request.Host.Host,
        safePath,
        safeQuery,
        remoteIp,
        userAgent,
        context.WebSockets.IsWebSocketRequest);

    try
    {
        await next();
    }
    catch (Exception exception)
    {
        logger.LogError(
            exception,
            "HTTP request failed traceId={TraceId} method={Method} host={Host} path={Path} remoteIp={RemoteIp} webSocket={WebSocket}",
            context.TraceIdentifier,
            context.Request.Method,
            context.Request.Host.Host,
            safePath,
            remoteIp,
            context.WebSockets.IsWebSocketRequest);
        throw;
    }
    finally
    {
        logger.LogInformation(
            "HTTP request completed traceId={TraceId} method={Method} host={Host} path={Path} " +
            "statusCode={StatusCode} elapsedMs={ElapsedMs} remoteIp={RemoteIp} webSocket={WebSocket}",
            context.TraceIdentifier,
            context.Request.Method,
            context.Request.Host.Host,
            safePath,
            context.Response.StatusCode,
            Stopwatch.GetElapsedTime(started).TotalMilliseconds,
            remoteIp,
            context.WebSockets.IsWebSocketRequest);
    }
});

app.Use(async (context, next) =>
{
    if (context.Request.Path.Equals(BeefyErWebSocketHandler.Path, StringComparison.OrdinalIgnoreCase))
    {
        await context.RequestServices.GetRequiredService<BeefyErWebSocketHandler>().HandleAsync(context);
        return;
    }
    if (!context.WebSockets.IsWebSocketRequest)
    {
        await next();
        return;
    }

    var coordinator = context.RequestServices.GetRequiredService<WebSocketRequestCoordinator>();
    await coordinator.HandleAsync(context);
});

app.MapGet("/health", () => Results.Json(new
{
    ok = true,
    service = "BEefy",
    version = OpenJiboCloudBuildInfo.Version
}));

app.MapLoopMemberPhotoEndpoints();
app.MapGet("/beefyer/status", (HttpContext context, Jibo.Cloud.Infrastructure.Audio.BeefyErOptions options,
    Jibo.Cloud.Infrastructure.Audio.BeefyErBroker broker) =>
    !context.Request.IsHttps ? Results.StatusCode(426) :
    !options.Authenticate(context.Request.Headers.Authorization.ToString()) ? Results.Unauthorized() :
    Results.Json(broker.Status));
app.MapAdminPanelStaticFiles();
app.MapPortalEndpoints();
app.MapHomeAssistantRobotEndpoints();
app.MapFreeAgentEndpoints();
app.MapJiboListingsEndpoints();

app.MapMethods("/{**path}", ["GET", "POST", "PUT"], async (HttpContext context, JiboCloudProtocolService service,
    JoapUpdateProxy joapUpdateProxy,
    IProtocolTelemetrySink telemetrySink, ITransportMetrics transportMetrics,
    CancellationToken cancellationToken) =>
{
    var envelope = await ApiRequestEnvelopeFactory.CreateAsync(context, cancellationToken);
    if (envelope.ServicePrefix?.StartsWith("Update_", StringComparison.OrdinalIgnoreCase) == true)
    {
        await joapUpdateProxy.ForwardAsync(context, cancellationToken);
        return;
    }

    app.Logger.LogInformation(
        "Protocol request received requestId={RequestId} traceId={TraceId} method={Method} host={Host} path={Path} " +
        "servicePrefix={ServicePrefix} operation={Operation} deviceId={DeviceId} firmwareVersion={FirmwareVersion} " +
        "applicationVersion={ApplicationVersion}",
        envelope.RequestId,
        context.TraceIdentifier,
        envelope.Method,
        envelope.HostName,
        envelope.Path,
        envelope.ServicePrefix,
        envelope.Operation,
        envelope.DeviceId,
        envelope.FirmwareVersion,
        envelope.ApplicationVersion);
    var result = await service.DispatchAsync(envelope);
    transportMetrics.HttpPayload("in", "protocol", envelope.Method, result.StatusCode, envelope.BodyBytes?.Length ?? 0);
    var responseBytes = result.BodyBytes?.Length ?? Encoding.UTF8.GetByteCount(result.BodyText ?? string.Empty);
    transportMetrics.HttpPayload("out", "protocol", envelope.Method, result.StatusCode, responseBytes);
    try
    {
        await telemetrySink.RecordAsync(envelope, result, cancellationToken);
    }
    catch (Exception ex)
    {
        app.Logger.LogWarning(ex,
            "HTTP telemetry recording failed for {Method} {Host}{Path}; returning response without telemetry.",
            envelope.Method,
            envelope.HostName,
            envelope.Path);
    }

    context.Response.StatusCode = result.StatusCode;
    context.Response.ContentType = result.ContentType;

    app.Logger.LogInformation(
        "Protocol request completed requestId={RequestId} traceId={TraceId} operation={Operation} " +
        "deviceId={DeviceId} statusCode={StatusCode} contentType={ContentType} responseBytes={ResponseBytes}",
        envelope.RequestId,
        context.TraceIdentifier,
        envelope.Operation,
        envelope.DeviceId,
        result.StatusCode,
        result.ContentType,
        responseBytes);

    foreach (var header in result.Headers) context.Response.Headers[header.Key] = header.Value;

    if (result.BodyBytes is not null)
        await context.Response.Body.WriteAsync(result.BodyBytes, cancellationToken);
    else if (!string.IsNullOrEmpty(result.BodyText))
        await context.Response.WriteAsync(result.BodyText, cancellationToken);
});

app.Run();

return;

static bool ShouldResetDiagnosticsOnStartup(IConfiguration configuration)
{
    return bool.TryParse(configuration["OpenJibo:Logging:ResetOnStartup"], out var reset) && reset;
}

static void ConfigureOperationalMetrics(WebApplicationBuilder builder)
{
    var connectionString = builder.Configuration["APPLICATIONINSIGHTS_CONNECTION_STRING"];
    if (string.IsNullOrWhiteSpace(connectionString)) return;

    var revision = Environment.GetEnvironmentVariable("CONTAINER_APP_REVISION") ?? "local";
    var replica = Environment.GetEnvironmentVariable("HOSTNAME") ?? Environment.MachineName;

    builder.Services.AddOpenTelemetry()
        .ConfigureResource(resource => resource.AddService(
            serviceName: "openjibo-cloud",
            serviceVersion: OpenJiboCloudBuildInfo.Version,
            serviceInstanceId: $"{revision}/{replica}"))
        .WithMetrics(metrics => metrics
            .AddMeter(TransportMetrics.MeterName)
            .AddMeter("System.Runtime")
            .AddMeter("Npgsql")
            .AddAzureMonitorMetricExporter(options => options.ConnectionString = connectionString));
}

static void ResetDiagnosticsDirectories(IConfiguration configuration)
{
    // ResetOnStartup clears capture/telemetry directories only. Server logs are
    // retained across restarts so crashes remain diagnosable.
    var paths = new[]
    {
        ResolveConfiguredPath(configuration, "OpenJibo:Telemetry:DirectoryPath", "captures/websocket"),
        ResolveConfiguredPath(configuration, "OpenJibo:ProtocolTelemetry:DirectoryPath", "captures/http"),
        ResolveConfiguredPath(configuration, "OpenJibo:TurnTelemetry:DirectoryPath", "captures/turn")
    };

    foreach (var path in paths.Distinct(StringComparer.OrdinalIgnoreCase))
        try
        {
            if (Directory.Exists(path)) Directory.Delete(path, true);
        }
        catch
        {
            // Startup cleanup is best-effort so a stale file never blocks the app.
        }
}

static string ResolveConfiguredPath(IConfiguration configuration, string key, string defaultPath)
{
    var configuredPath = configuration[key];
    if (string.IsNullOrWhiteSpace(configuredPath)) configuredPath = defaultPath;

    if (Path.IsPathRooted(configuredPath)) return Path.GetFullPath(configuredPath);

    var repoRoot = FindOpenJiboRepoRoot(Directory.GetCurrentDirectory()) ??
                   FindOpenJiboRepoRoot(AppContext.BaseDirectory) ??
                   Directory.GetCurrentDirectory();

    return Path.GetFullPath(configuredPath, repoRoot);
}

static string? FindOpenJiboRepoRoot(string? startPath)
{
    if (string.IsNullOrWhiteSpace(startPath)) return null;

    var directory = new DirectoryInfo(Path.GetFullPath(startPath));
    if (directory is { Exists: false, Parent: not null }) directory = directory.Parent;

    while (directory is not null)
    {
        if (File.Exists(Path.Combine(directory.FullName, "OpenJibo.slnx"))) return directory.FullName;

        directory = directory.Parent;
    }

    return null;
}

static LogEventLevel ParseLogEventLevel(string? value)
{
    return Enum.TryParse<LogEventLevel>(value, true, out var level)
        ? level
        : LogEventLevel.Information;
}

static string ResolveAdminConfigOverlayPath(WebApplicationBuilder builder)
{
    var configured = builder.Configuration["OpenJibo:AdminConfig:OverlayPath"];
    if (string.IsNullOrWhiteSpace(configured))
        return Path.Combine(builder.Environment.ContentRootPath, "App_Data", "admin-config-overlay.json");

    return Path.IsPathRooted(configured)
        ? configured
        : Path.GetFullPath(configured, builder.Environment.ContentRootPath);
}

public partial class Program;
