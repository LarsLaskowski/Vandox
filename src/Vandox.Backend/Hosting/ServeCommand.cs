using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Components.Server.Circuits;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

using Vandox.Backend.Cli;
using Vandox.Backend.Components;
using Vandox.Backend.History;
using Vandox.Backend.Incidents;
using Vandox.Backend.Ingest;
using Vandox.Backend.Logging;
using Vandox.Backend.Logs;
using Vandox.Backend.Maintenance;
using Vandox.Backend.Network;
using Vandox.Backend.Overview;
using Vandox.Backend.Processes;
using Vandox.Backend.Reports;
using Vandox.Backend.Retention;
using Vandox.Backend.Security;
using Vandox.Backend.ServiceHealth;
using Vandox.Backend.TimeSeries;
using Vandox.Core.Configuration;
using Vandox.Core.Signatures;
using Vandox.Storage;

namespace Vandox.Backend.Hosting;

/// <summary>
/// Runs the backend service: opens the database and the two listeners, serves until it is told to stop and shuts down
/// gracefully.
/// </summary>
internal static class ServeCommand
{
    #region Constants

    private const int MaxHeaderBytes = 16 << 10;

    /// <summary>
    /// The name of the environment variable that holds the secret of the web login, for the log line that reports it missing; it names the variable, never a value.
    /// </summary>
    private const string HashSecretVariable = "VANDOX_WEB_PASSWORD_HASH";

    #endregion // Constants

    #region Fields

    private static readonly TimeSpan _pingTimeout = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan _shutdownTimeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan _headerTimeout = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan _keepAlive = TimeSpan.FromSeconds(120);

    #endregion // Fields

    #region Methods

    /// <summary>
    /// Runs the service until <paramref name="cancellationToken"/> is cancelled or a listener fails.
    /// </summary>
    /// <param name="config">The configuration</param>
    /// <param name="configPath">The path of the configuration file, for the start-up log line</param>
    /// <param name="loggerFactory">The logger factory</param>
    /// <param name="hooks">Replaces the listeners in tests</param>
    /// <param name="cancellationToken">Stops the service</param>
    /// <returns>A task that returns the exit code</returns>
    internal static async Task<int> RunAsync(BackendConfig config, string configPath, ILoggerFactory loggerFactory, ServeHooks hooks, CancellationToken cancellationToken)
    {
        var logger = loggerFactory.CreateLogger("vandoxd");

        var version = VersionInfo.Describe(CommandLine.BinaryName, typeof(Program).Assembly);

        logger.Starting(version, configPath, config.Web.Listen, config.Ingest.Listen, config.Storage.Directory);

        var verifier = CheckPasswordHash(config, logger);

        if (verifier is null)
        {
            return 1;
        }

        SqliteStore store;

        try
        {
            store = await SqliteStore.OpenAsync(config.Storage.Directory, cancellationToken).ConfigureAwait(false);
        }
        catch (StoreException exception)
        {
            logger.OpeningDatabaseFailed(exception, exception.Message);

            return 1;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            logger.ShuttingDown();

            return 0;
        }

        await using (store.ConfigureAwait(false))
        {
            var databasePath = Path.Combine(config.Storage.Directory, StorageLimits.FileName);

            logger.DatabaseOpened(databasePath, store.Created);

            var code = await ServeAsync(config, loggerFactory, hooks, store, verifier, cancellationToken).ConfigureAwait(false);

            logger.Stopped();

            return code;
        }
    }

    /// <summary>
    /// Creates the reconstructor of one live incident pass: the built-in catalog, the configured windows, the store's holds and, with a finite
    /// log period, its start counted back from the time of the pass.
    /// </summary>
    /// <param name="store">The store</param>
    /// <param name="config">The configuration</param>
    /// <param name="clock">The clock that stamps the saved incidents</param>
    /// <param name="logger">The logger of skipped incidents</param>
    /// <param name="now">The time of the pass</param>
    /// <returns>The reconstructor</returns>
    internal static IncidentReconstructor CreateLiveReconstructor(SqliteStore store, BackendConfig config, TimeProvider clock, ILogger logger, DateTimeOffset now)
    {
        var logs = RetentionService.CreatePolicy(config).Logs;

        return new IncidentReconstructor(store, store, store, BuiltInSignatures.Catalog, config.Incidents.GetWindowBefore(), config.Incidents.GetWindowAfter(), clock)
               {
                   Logger = logger,
                   LogPeriodStart = logs is { } period ? now - period : null,
                   Holds = store
               };
    }

