namespace garge_api.Services
{
    public interface IOrderEmailService
    {
        /// <summary>
        /// Tries once to send the confirmation of a reserved or paid order that is still unsent and has had
        /// <paramref name="attemptsSeen"/> tries. The try is claimed on the order first. Returns true when Brevo accepted it.
        /// </summary>
        Task<bool> TrySendOrderConfirmedAsync(int orderId, int attemptsSeen, CancellationToken ct = default);
    }
}
