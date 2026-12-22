using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FluentAssertions;
using Moq;
using UKSF.Api.Backups.Models;
using UKSF.Api.Backups.Services;
using Xunit;
using static UKSF.Api.Backups.Tests.BackupPathFixture;

namespace UKSF.Api.Backups.Tests.Services;

public class BackupFileWalkerTests
{
    private readonly Mock<IFileSystemProvider> _mockFileSystemProvider = new();
    private readonly BackupFileWalker _subject;

    public BackupFileWalkerTests()
    {
        _mockFileSystemProvider.Setup(x => x.GetDirectories(It.IsAny<string>())).Returns([]);
        _mockFileSystemProvider.Setup(x => x.GetFiles(It.IsAny<string>())).Returns([]);
        _mockFileSystemProvider.Setup(x => x.DirectoryExists(It.IsAny<string>())).Returns(true);
        _mockFileSystemProvider.Setup(x => x.FileExists(It.IsAny<string>())).Returns(true);

        _subject = new BackupFileWalker(_mockFileSystemProvider.Object);
    }

    private void GivenTree(string path, IEnumerable<string> directories, IEnumerable<string> files)
    {
        _mockFileSystemProvider.Setup(x => x.GetDirectories(path)).Returns(directories.ToList());
        _mockFileSystemProvider.Setup(x => x.GetFiles(path)).Returns(files.ToList());
    }

    [Fact]
    public void A_folder_is_walked_recursively_and_named_under_files()
    {
        GivenTree(PathOf("Server", "Nginx"), [PathOf("Server", "Nginx", "conf")], [PathOf("Server", "Nginx", "nginx.exe")]);
        GivenTree(PathOf("Server", "Nginx", "conf"), [], [PathOf("Server", "Nginx", "conf", "nginx.conf")]);

        var result = _subject.Walk([new DomainBackupEntry { Path = PathOf("Server", "Nginx"), EntryType = BackupEntryType.Folder }]);

        result.Files.Select(x => x.EntryName)
              .Should()
              .BeEquivalentTo([EntryOf("Server", "Nginx", "nginx.exe"), EntryOf("Server", "Nginx", "conf", "nginx.conf")]);
        result.Skips.Should().BeEmpty();
    }

    [Fact]
    public void A_non_recursive_folder_takes_only_its_own_files()
    {
        GivenTree(PathOf("Server", "Nginx"), [PathOf("Server", "Nginx", "conf")], [PathOf("Server", "Nginx", "nginx.exe")]);
        GivenTree(PathOf("Server", "Nginx", "conf"), [], [PathOf("Server", "Nginx", "conf", "nginx.conf")]);

        var result = _subject.Walk(
            [
                new DomainBackupEntry
                {
                    Path = PathOf("Server", "Nginx"),
                    EntryType = BackupEntryType.Folder,
                    Recursive = false
                }
            ]
        );

        result.Files.Select(x => x.EntryName).Should().ContainSingle().Which.Should().Be(EntryOf("Server", "Nginx", "nginx.exe"));
    }

    [Fact]
    public void An_excluded_folder_is_not_descended_into()
    {
        GivenTree(PathOf("Server", "Nginx"), [PathOf("Server", "Nginx", "logs"), PathOf("Server", "Nginx", "conf")], []);
        GivenTree(PathOf("Server", "Nginx", "logs"), [], [PathOf("Server", "Nginx", "logs", "access.log")]);
        GivenTree(PathOf("Server", "Nginx", "conf"), [], [PathOf("Server", "Nginx", "conf", "nginx.conf")]);

        var result = _subject.Walk(
            [
                new DomainBackupEntry
                {
                    Path = PathOf("Server", "Nginx"),
                    EntryType = BackupEntryType.Folder,
                    Excludes = [PathOf("Server", "Nginx", "logs")]
                }
            ]
        );

        result.Files.Select(x => x.EntryName).Should().ContainSingle().Which.Should().Be(EntryOf("Server", "Nginx", "conf", "nginx.conf"));
    }

    [Fact]
    public void An_excluded_file_is_dropped_while_its_siblings_are_kept()
    {
        GivenTree(PathOf("Server", "Teamspeak"), [], [PathOf("Server", "Teamspeak", "deets.txt"), PathOf("Server", "Teamspeak", "ts3server.log")]);

        var result = _subject.Walk(
            [
                new DomainBackupEntry
                {
                    Path = PathOf("Server", "Teamspeak"),
                    EntryType = BackupEntryType.Folder,
                    Excludes = [PathOf("Server", "Teamspeak", "ts3server.log")]
                }
            ]
        );

        result.Files.Select(x => x.EntryName).Should().ContainSingle().Which.Should().Be(EntryOf("Server", "Teamspeak", "deets.txt"));
    }

