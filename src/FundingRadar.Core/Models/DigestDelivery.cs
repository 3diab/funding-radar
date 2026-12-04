using System;

namespace FundingRadar.Core.Models;

public class DigestDelivery
{
    public long RecipientId { get; set; }
    public DateTime WeekEnd { get; set; }
}
