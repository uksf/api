using System;
using System.Linq;
using System.Threading.Tasks;
using FluentAssertions;
using Moq;
using UKSF.Api.Core.Context;
using UKSF.Api.Core.Models.Domain;
using UKSF.Api.Core.Services;
using UKSF.Api.Models.Request;
using UKSF.Api.Services;
using Xunit;

namespace UKSF.Api.Tests.Services;

public class LoaLateTests
{
    private readonly Mock<IClock> _clock = new();
    private readonly Mock<ILoaContext> _loas = new();
    private DomainLoa _added;

    public LoaLateTests()
    {
        _loas.Setup(x => x.Get(It.IsAny<Func<DomainLoa, bool>>())).Returns(Enumerable.Empty<DomainLoa>());
        _loas.Setup(x => x.Add(It.IsAny<DomainLoa>())).Callback<DomainLoa>(loa => _added = loa).Returns(Task.CompletedTask);
    }

    private async Task<bool> StoredLate(DateTime ukNow, DateTime startUtc, bool clientLate)
    {
        _clock.Setup(x => x.UkNow()).Returns(ukNow);
        await new LoaService(_loas.Object, _clock.Object).Add(
            new CreateLoaRequest
            {
                Reason = "Away",
                Start = startUtc,
                End = startUtc.AddDays(1),
                Late = clientLate
            },
            "recipient",
            "Away"
        );
        return _added.Late;
    }

    [Theory]
    [InlineData("2026-12-16T12:00:00", "2026-12-16T00:00:00Z", false, true)]
    [InlineData("2026-12-19T19:00:00", "2026-12-19T00:00:00Z", false, true)]
    [InlineData("2026-12-16T11:59:00", "2026-12-16T00:00:00Z", true, false)]
    [InlineData("2026-12-17T13:00:00", "2026-12-17T00:00:00Z", true, false)]
    [InlineData("2026-12-16T13:00:00", "2026-12-23T00:00:00Z", true, false)]
    [InlineData("2026-06-17T12:30:00", "2026-06-16T23:00:00Z", false, true)]
    public async Task Late_is_decided_from_london_time_not_the_client_flag(string ukNow, string startUtc, bool clientLate, bool expected)
    {
        var start = DateTime.Parse(startUtc, null, System.Globalization.DateTimeStyles.AdjustToUniversal);

        (await StoredLate(DateTime.Parse(ukNow), start, clientLate)).Should().Be(expected);
    }
}
