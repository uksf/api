using System;
using UKSF.Api.Core.Services;

namespace UKSF.Api.Tests.Http;

internal sealed class SteamAccountLinkClock(DateTime utc) : IClock
{
    public DateTime Utc { get; set; } = utc;
    public DateTime Now() => Utc;
    public DateTime Today() => Utc.Date;
    public DateTime UtcNow() => Utc;
    public DateTime UkNow() => Utc;
    public DateTime UkToday() => Utc.Date;
    public DateTime NextUkHourUtc(DateTime previous, params int[] ukHours) => Utc;
}
