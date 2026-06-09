using Comms.App.DependencyInjection;
using Comms.App.Middleware;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace CommsApp
{
    public class Startup
    {
        public Startup(IWebHostEnvironment env)
        {
            var builder = new ConfigurationBuilder()
                .SetBasePath(env.ContentRootPath)
                .AddJsonFile("appsettings.json", optional: false, reloadOnChange: true)
                .AddJsonFile($"appsettings.{env.EnvironmentName}.json", optional: true)
                .AddEnvironmentVariables();

            Configuration = builder.Build();
        }

        public IConfigurationRoot Configuration { get; }

        public void ConfigureServices(IServiceCollection services)
        {
            services.AddCaching(Configuration);

            services.AddApplicationInsightsTelemetry();

            services.AddControllers()
                .AddJsonOptions(options =>
                {
                    options.JsonSerializerOptions.DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull;
                    options.JsonSerializerOptions.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase));
                    options.JsonSerializerOptions.ReferenceHandler = ReferenceHandler.IgnoreCycles;
                });

            services.AddConfigurations(Configuration);

            services.AddCommsServices();

            // Helpers that live inside this app
            services.AddInternalHelpers(Configuration);

            // Helpers that call other apps via HTTP — empty until cross-service dependencies are added
            services.AddExternalHelpers(Configuration);

            services.AddApplicationServices();

            // Placeholder authorization. Add a real auth scheme:
            //   dotnet add package Microsoft.AspNetCore.Authentication.JwtBearer
            //   services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer(...);
            services.AddAuthorization();

            services.AddDbContexts(Configuration);

            services.AddPendingRequestStore(Configuration);

            services.AddInboxStore(Configuration);

            services.AddApprovalEngine();

            services.AddTelegramChannels(Configuration);

            services.AddRepositories();

            services.AddFacades();

            services.AddCommsFacade();

            services.AddHealthChecks();
        }

        public void Configure(IApplicationBuilder app, IWebHostEnvironment env)
        {
            const string healthPath = "/health";

            app.UseRouting();

            // Fail-closed API-key gate, mounted ONLY over /api/comms so the Telegram webhook
            // (webhook/telegram/*, own secret-token gate) and /health stay reachable without a key.
            // Empty/unset Comms:ApiKey => gate fails closed (every /api/comms request is rejected 401
            // until an operator configures a key). The key is a secret read straight from configuration
            // and is never logged.
            var apiKey = Configuration["Comms:ApiKey"] ?? string.Empty;
            app.UseWhen(
                context => context.Request.Path.StartsWithSegments("/api/comms"),
                branch => branch.UseMiddleware<ApiKeyAuthenticationMiddleware>(apiKey));

            app.UseAuthorization();

            app.UseEndpoints(endpoints =>
            {
                endpoints.MapControllers();
                endpoints.MapHealthChecks(healthPath);
            });

            app.Use(async (context, next) =>
            {
                if (context.Request.Path.Value == "/")
                {
                    context.Response.Redirect(healthPath);
                    return;
                }

                await next();
            });
        }
    }
}
