using System.Globalization;
using System.Text.RegularExpressions;
using MongoDB.Driver;
using UKSF.Api.Core;
using UKSF.Api.Core.Configuration;
using UKSF.Api.Core.Context;
using UKSF.Api.Core.Exceptions;
using UKSF.Api.Core.Models.Domain;
using UKSF.Api.Core.Services;
using UKSF.Api.Models.Response;

namespace UKSF.Api.Services;

public enum FundingIpnOutcome
{
    Stored,
    Ignored,
    Duplicate,
    Transient
}

public interface IFundingService
{
    Task<FundingIpnOutcome> Receive(string rawBody);
    FundingMonthResponse CurrentMonth();
}

public class FundingService(
    IFundingTransactionContext context,
    IPaypalIpnVerifier verifier,
    IFundingIndexes indexes,
    AppSettings settings,
    IClock clock,
    IUksfLogger logger
) : IFundingService
{
    public const int MaxBodyBytes = 16 * 1024;
    public const string ParentPayerMissing = "Funding IPN payer was not found on the parent";
    private static readonly Regex TxnIdPattern = new("^[A-Z0-9]{17}$", RegexOptions.CultureInvariant);

    public async Task<FundingIpnOutcome> Receive(string rawBody)
    {
        if (!await indexes.EnsureAsync())
        {
            return FundingIpnOutcome.Transient;
        }

        if (string.IsNullOrEmpty(rawBody) || rawBody.Length > MaxBodyBytes)
        {
            logger.LogWarning(rawBody is { Length: > MaxBodyBytes } ? "Funding IPN rejected: body too large" : "Funding IPN rejected: txn_id was not valid");
            return FundingIpnOutcome.Ignored;
        }

        Dictionary<string, string> fields;
        try
        {
            fields = PaypalIpnMessage.Parse(rawBody);
        }
        catch (Exception)
        {
            logger.LogWarning("Funding IPN body could not be read");
            return FundingIpnOutcome.Ignored;
        }

        if (!fields.TryGetValue("txn_id", out var txnId) || !TxnIdPattern.IsMatch(txnId))
        {
            logger.LogWarning("Funding IPN rejected: txn_id was not valid");
            return FundingIpnOutcome.Ignored;
        }

        var funding = Funding();
        if (!funding.HasReceiver())
        {
            logger.LogWarning("Funding IPN ignored: receiver is not configured");
            return FundingIpnOutcome.Ignored;
        }

        if (!PaypalIpnMessage.ReceiverMatches(funding.Receiver, fields))
        {
            logger.LogWarning("Funding IPN receiver did not match");
            return FundingIpnOutcome.Ignored;
        }

        var verification = await Verify(rawBody, funding.Sandbox, txnId);
        if (verification == PaypalIpnVerification.Invalid)
        {
            return FundingIpnOutcome.Ignored;
        }

        if (verification != PaypalIpnVerification.Verified)
        {
            return FundingIpnOutcome.Transient;
        }

        if (!PaypalIpnMessage.TryAmount(fields, "mc_gross", out var gross))
        {
            logger.LogWarning("Funding IPN rejected: mc_gross was not a number");
            return FundingIpnOutcome.Ignored;
        }

        fields.TryGetValue("payment_status", out var status);
        var feeAbsent = !fields.ContainsKey("mc_fee");
        decimal fee = 0;
        if (!feeAbsent && !PaypalIpnMessage.TryAmount(fields, "mc_fee", out fee))
        {
            logger.LogWarning("Funding IPN rejected: mc_fee was not a number");
            return FundingIpnOutcome.Ignored;
        }

        if (RefundOrReversal(status) && (feeAbsent || fee > 0))
        {
            logger.LogWarning($"Funding IPN {txnId} refund fee was absent or positive");
        }

        fields.TryGetValue("mc_currency", out var currency);
        fields.TryGetValue("payer_id", out var payerId);
        fields.TryGetValue("parent_txn_id", out var parentTxnId);
        fields.TryGetValue("payment_date", out var paymentDate);
        var storedPayerId = await PayerFor(status, payerId, parentTxnId);
        if (!PaypalPaymentDate.TryGetLondonMonth(paymentDate, out var londonMonth, out var paidAt))
        {
            logger.LogWarning($"Funding IPN {txnId} payment_date was not parsed; counted at received time");
            paidAt = DateTime.SpecifyKind(clock.UtcNow(), DateTimeKind.Utc);
            londonMonth = PaypalPaymentDate.LondonMonth(paidAt);
        }

        if (!string.Equals(currency, "GBP", StringComparison.OrdinalIgnoreCase))
        {
            logger.LogWarning("Funding IPN currency is not counted");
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
                    PayerId = storedPayerId,
                    Gross = gross,
                    Fee = fee,
                    LondonMonth = londonMonth,
                    PaidAtUtc = DateTime.SpecifyKind(paidAt, DateTimeKind.Utc)
                }
            );
            return FundingIpnOutcome.Stored;
        }
        catch (MongoWriteException exception) when (exception.WriteError.Category == ServerErrorCategory.DuplicateKey)
        {
            logger.LogInfo($"Funding IPN duplicate {txnId}");
            return FundingIpnOutcome.Duplicate;
        }
        catch (MongoException)
        {
            logger.LogError("Funding IPN store failed");
            return FundingIpnOutcome.Transient;
        }
    }

    public FundingMonthResponse CurrentMonth()
    {
        var funding = Funding();
        if (!funding.HasReceiver())
        {
            throw new NotFoundException("Funding is not configured");
        }

        var london = clock.UkNow();
        var month = london.ToString("yyyy-MM", CultureInfo.InvariantCulture);
        List<DomainFundingTransaction> counted;
        try
        {
            counted = context.GetForMonth(month).Where(x => PaypalIpnMessage.Counts(x.Status, x.Currency)).ToList();
        }
        catch (Exception)
        {
            logger.LogError("Funding month could not be read");
            throw new UksfException("Funding month could not be read", StatusCodes.Status503ServiceUnavailable);
        }

        var raisedPence = ToPence(counted.Sum(x => x.Gross - x.Fee));
        var targetPence = funding.TargetPence();
        return new FundingMonthResponse
        {
            RaisedPence = raisedPence,
            TargetPence = targetPence,
            Percentage = targetPence == 0 ? 0 : (int)Math.Round(raisedPence * 100m / targetPence, MidpointRounding.AwayFromZero),
            PayerCount = PayersWithPositiveNet(counted),
            DaysLeft = DateTime.DaysInMonth(london.Year, london.Month) - london.Day + 1,
            MonthName = london.ToString("MMMM", CultureInfo.InvariantCulture),
            DonateUrl = funding.DonateUrl ?? ""
        };
    }

    private async Task<PaypalIpnVerification> Verify(string rawBody, bool sandbox, string txnId)
    {
        try
        {
            var result = await verifier.Verify(rawBody, sandbox);
            if (result == PaypalIpnVerification.Invalid)
            {
                logger.LogWarning($"Funding IPN {txnId} was not verified");
            }
            else if (result == PaypalIpnVerification.Unavailable)
            {
                logger.LogWarning($"Funding IPN {txnId} verification was unavailable");
            }

            return result;
        }
        catch (Exception)
        {
            logger.LogError($"Funding IPN verification failed for {txnId}");
            return PaypalIpnVerification.Unavailable;
        }
    }

    private AppSettings.FundingConfig Funding()
    {
        return settings.Funding ?? new AppSettings.FundingConfig();
    }

    private async Task<string> PayerFor(string status, string payerId, string parentTxnId)
    {
        if (!string.IsNullOrWhiteSpace(payerId))
        {
            return FundingPayerHash.Of(FundingPayerHash.Key(settings), payerId);
        }

        if (!CopiesParentPayer(status) || string.IsNullOrWhiteSpace(parentTxnId))
        {
            return null;
        }

        var parent = context.FindFirst(x => x.TxnId == parentTxnId);
        if (string.IsNullOrWhiteSpace(parent?.PayerId))
        {
            logger.LogWarning(ParentPayerMissing);
            return null;
        }

        return parent.PayerId;
    }

    private static bool RefundOrReversal(string status)
    {
        return status is not null &&
               (status.Equals("Refunded", StringComparison.OrdinalIgnoreCase) || status.Equals("Reversed", StringComparison.OrdinalIgnoreCase));
    }

    private static bool CopiesParentPayer(string status)
    {
        return status is not null &&
               (status.Equals("Refunded", StringComparison.OrdinalIgnoreCase) ||
                status.Equals("Reversed", StringComparison.OrdinalIgnoreCase) ||
                status.Equals("Canceled_Reversal", StringComparison.OrdinalIgnoreCase));
    }

    private static int PayersWithPositiveNet(IEnumerable<DomainFundingTransaction> counted)
    {
        return counted.GroupBy(x => x.PayerId, StringComparer.Ordinal)
                      .Count(group => !string.IsNullOrWhiteSpace(group.Key) && group.Sum(x => x.Gross - x.Fee) > 0);
    }

    private static int ToPence(decimal pounds)
    {
        return (int)Math.Round(pounds * 100m, MidpointRounding.AwayFromZero);
    }
}