    /// <summary>
    /// Checks that the web password hash is set and in the accepted form.
    /// </summary>
    /// <param name="config">The configuration</param>
    /// <param name="logger">The logger</param>
    /// <returns>The hash; <c>null</c> when it is missing or refused, with the reason logged</returns>
    private static PasswordHash? CheckPasswordHash(BackendConfig config, ILogger logger)
    {
        var secret = config.Secrets.WebPasswordHash;

        if (secret.IsSet)
        {
            return ParsePasswordHash(secret.Reveal(), logger);
        }

        logger.WebPasswordHashMissing(HashSecretVariable);

        return null;
    }

    /// <summary>
    /// Parses the web password hash.
    /// </summary>
    /// <param name="text">The hash text</param>
    /// <param name="logger">The logger</param>
    /// <returns>The hash; <c>null</c> when it is refused, with the reason logged</returns>
    private static PasswordHash? ParsePasswordHash(string text, ILogger logger)
    {
        try
        {
            return PasswordHash.Parse(text);
        }
        catch (PasswordHashException exception)
        {
            logger.WebPasswordHashInvalid(exception.Message);

            return null;
        }
    }

    /// <summary>
    /// Builds the web application, runs it and reports its failure.
    /// </summary>
    /// <param name="config">The configuration</param>
    /// <param name="loggerFactory">The logger factory</param>
    /// <param name="hooks">Replaces the listeners in tests</param>
    /// <param name="store">The open database</param>
    /// <param name="verifier">The check of the web password</param>
    /// <param name="cancellationToken">Stops the service</param>
    /// <returns>A task that returns the exit code</returns>
    private static async Task<int> ServeAsync(BackendConfig config, ILoggerFactory loggerFactory, ServeHooks hooks, SqliteStore store, PasswordHash verifier, CancellationToken cancellationToken)
    {
        var logger = loggerFactory.CreateLogger("vandoxd");

        try
        {
            var app = Build(config, loggerFactory, hooks, store, verifier);
            await using var appDisposal = app.ConfigureAwait(false);

            await app.StartAsync(cancellationToken).ConfigureAwait(false);
            await RunStartedAsync(app, config, hooks, logger, cancellationToken).ConfigureAwait(false);

            return 0;
        }
        catch (Exception exception) when (exception is IOException or InvalidOperationException or OperationCanceledException)
        {
            if (exception is OperationCanceledException && cancellationToken.IsCancellationRequested)
            {
                logger.ShuttingDown();

                return 0;
            }

            logger.ServingFailed(exception, exception.Message);

            return 1;
        }
    }

    /// <summary>
    /// Serves until the stop signal, stops the application and, on every way out including a failure, waits for the ingest writes in flight, so the
    /// store is closed only after them.
    /// </summary>
    /// <param name="app">The started application</param>
    /// <param name="config">The configuration</param>
    /// <param name="hooks">Tells the test when the service serves and when the drain of the ingest writes begins</param>
    /// <param name="logger">The logger</param>
    /// <param name="cancellationToken">Stops the service</param>
    /// <returns>A task that completes when the application stopped and the ingest writes ended</returns>
    private static async Task RunStartedAsync(WebApplication app, BackendConfig config, ServeHooks hooks, ILogger logger, CancellationToken cancellationToken)
    {
        try
        {
            Announce(app, config, hooks, logger);
            await app.WaitForShutdownAsync(cancellationToken).ConfigureAwait(false);
            logger.ShuttingDown();
            await app.StopAsync(CancellationToken.None).ConfigureAwait(false);
        }
        finally
        {
            var drain = app.Services.GetRequiredService<IngestEndpoint>().DrainAsync();

            try
            {
                hooks.Draining?.Invoke(drain);
            }
            finally
            {
                await drain.ConfigureAwait(false);
            }
        }
    }

