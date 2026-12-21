using System.Collections.Generic;
using System.Linq;
using FluentAssertions;
using Moq;
using UKSF.Api.Backups.Models;
using UKSF.Api.Backups.Services;
using Xunit;
using static UKSF.Api.Backups.Tests.BackupPathFixture;

namespace UKSF.Api.Backups.Tests.Services;

public class BackupFileWalkerPatternTests
{
    private readonly Mock<IFileSystemProvider> _mockFileSystemProvider = new();
    private readonly BackupFileWalker _subject;

    public BackupFileWalkerPatternTests()
    {
        _mockFileSystemProvider.Setup(x => x.GetDirectories(It.IsAny<string>())).Returns([]);
        _mockFileSystemProvider.Setup(x => x.GetFiles(It.IsAny<string>())).Returns([]);
        _mockFileSystemProvider.Setup(x => x.DirectoryExists(It.IsAny<string>())).Returns(true);
        _mockFileSystemProvider.Setup(x => x.FileExists(It.IsAny<string>())).Returns(true);

        GivenTree(
            PathOf("Server", "Arma", "Profiles"),
            [
                PathOf("Server", "Arma", "Profiles", "Main"),
                PathOf("Server", "Arma", "Profiles", "DevRun_173767a6"),
                PathOf("Server", "Arma", "Profiles", "OLD USERS BACKUP")
            ],
            []
        );
        GivenTree(
            PathOf("Server", "Arma", "Profiles", "Main"),
            [PathOf("Server", "Arma", "Profiles", "Main", "Users")],
            [PathOf("Server", "Arma", "Profiles", "Main", "mpStatistics_9240.log")]
        );
        GivenTree(PathOf("Server", "Arma", "Profiles", "Main", "Users"), [PathOf("Server", "Arma", "Profiles", "Main", "Users", "Main")], []);
        GivenTree(
            PathOf("Server", "Arma", "Profiles", "Main", "Users", "Main"),
            [],
            [
                PathOf("Server", "Arma", "Profiles", "Main", "Users", "Main", "Main.Arma3Profile"),
                PathOf("Server", "Arma", "Profiles", "Main", "Users", "Main", "Main.vars.Arma3Profile"),
                PathOf("Server", "Arma", "Profiles", "Main", "Users", "Main", "arma3server_x64_2026-07-30.rpt")
            ]
        );
        GivenTree(PathOf("Server", "Arma", "Profiles", "DevRun_173767a6"), [], [PathOf("Server", "Arma", "Profiles", "DevRun_173767a6", "uksfe.Arma3Profile")]);
        GivenTree(PathOf("Server", "Arma", "Profiles", "OLD USERS BACKUP"), [], [PathOf("Server", "Arma", "Profiles", "OLD USERS BACKUP", "Dev.Arma3Profile")]);

        _subject = new BackupFileWalker(_mockFileSystemProvider.Object);
    }

    private void GivenTree(string path, IEnumerable<string> directories, IEnumerable<string> files)
    {
        _mockFileSystemProvider.Setup(x => x.GetDirectories(path)).Returns(directories.ToList());
        _mockFileSystemProvider.Setup(x => x.GetFiles(path)).Returns(files.ToList());
    }

    private static DomainBackupEntry Profiles(List<string> patterns, List<string> excludes = null)
    {
        return new DomainBackupEntry
        {
            Path = PathOf("Server", "Arma", "Profiles"),
            EntryType = BackupEntryType.Folder,
            IncludePatterns = patterns,
            Excludes = excludes ?? []
        };
    }

    [Fact]
    public void Only_files_matching_a_pattern_are_taken()
    {
        var result = _subject.Walk([Profiles(["*.Arma3Profile", "*.vars.*"])]);

        result.Files.Select(x => x.SourcePath)
              .Should()
              .BeEquivalentTo(
                  [
                      PathOf("Server", "Arma", "Profiles", "Main", "Users", "Main", "Main.Arma3Profile"),
                      PathOf("Server", "Arma", "Profiles", "Main", "Users", "Main", "Main.vars.Arma3Profile"),
                      PathOf("Server", "Arma", "Profiles", "DevRun_173767a6", "uksfe.Arma3Profile"),
                      PathOf("Server", "Arma", "Profiles", "OLD USERS BACKUP", "Dev.Arma3Profile")
                  ]
              );
    }

    [Fact]
    public void A_profile_folder_added_later_is_picked_up_without_touching_the_selection()
    {
        GivenTree(
            PathOf("Server", "Arma", "Profiles"),
            [
                PathOf("Server", "Arma", "Profiles", "Main"),
                PathOf("Server", "Arma", "Profiles", "DevRun_173767a6"),
                PathOf("Server", "Arma", "Profiles", "OLD USERS BACKUP"),
                PathOf("Server", "Arma", "Profiles", "Quinary")
            ],
            []
        );
        GivenTree(PathOf("Server", "Arma", "Profiles", "Quinary"), [], [PathOf("Server", "Arma", "Profiles", "Quinary", "Quinary.vars.Arma3Profile")]);

        var result = _subject.Walk([Profiles(["*.Arma3Profile", "*.vars.*"])]);

        result.Files.Select(x => x.SourcePath).Should().Contain(PathOf("Server", "Arma", "Profiles", "Quinary", "Quinary.vars.Arma3Profile"));
    }

    [Fact]
    public void A_name_pattern_exclude_prunes_folders_at_any_depth()
    {
        var result = _subject.Walk([Profiles(["*.Arma3Profile", "*.vars.*"], ["DevRun_*"])]);

        result.Files.Select(x => x.SourcePath).Should().NotContain(x => x.Contains("DevRun_"));
        result.Files.Should().HaveCount(3);
    }

    [Fact]
    public void A_path_exclude_still_works_alongside_patterns()
    {
        var result = _subject.Walk([Profiles(["*.Arma3Profile"], [PathOf("Server", "Arma", "Profiles", "OLD USERS BACKUP")])]);

        result.Files.Select(x => x.SourcePath).Should().NotContain(x => x.Contains("OLD USERS"));
    }

    [Fact]
    public void No_patterns_means_everything_as_before()
    {
        var result = _subject.Walk([Profiles([])]);

        result.Files.Should().HaveCount(6);
    }
}
