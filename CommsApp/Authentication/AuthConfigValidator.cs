using Comms.Types.Configurations;

namespace Comms.App.Authentication
{
    public static class AuthConfigValidator
    {
        public static void Validate(AuthSettings auth, string apiKey, bool isProduction)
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

            if (isProduction && auth.Mode == AuthMode.ApiKey && string.IsNullOrEmpty(apiKey))
            {
                throw new InvalidOperationException(
                    "Comms:Auth:Mode is 'ApiKey' in the Production environment but Comms:ApiKey is empty. "
                    + "The empty-key dev convenience is a fail-open trap in Production; supply the key "
                    + "from Key Vault.");
            }
        }
    }
}
