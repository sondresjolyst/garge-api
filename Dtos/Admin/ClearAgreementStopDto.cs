namespace garge_api.Dtos.Admin
{
    /// <summary>Clears the agreement stop waiting on a subscription.</summary>
    public class ClearAgreementStopDto
    {
        /// <summary>
        /// For a subscription without an agreement id: the admin has checked the Vipps portal and no agreement of it
        /// is active or pending there. Required in that case, ignored otherwise.
        /// </summary>
        public bool ConfirmNoAgreement { get; set; }
    }
}
