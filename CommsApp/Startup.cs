using Comms.App.DependencyInjection;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace CommsApp
{
    public class Startup
    {
        private readonly IWebHostEnvironment _env;

        public Startup(IWebHostEnvironment env)
        {
            _env = env;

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

            services.AddCommsAuthentication(Configuration, _env);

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

            app.UseAuthentication();

            app.UseAuthorization();

            app.UseEndpoints(endpoints =>
            {
                endpoints.MapControllers();
                endpoints.MapHealthChecks(healthPath).AllowAnonymous();

                endpoints.MapGet("/", context =>
                {
                    context.Response.Redirect(healthPath);
                    return Task.CompletedTask;
                }).AllowAnonymous();
            });
        }
    }
}
