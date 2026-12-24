namespace KONGOR.MasterServer;

public class KONGOR
{
    // The Count Of Seconds Since The UNIX Epoch (Epochalypse = 19.01.2038 @ 03:14:07 UTC)
    public static long ServerStartEpochTime { get; private set; } = default;

    public static async Task Main(string[] arguments)
    {
        // Create The Application Builder
        WebApplicationBuilder builder = WebApplication.CreateBuilder(arguments);

        // Set Static ServerStartEpochTime Property
        ServerStartEpochTime = DateTimeOffset.UtcNow.ToUnixTimeSeconds();

        // Map User-Defined Configuration Section
        builder.Services.Configure<OperationalConfiguration>(builder.Configuration.GetRequiredSection(OperationalConfiguration.ConfigurationSection));

        // Add Aspire Service Defaults
        builder.AddServiceDefaults();

        // Add Serilog Logging
        builder.AddSerilogLogging();

        // Add The Database Context
        builder.AddSqlServerDbContext<MerrickContext>("MERRICK", configureSettings: null, configureDbContextOptions: options =>
        {
            // Specify Migrations History Table And Schema, And Split Queries That Load Multiple Collection Navigations Into Separate SQL Statements
            options.UseSqlServer(sqlServerOptionsAction: sqlServerOptions =>
            {
                sqlServerOptions.MigrationsHistoryTable("MigrationsHistory", MerrickContext.MetadataSchema);

                // Avoids The Cartesian-Explosion Warning (And Its Performance Cost) For Queries That Include More Than One Collection Navigation
                sqlServerOptions.UseQuerySplittingBehavior(QuerySplittingBehavior.SplitQuery);
            });

            // Enable Detailed Error Messages In Development Environment
            options.EnableDetailedErrors(builder.Environment.IsDevelopment());

            // Suppress Warning Regarding Enabled Sensitive Data Logging, Since It Is Only Enabled In The Development Environment
            // https://github.com/dotnet/efcore/blob/main/src/EFCore/Properties/CoreStrings.resx (LogSensitiveDataLoggingEnabled)
            options.EnableSensitiveDataLogging(builder.Environment.IsDevelopment())
                .ConfigureWarnings(warnings => warnings.Log((Id: CoreEventId.SensitiveDataLoggingEnabledWarning, Level: LogLevel.Trace)));

            // Enable Thread Safety Checks For Entity Framework
            options.EnableThreadSafetyChecks();

            // Add Interceptors
            options.AddMerrickInterceptors();
        });

        // Add Distributed Cache; The Connection String Maps To The "distributed-cache" Resource Defined In ASPIRE.ApplicationHost
        // The Exceptions Of Its Client Name No Keys, Because A Session Cookie Is A Part Of Some Keys, And The Exceptions Are Logged
        builder.AddRedisClient("DISTRIBUTED-CACHE", configureOptions: options => options.IncludeDetailInExceptions = false);

        // Register IDatabase From IConnectionMultiplexer
        builder.Services.AddSingleton<IDatabase>(serviceProvider => serviceProvider.GetRequiredService<IConnectionMultiplexer>().GetDatabase());

        // Bind Chat Server Status Settings
        builder.Services.Configure<ChatServerStatusSettings>(builder.Configuration.GetSection(ChatServerStatusSettings.SectionName));

        // Register The Typed HTTP Client That Probes The Chat Server's Health Endpoint
        builder.Services.AddHttpClient<IChatServerStatusClient, ChatServerStatusClient>((serviceProvider, httpClient) =>
        {
            ChatServerStatusSettings settings = serviceProvider.GetRequiredService<IOptionsMonitor<ChatServerStatusSettings>>().CurrentValue;

            httpClient.BaseAddress = new Uri(settings.BaseURL);
        });

        // Add Memory Cache Service
        builder.Services.AddMemoryCache();

        // Register The Hero Usage Statistics Service Which Aggregates Global Per-Hero Win/Loss Totals For The Hero Usage List
        builder.Services.AddScoped<HeroUsageStatisticsService>();

        // Add Rate Limiting Service To Protect Against Abuse And DoS Attacks
        // The Limit Of A Client Leaves Room For A Household Of Players, And For A Host Which Runs Many Match Servers Behind One Address
        builder.Services.AddRateLimiter(options => options.LimitRequests(requestsPerMinutePerClient: 600, requestsPerMinute: 30_000));

        // Add HTTP Request/Response Logging For Debugging In Development
        if (builder.Environment.IsDevelopment())
        {
            builder.Services.AddHttpLogging(options =>
            {
                options.LoggingFields = HttpLoggingFields.RequestPropertiesAndHeaders | HttpLoggingFields.ResponsePropertiesAndHeaders;
                options.RequestBodyLogLimit = 4096; /* 4KB Request Body Limit */ options.ResponseBodyLogLimit = 4096; /* 4KB Response Body Limit */
            });
        }

        // Register The Token Cleanup Background Service Which Periodically Purges Expired Tokens From The Database
        builder.Services.AddHostedService<TokenCleanupService>();

        // Add MVC Controllers Support
        builder.Services.AddControllers();

        // Add Comprehensive Error Response Detail In Development Environment
        if (builder.Environment.IsDevelopment())
            builder.Services.AddProblemDetails();

        // Add Swagger/OpenAPI Documentation Generation
        builder.Services.AddSwaggerGen(options =>
        {
            // Configure API Documentation Metadata
            options.SwaggerDoc("v1", new OpenApiInfo
            {
                Title = "KONGOR Master Server API",
                Version = "v1",

                License = new OpenApiLicense
                {
                    Name = "Project KONGOR Open-Source License",
                    Url = new Uri("https://github.com/Project-KONGOR-Open-Source/ASPIRE/blob/main/license")
                },

                Contact = new OpenApiContact
                {
                    Name = "[K]ONGOR",
                    Url = new Uri("https://github.com/K-O-N-G-O-R"),
                    Email = "project.kongor@proton.me"
                }
            });
        });

        // Configure Forwarded Headers For Reverse Proxy Support
        builder.Services.AddGatewayForwardedHeaders();

        // Build The Application
        WebApplication application = builder.Build();

        // Enable Forwarded Headers Middleware For Reverse Proxy Support
        application.UseForwardedHeaders();

        // Emit One Structured Log Event Per HTTP Request
        application.UseSerilogLogging();

        if (application.Services.GetService<IConnectionMultiplexer>() is IConnectionMultiplexer connectionMultiplexer)
        {
            // Purge All Session Cookies From Cache At Startup To Prevent Stale Authentication Data
            // Only Run If IConnectionMultiplexer Is Registered (Skipped In Tests That Use In-Process Test Doubles)

            await connectionMultiplexer.PurgeSessionCookies();
        }

        // Configure Development-Specific Middleware
        if (application.Environment.IsDevelopment())
        {
            // Show Detailed Error Pages In Development
            application.UseDeveloperExceptionPage();

            // Enable HTTP Request/Response Logging
            application.UseHttpLogging();
        }

        else
        {
            // Use Global Exception Handler In Production
            application.UseExceptionHandler("/error");
        }

        // Enable Swagger API Documentation
        application.UseSwagger();

        // Configure Swagger UI With Custom Styling
        application.UseSwaggerUI(options =>
        {
            options.InjectStylesheet("swagger.css");
            options.DocumentTitle = "KONGOR Master Server API";
        });

        // Serve Static Files For Swagger CSS
        application.UseStaticFiles(new StaticFileOptions
        {
            FileProvider = new PhysicalFileProvider(Path.Combine(builder.Environment.ContentRootPath, "Resources", "CSS")),
            RequestPath = "/swagger"
        });

        // Serve The Web Portal's Fonts, Copied Into The Output, To The Message Of The Day And The Announcement Pages
        application.UseStaticFiles(new StaticFileOptions
        {
            FileProvider = new PhysicalFileProvider(Path.Combine(AppContext.BaseDirectory, "Resources", "Fonts")),
            RequestPath = "/fonts"
        });

        OperationalConfiguration operationalConfiguration = application.Services.GetRequiredService<IOptions<OperationalConfiguration>>().Value;

        // Serve CDN Files From A Local Directory, When Configured
        LocalCDNFileHandler.Use(application, operationalConfiguration.CDN);

        if (string.IsNullOrWhiteSpace(operationalConfiguration.PortalURL))
            application.Logger.LogWarning(@"The Setting ""{Section}:{Setting}"" Is Not Set, So The Message Of The Day Does Not Link To The Web Portal", OperationalConfiguration.ConfigurationSection, nameof(OperationalConfiguration.PortalURL));

        // Enable Rate Limiting (Before Other Processing)
        application.UseRateLimiter();

        // Enforce HTTPS With Strict Transport Security, But Not In Development, Where A Browser Would Remember HTTPS For A Host Which Also Answers Plain HTTP
        if (application.Environment.IsDevelopment() is false)
            application.UseHsts();

        /*
            Service-Wide HTTP-To-HTTPS Redirection By Means Of "application.UseHttpsRedirection()" Is Not Used Here
            The Game Client, Match Servers, And Match Server Manager Communicate Over Plain HTTP Unless They Are Told To Use HTTPS, And Do Not Follow Redirects, So A Blanket Redirect Would Only Break Them
            This Service Always Listens On HTTP And Honours The Forwarded "X-Forwarded-Proto" Scheme
            TLS, Where It Is Used, Is Terminated By The Fronting Gateway, Or, In Development And Only When Switched On, By This Service With The Development Certificate
        */

        // Add Security Headers Middleware
        application.Use(async (context, next) =>
        {
            IHeaderDictionary headers = context.Response.Headers;

            // Prevent MIME Type Sniffing
            headers["X-Content-Type-Options"] = "nosniff";

            // Control Referrer Information
            headers["Referrer-Policy"] = "strict-origin-when-cross-origin";

            // Apply Restrictive CSP Only To API Endpoints
            if (context.Request.Path.StartsWithSegments("/api", StringComparison.OrdinalIgnoreCase))
            {
                headers["Content-Security-Policy"] = "default-src 'none'; frame-ancestors 'none';";
            }

            await next();
        });

        // Map Aspire Default Health Check Endpoints
        application.MapDefaultEndpoints();

        // Map MVC Controllers
        application.MapControllers();

        // Run The Application
        application.Run();
    }
}
