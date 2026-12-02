using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using Moq;
using UKSF.Api.Backups.Models;
using UKSF.Api.Backups.Services;
using UKSF.Api.Core.Exceptions;
using Xunit;

namespace UKSF.Api.Backups.Tests.Services;

public class BackupRunnerFtpTests
{
    private readonly BackupRunnerHarness _harness = new();

    public BackupRunnerFtpTests()
    {
        _harness.MockFtpBackupClient.Setup(x => x.IsConfigured).Returns(true);
        _harness.MockFtpBackupClient.Setup(x => x.Upload(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((string _, string name, CancellationToken _) => $"/uksf-backups/{name}");
    }

    [Fact]
    public async Task A_configured_ftp_destination_gets_the_archive_and_is_pruned()
    {
        var run = await _harness.Subject.Run();

        run.State.Should().Be(BackupRunState.Success);
        run.FtpPath.Should().Be("/uksf-backups/uksf-backup-20260802-030000.zip.enc");
        run.DriveFileId.Should().Be("drive-id");
        _harness.MockRetentionService.Verify(x => x.PruneFtp(It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task An_unconfigured_ftp_destination_is_skipped_without_failing_the_run()
    {
        _harness.MockFtpBackupClient.Setup(x => x.IsConfigured).Returns(false);

        var run = await _harness.Subject.Run();

        run.State.Should().Be(BackupRunState.Success);
        run.FtpPath.Should().BeNull();
        _harness.MockFtpBackupClient.Verify(x => x.Upload(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task A_drive_failure_still_uploads_to_ftp_then_fails_the_run_naming_drive()
    {
        _harness.MockGoogleDriveClient.Setup(x => x.Upload(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
                .ThrowsAsync(new UksfException("quota exceeded", 500));

        var act = () => _harness.Subject.Run();

        (await act.Should().ThrowAsync<UksfException>()).Which.Message.Should().Be("Drive: quota exceeded");
        _harness.Runs[0].State.Should().Be(BackupRunState.Failed);
        _harness.Runs[0].FtpPath.Should().Be("/uksf-backups/uksf-backup-20260802-030000.zip.enc");
        _harness.MockAlertService.Verify(x => x.Alert(It.Is<string>(y => y.Contains("Drive: quota exceeded"))), Times.Once);
    }

    [Fact]
    public async Task Both_destinations_failing_reports_both()
    {
        _harness.MockGoogleDriveClient.Setup(x => x.Upload(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
                .ThrowsAsync(new UksfException("quota exceeded", 500));
        _harness.MockFtpBackupClient.Setup(x => x.Upload(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
                .ThrowsAsync(new UksfException("530 login refused", 500));

        var act = () => _harness.Subject.Run();

        (await act.Should().ThrowAsync<UksfException>()).Which.Message.Should().Be("Drive: quota exceeded; FTP: 530 login refused");
    }
}
