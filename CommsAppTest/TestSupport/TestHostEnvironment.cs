using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;

namespace Comms.Tests.TestSupport
{
    // A settable IHostEnvironment for registration tests that call the DI extensions directly (no
    // host), so the environment-gated checks can be driven per test.
    internal sealed class TestHostEnvironment(string environmentName) : IHostEnvironment
    {
        public static TestHostEnvironment Development { get; } = new(Environments.Development);

        public string EnvironmentName { get; set; } = environmentName;

        public string ApplicationName { get; set; } = "CommsAppTest";

        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;

        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}
