using System;
using System.IO;
using System.Linq;
using FluentAssertions;
using Moq;
using UKSF.Api.Backups.Services;
using UKSF.Api.Core.Exceptions;
using Xunit;
using static UKSF.Api.Backups.Tests.BackupPathFixture;

namespace UKSF.Api.Backups.Tests.Services;

public class FileTreeServiceTests
{
    private readonly Mock<IFileSystemProvider> _mockFileSystemProvider = new();
    private readonly FileTreeService _subject;

    public FileTreeServiceTests()
    {
        _mockFileSystemProvider.Setup(x => x.GetDirectories(It.IsAny<string>())).Returns([]);
        _mockFileSystemProvider.Setup(x => x.GetFiles(It.IsAny<string>())).Returns([]);
        _subject = new FileTreeService(_mockFileSystemProvider.Object);
    }

    [WindowsFact]
    public void Roots_are_the_ready_drives_sorted()
    {
        _mockFileSystemProvider.Setup(x => x.GetDrives()).Returns([@"E:\", @"C:\", @"D:\"]);

        var result = _subject.GetRoots().ToList();

        result.Select(x => x.Path).Should().ContainInOrder(@"C:\", @"D:\", @"E:\");
        result.Should().OnlyContain(x => x.IsDirectory && x.HasChildren);
    }

    [Fact]
    public void Children_list_directories_before_files_each_sorted()
    {
        var server = PathOf("Server");
        _mockFileSystemProvider.Setup(x => x.DirectoryExists(server)).Returns(true);
        _mockFileSystemProvider.Setup(x => x.GetDirectories(server)).Returns([PathOf("Server", "Teamspeak"), PathOf("Server", "Arma")]);
        _mockFileSystemProvider.Setup(x => x.GetFiles(server)).Returns([PathOf("Server", "notes.txt"), PathOf("Server", "deets.txt")]);

        var result = _subject.GetChildren(server + "/").ToList();

        result.Select(x => x.Name).Should().ContainInOrder("Arma", "Teamspeak", "deets.txt", "notes.txt");
        result.Take(2).Should().OnlyContain(x => x.IsDirectory);
        result.Skip(2).Should().OnlyContain(x => !x.IsDirectory && !x.HasChildren);
    }

    [Fact]
    public void An_empty_directory_reports_no_children()
    {
        var server = PathOf("Server");
        _mockFileSystemProvider.Setup(x => x.DirectoryExists(server)).Returns(true);
        _mockFileSystemProvider.Setup(x => x.GetDirectories(server)).Returns([PathOf("Server", "Empty")]);

        var result = _subject.GetChildren(server).ToList();

        result.Should().ContainSingle().Which.HasChildren.Should().BeFalse();
    }

    [Fact]
    public void A_directory_that_denies_access_is_listed_as_empty_rather_than_failing()
    {
        var server = PathOf("Server");
        _mockFileSystemProvider.Setup(x => x.DirectoryExists(server)).Returns(true);
        _mockFileSystemProvider.Setup(x => x.GetDirectories(server)).Throws<UnauthorizedAccessException>();
        _mockFileSystemProvider.Setup(x => x.GetFiles(server)).Throws<UnauthorizedAccessException>();

        _subject.GetChildren(server).Should().BeEmpty();
    }

    [Fact]
    public void A_broken_junction_among_the_children_does_not_take_out_the_listing()
    {
        var release = PathOf("Server", "Arma", "Environments", "Release");
        var contact = PathOf("Server", "Arma", "Environments", "Release", "Contact");
        var keys = PathOf("Server", "Arma", "Environments", "Release", "Keys");
        _mockFileSystemProvider.Setup(x => x.DirectoryExists(release)).Returns(true);
        _mockFileSystemProvider.Setup(x => x.GetDirectories(release)).Returns([contact, keys]);
        _mockFileSystemProvider.Setup(x => x.GetDirectories(contact)).Throws(new DirectoryNotFoundException($"Could not find a part of the path '{contact}'."));
        _mockFileSystemProvider.Setup(x => x.GetFiles(contact)).Throws(new DirectoryNotFoundException($"Could not find a part of the path '{contact}'."));

        var result = _subject.GetChildren(release).ToList();

        result.Select(x => x.Name).Should().ContainInOrder("Contact", "Keys");
        result.Single(x => x.Name == "Contact").HasChildren.Should().BeFalse();
    }

    [Fact]
    public void An_unknown_directory_is_a_not_found()
    {
        _mockFileSystemProvider.Setup(x => x.DirectoryExists(It.IsAny<string>())).Returns(false);

        var act = () => _subject.GetChildren(PathOf("Nope")).ToList();

        act.Should().Throw<UksfException>().Which.StatusCode.Should().Be(404);
    }
}