    /// <summary>
    /// Builds the web application with its two listeners.
    /// </summary>
    /// <param name="config">The configuration</param>
    /// <param name="loggerFactory">The logger factory</param>
    /// <param name="hooks">Replaces the listeners in tests</param>
    /// <param name="store">The open database</param>
    /// <param name="verifier">The check of the web password</param>
    /// <returns>The application, not yet started</returns>
    private static WebApplication Build(BackendConfig config, ILoggerFactory loggerFactory, ServeHooks hooks, SqliteStore store, PasswordHash verifier)
    {
        var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions
                                                       {
                                                           ApplicationName = typeof(Program).Assembly.GetName().Name,
                                                           ContentRootPath = AppContext.BaseDirectory
                                                       });

        builder.Logging.ClearProviders();
        builder.Services.AddSingleton(loggerFactory);
        AddReaders(builder.Services, store, config);
        builder.Services.AddScoped<CircuitConnection>();
        builder.Services.AddScoped<CircuitHandler>(provider => provider.GetRequiredService<CircuitConnection>());
        builder.Services.AddSingleton(provider => new IncidentWindowReader(new GatedRecordReader(store, provider.GetRequiredService<WebReaderGate>()), provider.GetRequiredService<TimeSeriesService>()));
        builder.Services.AddSingleton(hooks.Clock ?? TimeProvider.System);
        builder.Services.AddSingleton(provider => new TimeSeriesService(new GatedTimeSeriesReader(store, provider.GetRequiredService<WebReaderGate>()), RetentionService.CreatePolicy(config), provider.GetRequiredService<TimeProvider>()));
        builder.Services.AddSingleton(provider => CreateReportService(store, config, provider.GetRequiredService<WebReaderGate>(), provider.GetRequiredService<TimeProvider>()));
        builder.Services.AddSingleton<IImportTracker>(store);
        builder.Services.AddSingleton(provider => CreateIngestEndpoint(store, config, hooks, loggerFactory, provider));
        builder.Services.AddHostedService(provider => new RetentionService(store, RetentionService.CreatePolicy(config), provider.GetRequiredService<TimeProvider>(), provider.GetRequiredService<ILoggerFactory>().CreateLogger("retention")));

        var backupSettings = BackupSettings.FromConfig(config);

        builder.Services.AddSingleton(new BackupStatus(backupSettings is not null, backupSettings?.Interval ?? TimeSpan.Zero));
        builder.Services.AddHostedService(provider => CreateMaintenanceService(store, backupSettings, provider));
        builder.Services.AddHostedService(provider => CreateLiveIncidentService(store, config, provider.GetRequiredService<TimeProvider>(), provider.GetRequiredService<ILoggerFactory>()));
        builder.Services.Configure<HostOptions>(options => options.ShutdownTimeout = _shutdownTimeout);
        builder.Services.AddRazorComponents().AddInteractiveServerComponents();
        WebAuthentication.AddServices(builder.Services, verifier, hooks.Clock ?? TimeProvider.System, loggerFactory);
        builder.WebHost.UseStaticWebAssets();
        builder.WebHost.ConfigureKestrel(options => Listen(options, config, hooks));

        var app = builder.Build();

        // The endpoint registers its stop callback when it is created, so it exists before the service starts.
        app.Services.GetRequiredService<IngestEndpoint>();
        hooks.Built?.Invoke(app.Services);

        var checker = new PingChecker(store.PingAsync, _pingTimeout);

        var forwarded = ForwardedHeadersSetup.CreateOptions(config.Web.GetTrustedProxies());

        app.UseMiddleware<PortRoutingMiddleware>();

        if (forwarded is not null)
        {
            app.UseForwardedHeaders(forwarded);
        }

        app.UseMiddleware<SecurityHeadersMiddleware>();
        app.UseMiddleware<RelativeRedirectMiddleware>();
        app.UseAuthentication();
        app.UseAuthorization();
        app.Use(WebAuthentication.SendSignedInLoginPostHomeAsync);
        app.UseAntiforgery();
        app.MapStaticAssets().AllowAnonymous();
        HealthEndpoint.Map(app, checker, loggerFactory.CreateLogger("health"));
        WebAuthentication.MapLogout(app);
        IncidentNoteEndpoint.Map(app);
        ReportDownloadEndpoint.Map(app);
        app.MapRazorComponents<App>().AddInteractiveServerRenderMode(options => options.ContentSecurityFrameAncestorsPolicy = null);

