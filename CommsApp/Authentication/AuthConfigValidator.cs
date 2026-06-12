using Comms.Types.Configurations;

namespace Comms.App.Authentication
{
    public static class AuthConfigValidator
    {
        // Fail-fast on auth misconfiguration that cannot fail safely at runtime. An empty Comms:ApiKey
        // under Mode=ApiKey is NOT validated here: it fails closed at runtime (the handler authenticates
        // nobody, so the fallback policy 401s every gated request), in every environment.
        public static void Validate(AuthSettings auth)
        {
            if (!Enum.IsDefined(auth.Mode))
            {
                throw new InvalidOperationException(
                    $"Comms:Auth:Mode '{(int)auth.Mode}' is not a recognized value "
                    + $"(expected one of: {string.Join(", ", Enum.GetNames<AuthMode>())}).");
            }

            if (auth.Mode is AuthMode.Entra or AuthMode.Both)
            {
                if (string.IsNullOrWhiteSpace(auth.Entra.Authority)
                    || string.IsNullOrWhiteSpace(auth.Entra.Audience))
                {
                    throw new InvalidOperationException(
                        $"Comms:Auth:Mode is '{auth.Mode}' but Comms:Auth:Entra:Authority and/or "
                        + "Comms:Auth:Entra:Audience are empty. Both are required for Entra/JWT validation; "
                        + "supply them from configuration or Key Vault.");
                }
            }
        }
    }
}