    [Fact]
    public void An_exclude_nested_deeper_than_the_selection_still_applies()
    {
        GivenTree(PathOf("Server"), [PathOf("Server", "Nginx")], []);
        GivenTree(PathOf("Server", "Nginx"), [PathOf("Server", "Nginx", "logs")], []);
        GivenTree(PathOf("Server", "Nginx", "logs"), [], [PathOf("Server", "Nginx", "logs", "access.log")]);

        var result = _subject.Walk(
            [
                new DomainBackupEntry
                {
                    Path = PathOf("Server"),
                    EntryType = BackupEntryType.Folder,
                    Excludes = [PathOf("Server", "Nginx", "logs")]
                }
            ]
        );

        result.Files.Should().BeEmpty();
    }

    [WindowsFact]
    public void An_exclude_matches_a_path_the_provider_reports_differently_cased_or_slashed()
    {
        GivenTree(@"C:\Server\Nginx", [@"c:\SERVER\nginx\Logs\"], [@"C:\Server\Nginx\nginx.exe"]);
        GivenTree(@"c:\SERVER\nginx\Logs\", [], [@"c:\SERVER\nginx\Logs\access.log"]);

        var result = _subject.Walk(
            [
                new DomainBackupEntry
                {
                    Path = @"C:\Server\Nginx",
                    EntryType = BackupEntryType.Folder,
                    Excludes = [@"C:\Server\Nginx\logs"]
                }
            ]
        );

        result.Files.Select(x => x.EntryName).Should().ContainSingle().Which.Should().Be("files/C/Server/Nginx/nginx.exe");
    }

    [Fact]
    public void A_single_file_entry_is_taken_on_its_own()
    {
        var result = _subject.Walk([new DomainBackupEntry { Path = PathOf("Server", "UKSF.Api", "appsettings.json"), EntryType = BackupEntryType.File }]);

        result.Files.Select(x => x.EntryName).Should().ContainSingle().Which.Should().Be(EntryOf("Server", "UKSF.Api", "appsettings.json"));
    }

    [Fact]
    public void A_disabled_entry_is_ignored()
    {
        GivenTree(PathOf("Server", "Nginx"), [], [PathOf("Server", "Nginx", "nginx.exe")]);

        var result = _subject.Walk(
            [
                new DomainBackupEntry
                {
                    Path = PathOf("Server", "Nginx"),
                    EntryType = BackupEntryType.Folder,
                    Enabled = false
                }
            ]
        );

        result.Files.Should().BeEmpty();
    }

    [Fact]
    public void A_source_that_vanished_since_selection_is_skipped_not_thrown()
    {
        _mockFileSystemProvider.Setup(x => x.DirectoryExists(PathOf("Server", "Gone"))).Returns(false);
        _mockFileSystemProvider.Setup(x => x.FileExists(PathOf("Server", "gone.json"))).Returns(false);

        var result = _subject.Walk(
            [
                new DomainBackupEntry { Path = PathOf("Server", "Gone"), EntryType = BackupEntryType.Folder },
                new DomainBackupEntry { Path = PathOf("Server", "gone.json"), EntryType = BackupEntryType.File }
            ]
        );

        result.Files.Should().BeEmpty();
        result.Skips.Should().HaveCount(2);
        result.Skips.Should().OnlyContain(x => x.Reason.Contains("no longer exists"));
    }

    [Fact]
    public void A_directory_that_denies_access_is_recorded_as_a_skip_and_the_walk_continues()
    {
        GivenTree(PathOf("Server"), [PathOf("Server", "Locked"), PathOf("Server", "Open")], []);
        _mockFileSystemProvider.Setup(x => x.GetFiles(PathOf("Server", "Locked"))).Throws(new UnauthorizedAccessException("Access to the path is denied"));
        GivenTree(PathOf("Server", "Open"), [], [PathOf("Server", "Open", "keep.txt")]);

        var result = _subject.Walk([new DomainBackupEntry { Path = PathOf("Server"), EntryType = BackupEntryType.Folder }]);

        result.Files.Select(x => x.EntryName).Should().ContainSingle().Which.Should().Be(EntryOf("Server", "Open", "keep.txt"));
        result.Skips.Should().ContainSingle().Which.Path.Should().Be(PathOf("Server", "Locked"));
    }

    [Fact]
    public void The_same_file_reached_twice_is_only_taken_once()
    {
        GivenTree(PathOf("Server", "Nginx"), [], [PathOf("Server", "Nginx", "nginx.exe")]);

        var result = _subject.Walk(
            [
                new DomainBackupEntry { Path = PathOf("Server", "Nginx"), EntryType = BackupEntryType.Folder },
                new DomainBackupEntry { Path = PathOf("Server", "Nginx", "nginx.exe"), EntryType = BackupEntryType.File }
            ]
        );

        result.Files.Should().ContainSingle();
    }

    [Fact]
    public void A_locked_directory_listing_does_not_stop_files_already_found()
    {
        GivenTree(PathOf("Server"), [], [PathOf("Server", "keep.txt")]);
        _mockFileSystemProvider.Setup(x => x.GetDirectories(PathOf("Server"))).Throws(new IOException("The device is not ready"));

        var result = _subject.Walk([new DomainBackupEntry { Path = PathOf("Server"), EntryType = BackupEntryType.Folder }]);

        result.Files.Should().ContainSingle();
        result.Skips.Should().ContainSingle().Which.Reason.Should().Contain("device is not ready");
    }
}
