using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using FluentAssertions;
using Moq;
using UKSF.Api.Backups.DataContext;
using UKSF.Api.Backups.Models;
using UKSF.Api.Backups.Services;
using UKSF.Api.Core.Exceptions;
using Xunit;
using static UKSF.Api.Backups.Tests.BackupPathFixture;

namespace UKSF.Api.Backups.Tests.Services;

public class BackupSelectionEntryRulesTests
{
    private readonly Mock<IBackupEntriesContext> _mockContext = new();
    private readonly Mock<IFileSystemProvider> _mockFileSystemProvider = new();
    private readonly BackupSelectionService _subject;
    private readonly List<DomainBackupEntry> _entries = [];

    public BackupSelectionEntryRulesTests()
    {
        _mockContext.Setup(x => x.Get()).Returns(() => _entries);
        _mockContext.Setup(x => x.Get(It.IsAny<Func<DomainBackupEntry, bool>>()))
                    .Returns((Func<DomainBackupEntry, bool> predicate) => _entries.Where(predicate));
        _mockContext.Setup(x => x.Add(It.IsAny<DomainBackupEntry>())).Callback((DomainBackupEntry entry) => _entries.Add(entry)).Returns(Task.CompletedTask);
        _mockFileSystemProvider.Setup(x => x.DirectoryExists(It.IsAny<string>())).Returns(true);
        _mockFileSystemProvider.Setup(x => x.FileExists(It.IsAny<string>())).Returns(true);

        _subject = new BackupSelectionService(_mockContext.Object, _mockFileSystemProvider.Object);
    }

    [Fact]
    public async Task Excludes_are_normalised_and_deduplicated()
    {
        var nginx = PathOf("Server", "Nginx");
        var logs = PathOf("Server", "Nginx", "logs");
        var temp = PathOf("Server", "Nginx", "temp");
        var result = await _subject.AddEntry(
            new DomainBackupEntry
            {
                Path = nginx,
                EntryType = BackupEntryType.Folder,
                Excludes = [logs.Replace('\\', '/'), logs + "/", temp]
            }
        );

        result.Excludes.Should().BeEquivalentTo([logs, temp]);
    }

    [WindowsFact]
    public async Task Excludes_are_deduplicated_case_insensitively_on_windows()
    {
        var result = await _subject.AddEntry(
            new DomainBackupEntry
            {
                Path = @"C:\Server\Nginx",
                EntryType = BackupEntryType.Folder,
                Excludes = [@"C:/Server/Nginx/logs", @"c:\server\nginx\logs\", @"C:\Server\Nginx\temp"]
            }
        );

        result.Excludes.Should().BeEquivalentTo([@"C:\Server\Nginx\logs", @"C:\Server\Nginx\temp"]);
    }

    [Fact]
    public async Task An_exclude_outside_the_selected_folder_is_rejected()
    {
        var act = () => _subject.AddEntry(
            new DomainBackupEntry
            {
                Path = PathOf("Server", "Nginx"),
                EntryType = BackupEntryType.Folder,
                Excludes = [PathOf("Server", "Teamspeak")]
            }
        );

        (await act.Should().ThrowAsync<UksfException>()).Which.Message.Should().Contain("not inside");
    }

    [Fact]
    public async Task An_exclude_equal_to_the_selected_folder_is_rejected()
    {
        var nginx = PathOf("Server", "Nginx");
        var act = () => _subject.AddEntry(
            new DomainBackupEntry
            {
                Path = nginx,
                EntryType = BackupEntryType.Folder,
                Excludes = [nginx]
            }
        );

        (await act.Should().ThrowAsync<UksfException>()).Which.StatusCode.Should().Be(400);
    }

    [Fact]
    public async Task Patterns_are_trimmed_and_deduplicated()
    {
        var result = await _subject.AddEntry(
            new DomainBackupEntry
            {
                Path = PathOf("Server", "Arma", "Profiles"),
                EntryType = BackupEntryType.Folder,
                IncludePatterns = [" *.Arma3Profile ", "*.ARMA3PROFILE", "*.vars.*", "  "]
            }
        );

        result.IncludePatterns.Should().BeEquivalentTo(["*.Arma3Profile", "*.vars.*"]);
    }

    [Fact]
    public async Task A_pattern_containing_a_path_is_rejected()
    {
        var act = () => _subject.AddEntry(
            new DomainBackupEntry
            {
                Path = PathOf("Server", "Arma", "Profiles"),
                EntryType = BackupEntryType.Folder,
                IncludePatterns = [@"Users\*.Arma3Profile"]
            }
        );

        (await act.Should().ThrowAsync<UksfException>()).Which.Message.Should().Contain("cannot contain a path");
    }

    [Fact]
    public async Task Patterns_on_a_file_entry_are_rejected()
    {
        var act = () => _subject.AddEntry(
            new DomainBackupEntry
            {
                Path = PathOf("Server", "Teamspeak", "deets.txt"),
                EntryType = BackupEntryType.File,
                IncludePatterns = ["*.txt"]
            }
        );

        (await act.Should().ThrowAsync<UksfException>()).Which.Message.Should().Contain("folder entry");
    }

    [Fact]
    public async Task A_name_pattern_exclude_is_kept_as_typed_and_not_treated_as_a_path()
    {
        var result = await _subject.AddEntry(
            new DomainBackupEntry
            {
                Path = PathOf("Server", "Arma", "Profiles"),
                EntryType = BackupEntryType.Folder,
                Excludes = ["DevRun_*"]
            }
        );

        result.Excludes.Should().ContainSingle().Which.Should().Be("DevRun_*");
    }

    [Fact]
    public async Task Excludes_on_a_file_entry_are_rejected()
    {
        var file = PathOf("Server", "UKSF.Api", "appsettings.json");
        var act = () => _subject.AddEntry(
            new DomainBackupEntry
            {
                Path = file,
                EntryType = BackupEntryType.File,
                Excludes = [file]
            }
        );

        (await act.Should().ThrowAsync<UksfException>()).Which.Message.Should().Contain("folder entry");
    }
}