        return app;
    }

    /// <summary>
    /// Creates the ingest endpoint: ingest is disabled, and the endpoint answers 503, when the token or <c>ingest.agent_id</c> is not set.
    /// </summary>
    /// <param name="store">The open database</param>
    /// <param name="config">The configuration</param>
    /// <param name="hooks">Wraps the writer and replaces the free-space probe in tests</param>
    /// <param name="loggerFactory">The logger factory</param>
    /// <param name="provider">The services</param>
    /// <returns>The endpoint</returns>
    private static IngestEndpoint CreateIngestEndpoint(SqliteStore store, BackendConfig config, ServeHooks hooks, ILoggerFactory loggerFactory, IServiceProvider provider)
    {
        var settings = IngestSettings.Create(config, loggerFactory.CreateLogger("ingest"));

        return new IngestEndpoint(settings, hooks.IngestWriter?.Invoke(store) ?? store, new FreeSpace(config.Storage.Directory, hooks.FreeSpaceProbe ?? FreeSpace.Probe), provider.GetRequiredService<IHostApplicationLifetime>(), provider.GetRequiredService<TimeProvider>(), loggerFactory);
    }

    /// <summary>
    /// Registers the readers of the stored data.
    /// </summary>
    /// <param name="services">The services</param>
    /// <param name="store">The open database</param>
    /// <param name="config">The configuration</param>
    private static void AddReaders(IServiceCollection services, SqliteStore store, BackendConfig config)
    {
        services.AddSingleton<IRecordWriter>(store);
        services.AddSingleton<IRecordReader>(store);
        services.AddSingleton<ILogSearcher>(store);
        services.AddSingleton<ILogTemplateReader>(store);
        services.AddSingleton(_ => new WebReaderGate(LogsView.MaxConcurrentQueries));
        services.AddSingleton<ILogExplorer>(provider => new GatedLogExplorer(store, provider.GetRequiredService<WebReaderGate>()));
        services.AddSingleton<IIncidentBrowser>(provider => new GatedIncidentBrowser(store, provider.GetRequiredService<WebReaderGate>()));
        services.AddSingleton<IHistoryReader>(provider => new GatedHistoryReader(store, provider.GetRequiredService<WebReaderGate>()));
        services.AddSingleton(provider => new ProcessesChartReader(new GatedProgramRollupReader(store, provider.GetRequiredService<WebReaderGate>()), RetentionService.CreatePolicy(config), provider.GetRequiredService<TimeProvider>()));
        services.AddSingleton(provider => new ProcessesMomentReader(provider.GetRequiredService<IHistoryReader>()));
        services.AddSingleton<IConnectionRollupReader>(provider => new GatedConnectionRollupReader(store, provider.GetRequiredService<WebReaderGate>()));
        services.AddSingleton(provider => new NetworkChartReader(provider.GetRequiredService<IConnectionRollupReader>(), RetentionService.CreatePolicy(config), provider.GetRequiredService<TimeProvider>()));
        services.AddSingleton(provider => new NetworkAddressReader(provider.GetRequiredService<IConnectionRollupReader>()));
        services.AddSingleton(provider => new NetworkListenerReader(provider.GetRequiredService<IHistoryReader>()));
        services.AddSingleton<IServiceHistoryReader>(provider => new GatedServiceHistoryReader(store, provider.GetRequiredService<WebReaderGate>()));
        services.AddSingleton<IMariaDbHistoryReader>(provider => new GatedMariaDbHistoryReader(store, provider.GetRequiredService<WebReaderGate>()));
        services.AddSingleton(provider => new ServicesReader(provider.GetRequiredService<TimeSeriesService>(), provider.GetRequiredService<IServiceHistoryReader>(), provider.GetRequiredService<TimeProvider>()));
        services.AddSingleton(provider => new MariaDbReader(provider.GetRequiredService<TimeSeriesService>(), provider.GetRequiredService<IMariaDbHistoryReader>(), RetentionService.CreatePolicy(config), provider.GetRequiredService<TimeProvider>()));
        services.AddSingleton(provider => new ThreadSnapshotReader(provider.GetRequiredService<IMariaDbHistoryReader>()));
        services.AddSingleton<IOverviewReader>(provider => new GatedOverviewReader(store, provider.GetRequiredService<WebReaderGate>()));
    }

    /// <summary>
    /// Creates the maintenance service: the backup runner only when backups are on.
    /// </summary>
    /// <param name="store">The store</param>
    /// <param name="settings">The backup settings; <c>null</c> when backups are off</param>
    /// <param name="provider">The service provider</param>
    /// <returns>The service</returns>
    private static MaintenanceService CreateMaintenanceService(SqliteStore store, BackupSettings? settings, IServiceProvider provider)
    {
        var clock = provider.GetRequiredService<TimeProvider>();
        var logger = provider.GetRequiredService<ILoggerFactory>().CreateLogger("maintenance");
        var backups = settings is null ? null : new BackupRunner(store, settings, provider.GetRequiredService<BackupStatus>(), new BackupProbes(), clock, logger);

        return new MaintenanceService(backups, new VacuumRunner(store, logger), settings, clock, logger);
    }

    /// <summary>
    /// Creates the service that builds incidents from the agent's records.
    /// </summary>
    /// <param name="store">The store</param>
    /// <param name="config">The configuration</param>
    /// <param name="clock">The clock</param>
    /// <param name="loggerFactory">The logger factory</param>
    /// <returns>The service</returns>
    private static LiveIncidentService CreateLiveIncidentService(SqliteStore store, BackendConfig config, TimeProvider clock, ILoggerFactory loggerFactory)
    {
        var logger = loggerFactory.CreateLogger("live incidents");
        var pass = new LiveIncidentPass(store,
                                        now => CreateLiveReconstructor(store, config, clock, logger, now),
                                        config.Incidents.GetWindowBefore(),
                                        config.Incidents.GetWindowAfter(),
                                        clock,
                                        logger);

        return new LiveIncidentService(pass, clock, logger);
    }

    /// <summary>
    /// Creates the report service: its reads of records and incidents go through the shared gate of the web views.
    /// </summary>
    /// <param name="store">The open database</param>
    /// <param name="config">The configuration</param>
    /// <param name="gate">The gate of the reads</param>
    /// <param name="clock">The clock</param>
    /// <returns>The service</returns>
    private static ReportService CreateReportService(SqliteStore store, BackendConfig config, WebReaderGate gate, TimeProvider clock)
    {
        return new ReportService(new GatedRecordReader(store, gate), new GatedIncidentStore(store, gate), new GatedListenerHistoryReader(store, gate), BuiltInSignatures.Catalog, config.Incidents.GetWindowBefore(), ReportRetention.From(config), clock);
    }

    /// <summary>
    /// Opens the web and ingest listeners with the limits that keep a slow client from holding a connection forever.
    /// </summary>
    /// <param name="options">The Kestrel options</param>
    /// <param name="config">The configuration</param>
    /// <param name="hooks">Replaces the listeners in tests</param>
    private static void Listen(KestrelServerOptions options, BackendConfig config, ServeHooks hooks)
    {
        options.AddServerHeader = false;
        options.Limits.RequestHeadersTimeout = _headerTimeout;
        options.Limits.KeepAliveTimeout = _keepAlive;
        options.Limits.MaxRequestHeadersTotalSize = MaxHeaderBytes;

        if (hooks.Listen is not null)
        {
            hooks.Listen(options);

            return;
        }

        Open(options, ListenAddress.Parse(config.Web.Listen), ListenerRoutes.Web);
        Open(options, ListenAddress.Parse(config.Ingest.Listen), ListenerRoutes.Ingest);
    }

    /// <summary>
    /// Opens one listener.
    /// </summary>
    /// <param name="options">The Kestrel options</param>
    /// <param name="address">The address</param>
    /// <param name="label">Labels the connections of the listener</param>
    private static void Open(KestrelServerOptions options, ListenAddress address, Action<ListenOptions> label)
    {
        if (address.Address is null)
        {
            options.ListenAnyIP(address.Port, label);
        }
        else
        {
            options.Listen(address.Address, address.Port, label);
        }
    }

    /// <summary>
    /// Logs the addresses the service listens on and tells the hook.
    /// </summary>
    /// <param name="app">The started application</param>
    /// <param name="config">The configuration</param>
    /// <param name="hooks">Replaces the listeners in tests</param>
    /// <param name="logger">The logger</param>
    private static void Announce(WebApplication app, BackendConfig config, ServeHooks hooks, ILogger logger)
    {
        var addresses = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()?.Addresses.ToList() ?? [];

        logger.Listening("web", config.Web.Listen);
        logger.Listening("ingest", config.Ingest.Listen);
        hooks.Started?.Invoke(addresses);
    }

    #endregion // Methods
}