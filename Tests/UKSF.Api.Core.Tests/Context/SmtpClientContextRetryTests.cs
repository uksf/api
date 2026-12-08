using System;
using System.Collections.Generic;
using System.Net.Mail;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.Extensions.Options;
using UKSF.Api.Core.Configuration;
using UKSF.Api.Core.Context;
using UKSF.Api.Core.Services;
using Xunit;

namespace UKSF.Api.Core.Tests.Context;

public class SmtpClientContextRetryTests
{
    private static IOptions<AppSettings> Settings()
    {
        return Options.Create(
            new AppSettings
            {
                Secrets = new AppSettings.SecretsConfig
                {
                    Email = new AppSettings.SecretsConfig.EmailConfig { Username = "sender@uksf.co.uk", Password = "secret" }
                }
            }
        );
    }

    private static MailMessage Message()
    {
        return new MailMessage
        {
            To = { "member@example.com" },
            Subject = "UKSF Notification",
            Body = "Hello"
        };
    }

    [Fact]
    public async Task SendEmailAsync_WhenTheFirstSendFails_RetriesOnceAndSucceeds()
    {
        var subject = new ScriptedSmtpClientContext(Settings(), new SmtpException("5.7.0 Authentication Required"));

        await subject.SendEmailAsync(Message());

        subject.Attempts.Should().Be(2);
        subject.Sent.Should().ContainSingle().Which.From.Address.Should().Be("sender@uksf.co.uk");
    }

    [Fact]
    public async Task SendEmailAsync_WhenBothSendsFail_ThrowsTheSecondFailure()
    {
        var subject = new ScriptedSmtpClientContext(Settings(), new SmtpException("first"), new SmtpException("second"));

        var act = () => subject.SendEmailAsync(Message());

        (await act.Should().ThrowAsync<SmtpException>()).WithMessage("second");
        subject.Attempts.Should().Be(2);
    }

    [Fact]
    public async Task SendEmailAsync_WhenTheFirstSendSucceeds_SendsOnce()
    {
        var subject = new ScriptedSmtpClientContext(Settings());

        await subject.SendEmailAsync(Message());

        subject.Attempts.Should().Be(1);
    }

    [Fact]
    public async Task SendEmailAsync_WhenTheFailureIsNotSmtp_DoesNotRetry()
    {
        var subject = new ScriptedSmtpClientContext(Settings(), new InvalidOperationException("bad message"));

        var act = () => subject.SendEmailAsync(Message());

        await act.Should().ThrowAsync<InvalidOperationException>();
        subject.Attempts.Should().Be(1);
    }

    private sealed class ScriptedSmtpClientContext(IOptions<AppSettings> options, params Exception[] failures)
        : SmtpClientContext(options, new VerifyMode(null, null))
    {
        private readonly Queue<Exception> _failures = new(failures);

        public int Attempts { get; private set; }
        public List<MailMessage> Sent { get; } = [];

        protected override TimeSpan RetryDelay => TimeSpan.Zero;

        protected override Task SendViaSmtpAsync(MailMessage mailMessage)
        {
            Attempts++;
            if (_failures.TryDequeue(out var failure))
            {
                throw failure;
            }

            Sent.Add(mailMessage);
            return Task.CompletedTask;
        }
    }
}
