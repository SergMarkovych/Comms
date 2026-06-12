using Comms.App.DependencyInjection;
using Comms.App.Middleware;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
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
            services.AddProblemDetails();

            services.AddExceptionHandler<GlobalExceptionHandler>();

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

            services.AddCommsAuthentication(Configuration);

            services.AddDbContexts(Configuration);

            services.AddPendingRequestStore(Configuration);

            services.AddInboxStore(Configuration);

            services.AddApprovalEngine();

            services.AddTelegramChannels(Configuration);

            services.AddRepositories();

            services.AddFacades();

            services.AddCommsFacade();

            services.AddCommsHealthChecks(Configuration);
        }

        public void Configure(IApplicationBuilder app, IWebHostEnvironment env)
        {
            const string healthPath = "/health";

            app.UseExceptionHandler();

            app.UseRouting();

            app.UseAuthentication();

            app.UseAuthorization();

            app.UseEndpoints(endpoints =>
            {
                endpoints.MapControllers();
                endpoints.MapHealthChecks(healthPath).AllowAnonymous();

                endpoints.MapHealthChecks($"{healthPath}/live", new HealthCheckOptions
                {
                    Predicate = check => check.Tags.Contains("live")
                }).AllowAnonymous();

                endpoints.MapHealthChecks($"{healthPath}/ready", new HealthCheckOptions
                {
                    Predicate = check => check.Tags.Contains("ready")
                }).AllowAnonymous();

                endpoints.MapGet("/", context =>
                {
                    context.Response.Redirect(healthPath);
                    return Task.CompletedTask;
                }).AllowAnonymous();
            });
        }
    }
}
