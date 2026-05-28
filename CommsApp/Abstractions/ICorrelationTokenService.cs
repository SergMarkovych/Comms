namespace Comms.App.Abstractions
{
    public interface ICorrelationTokenService
    {
        string Mint(Guid requestId);

        bool TryVerify(string token, out Guid requestId);
    }
}
