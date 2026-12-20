namespace garge_api.Dtos.Admin
{
    /// <summary>Clears the agreement stop waiting on a subscription.</summary>
    public class ClearAgreementStopDto
    {
        /// <summary>
        /// The admin's confirmation that the Vipps portal shows no agreement for this subscription. Needed for a
        /// subscription without an agreement id, ignored for one with an id, which Vipps itself must show as ended.
        /// </summary>
        public bool ConfirmNoAgreementInVipps { get; set; }
    }
}
