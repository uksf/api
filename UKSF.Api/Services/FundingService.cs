using System.Globalization;
using MongoDB.Driver;
using UKSF.Api.Core;
using UKSF.Api.Core.Configuration;
using UKSF.Api.Core.Context;
using UKSF.Api.Core.Models.Domain;
using UKSF.Api.Core.Services;
using UKSF.Api.Models.Response;

namespace UKSF.Api.Services;

public interface IFundingService
{
    Task Receive(string rawBody);
    FundingMonthResponse CurrentMonth();
}

public class FundingService(IFundingTransactionContext context, IPaypalIpnVerifier verifier, AppSettings settings, IClock clock, IUksfLogger logger)
    : IFundingService
{
    public async Task Receive(string rawBody)
    {
        Dictionary<string, string> fields;
        try
        {
            fields = PaypalIpnMessage.Parse(rawBody);
        }
        catch (Exception exception)
        {
            logger.LogWarning($"Funding IPN body could not be read: {exception.Message}");
            return;
        }

        if (!fields.TryGetValue("txn_id", out var txnId) || string.IsNullOrWhiteSpace(txnId))
        {
            logger.LogWarning("Funding IPN ignored: missing txn_id");
            return;
        }

        var funding = Funding();
        if (!funding.HasReceiver())
        {
            logger.LogWarning($"Funding IPN {txnId} ignored: receiver is not configured");
            return;
        }

        await context.EnsureTxnIndex();
        if (context.FindFirst(x => x.TxnId == txnId) is not null)
        {
            logger.LogInfo($"Funding IPN duplicate {txnId}");
            return;
        }

        if (!await Verified(rawBody, funding.Sandbox, txnId))
        {
            return;
        }

        if (!PaypalIpnMessage.ReceiverMatches(funding.Receiver, fields))
        {
            logger.LogWarning($"Funding IPN {txnId} receiver did not match");
            return;
        }

        if (!PaypalIpnMessage.TryAmount(fields, "mc_gross", out var gross))
        {
            logger.LogWarning($"Funding IPN {txnId} has no mc_gross");
            return;
        }

        PaypalIpnMessage.TryAmount(fields, "mc_fee", out var fee);
        fields.TryGetValue("mc_currency", out var currency);
        fields.TryGetValue("payment_status", out var status);
        fields.TryGetValue("payer_id", out var payerId);
        fields.TryGetValue("parent_txn_id", out var parentTxnId);
        fields.TryGetValue("payment_date", out var paymentDate);

        string londonMonth = null;
        DateTime? paidAtUtc = null;
        if (PaypalPaymentDate.TryGetLondonMonth(paymentDate, out var month, out var utc))
        {
            londonMonth = month;
            paidAtUtc = DateTime.SpecifyKind(utc, DateTimeKind.Utc);
        }
        else
        {
            logger.LogWarning($"Funding IPN {txnId} payment_date was not parsed");
        }

        if (!string.Equals(currency, "GBP", StringComparison.OrdinalIgnoreCase))
        {
            logger.LogWarning($"Funding IPN {txnId} currency {currency} is not counted");
        }

        try
        {
            await context.Add(
                new DomainFundingTransaction
                {
                    TxnId = txnId,
                    ParentTxnId = parentTxnId,
                    Status = status,
                    Currency = currency,
                    PayerId = payerId,
                    Gross = gross,
                    Fee = fee,
                    LondonMonth = londonMonth,
                    PaidAtUtc = paidAtUtc,
                    RawFields = fields
                }
            );
        }
        catch (MongoWriteException exception) when (exception.WriteError.Category == ServerErrorCategory.DuplicateKey)
        {
            logger.LogInfo($"Funding IPN duplicate {txnId}");
        }
    }

    public FundingMonthResponse CurrentMonth()
    {
        var funding = Funding();
        var london = clock.UkNow();
        var month = london.ToString("yyyy-MM", CultureInfo.InvariantCulture);
        var counted = context.Get().Where(x => x.LondonMonth == month && PaypalIpnMessage.Counts(x.Status, x.Currency)).ToList();
        var raisedPence = ToPence(counted.Sum(x => x.Gross - x.Fee));
        var targetPence = funding.TargetPence();
        return new FundingMonthResponse
        {
            RaisedPence = raisedPence,
            TargetPence = targetPence,
            Percentage = targetPence == 0 ? 0 : (int)Math.Round(raisedPence * 100m / targetPence, MidpointRounding.AwayFromZero),
            PayerCount = counted.Select(x => x.PayerId).Where(id => !string.IsNullOrWhiteSpace(id)).Distinct(StringComparer.Ordinal).Count(),
            DaysLeft = DateTime.DaysInMonth(london.Year, london.Month) - london.Day + 1,
            MonthName = london.ToString("MMMM", CultureInfo.InvariantCulture),
            DonateUrl = funding.DonateUrl ?? ""
        };
    }

    private async Task<bool> Verified(string rawBody, bool sandbox, string txnId)
    {
        try
        {
            if (await verifier.IsVerified(rawBody, sandbox))
            {
                return true;
            }
        }
        catch (Exception exception)
        {
            logger.LogError($"Funding IPN verification failed for {txnId}", exception);
            return false;
        }

        logger.LogWarning($"Funding IPN {txnId} was not verified");
        return false;
    }

    private AppSettings.FundingConfig Funding()
    {
        return settings.Funding ?? new AppSettings.FundingConfig();
    }

    private static int ToPence(decimal pounds)
    {
        return (int)Math.Round(pounds * 100m, MidpointRounding.AwayFromZero);
    }
}
