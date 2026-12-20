using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using FluentAssertions;
using MongoDB.Bson;
using MongoDB.Driver;
using Moq;
using UKSF.Api.Core;
using UKSF.Api.Core.Context;
using UKSF.Api.Core.Models.Domain;
using UKSF.Api.Core.Services;
using UKSF.Api.Exceptions;
using UKSF.Api.Models.Request;
using UKSF.Api.Services;
using UKSF.Api.Tests.Common;
using Xunit;

namespace UKSF.Api.Tests.Services;

public partial class DocumentFolderServiceTests
{
    [Fact]
    public async Task GetFolder_WhenUserCanSeeFolderButNoDocuments_ShouldReturnFolderWithEmptyDocuments()
    {
        Given_folder_metadata_with_documents_having_different_permissions();

        _mockIDocumentPermissionsService.Setup(x => x.CanContextView(It.IsAny<DomainDocumentFolderMetadata>())).Returns(true);
        _mockIDocumentPermissionsService.Setup(x => x.CanContextView(It.IsAny<DomainDocumentMetadata>())).Returns(false);

        var result = await _subject.GetFolder("2");

        result.Should().NotBeNull();
        result.Id.Should().Be("2");
        result.Name.Should().Be("JSFAW");
        result.Documents.Should().BeEmpty();
    }

    [Fact]
    public async Task GetFolder_WithAllDocumentsHavingNoReadPermission_ShouldReturnEmptyDocumentsList()
    {
        Given_folder_metadata_with_documents_having_different_permissions();

        _mockIDocumentPermissionsService.Setup(x => x.CanContextView(It.IsAny<DomainDocumentMetadata>())).Returns(false);

        var result = await _subject.GetFolder("2");

        result.Documents.Should().BeEmpty();
        _mockIDocumentPermissionsService.Verify(x => x.CanContextView(It.IsAny<DomainDocumentMetadata>()), Times.Exactly(3));
    }

    [Fact]
    public async Task GetFolder_WithAllDocumentsHavingReadPermission_ShouldReturnAllDocuments()
    {
        Given_folder_metadata_with_documents_having_different_permissions();

        _mockIDocumentPermissionsService.Setup(x => x.CanContextView(It.IsAny<DomainDocumentMetadata>())).Returns(true);

        var result = await _subject.GetFolder("2");

        result.Documents.Should().HaveCount(3);
        result.Documents.Should().Contain(d => d.Id == "doc1");
        result.Documents.Should().Contain(d => d.Id == "doc2");
        result.Documents.Should().Contain(d => d.Id == "doc3");
    }

    [Fact]
    public async Task GetFolder_WithDocumentsAndNoReadPermission_ShouldFilterOutDocuments()
    {
        Given_folder_metadata_with_documents_having_different_permissions();

        _mockIDocumentPermissionsService.Setup(x => x.CanContextView(It.Is<DomainDocumentMetadata>(d => d.Id == "doc1"))).Returns(true);
        _mockIDocumentPermissionsService.Setup(x => x.CanContextView(It.Is<DomainDocumentMetadata>(d => d.Id == "doc2"))).Returns(false);
        _mockIDocumentPermissionsService.Setup(x => x.CanContextView(It.Is<DomainDocumentMetadata>(d => d.Id == "doc3"))).Returns(true);

        var result = await _subject.GetFolder("2");

        result.Documents.Should().HaveCount(2);
        result.Documents.Should().Contain(d => d.Id == "doc1");
        result.Documents.Should().Contain(d => d.Id == "doc3");
        result.Documents.Should().NotContain(d => d.Id == "doc2");
    }

    [Fact]
    public async Task UpdateFolder_WhenNameChanges_ShouldUpdateFullPath()
    {
        Given_folder_metadata();
        var newRequest = new CreateFolderRequest { Name = "NewFolderName", Parent = "1" };

        await _subject.UpdateFolder("2", newRequest);

        _mockIDocumentFolderMetadataContext.Verify(x => x.Update("2", It.IsAny<UpdateDefinition<DomainDocumentFolderMetadata>>()), Times.Once);
    }

    [Fact]
    public async Task UpdateFolder_WhenNameChangesToExistingPath_ShouldThrowException()
    {
        Given_folder_metadata();
        var newRequest = new CreateFolderRequest { Name = "SFSG", Parent = "1" };

        var act = async () => await _subject.UpdateFolder("2", newRequest);

        await act.Should().ThrowAsync<FolderException>().WithMessage("A folder already exists at path 'UKSF\\SFSG'");
    }

    [Fact]
    public async Task When_creating_a_folder_at_root()
    {
        _mockIDocumentFolderMetadataContext.Setup(x => x.Get()).Returns(new List<DomainDocumentFolderMetadata>());

        await _subject.CreateFolder(new CreateFolderRequest { Parent = ObjectId.Empty.ToString(), Name = "About" });

        _mockIDocumentFolderMetadataContext.Verify(x => x.Add(It.IsAny<DomainDocumentFolderMetadata>()), Times.Once());
    }

    [Fact]
    public async Task When_creating_a_folder_at_root_with_existing_name()
    {
        Given_folder_metadata();

        var act = async () => await _subject.CreateFolder(new CreateFolderRequest { Parent = ObjectId.Empty.ToString(), Name = "UKSF" });

        await act.Should().ThrowAsync<FolderException>().WithMessageAndStatusCode("A folder already exists at path 'UKSF'", 400);
    }

    [Fact]
    public async Task When_creating_a_folder_with_existing_name()
    {
        Given_folder_metadata();

        var act = async () => await _subject.CreateFolder(new CreateFolderRequest { Parent = "2", Name = "Training" });

        await act.Should().ThrowAsync<FolderException>().WithMessageAndStatusCode("A folder already exists at path 'UKSF\\JSFAW\\Training'", 400);
    }

    [Fact]
    public async Task When_creating_a_folder_with_new_name()
    {
        Given_folder_metadata();

        await _subject.CreateFolder(new CreateFolderRequest { Parent = "2", Name = "SOPs" });

        _mockIDocumentFolderMetadataContext.Verify(x => x.Add(It.IsAny<DomainDocumentFolderMetadata>()), Times.Once());
    }

    [Fact]
    public async Task When_creating_a_folder_without_permission()
    {
        Given_folder_metadata();
        _mockIDocumentPermissionsService.Setup(x => x.CanContextCollaborate(It.IsAny<DomainMetadataWithPermissions>())).Returns(false);

        var act = async () => await _subject.CreateFolder(new CreateFolderRequest { Parent = "2", Name = "SOPs" });

        await act.Should().ThrowAsync<FolderException>().WithMessageAndStatusCode("Cannot create folder", 400);
    }

    [Theory]
    [InlineData("2", "SOPs")]
    [InlineData("3", "SOPs")]
    public async Task When_creating_a_folder_with_same_name_different_parent(string parent, string name)
    {
        Given_folder_metadata();

        await _subject.CreateFolder(new CreateFolderRequest { Parent = parent, Name = name });

        _mockIDocumentFolderMetadataContext.Verify(x => x.Add(It.IsAny<DomainDocumentFolderMetadata>()), Times.Once());
    }

    [Theory]
    [InlineData("parent", "New Parent")]
    [InlineData("child", "New Child")]
    public async Task UpdateFolder_WithValidNameChange_ShouldSucceed(string parentId, string newName)
    {
        Given_folder_metadata();
        var newRequest = new CreateFolderRequest { Name = newName, Parent = "1" };

        await _subject.UpdateFolder(parentId == "parent" ? "2" : "3", newRequest);

        _mockIDocumentFolderMetadataContext.Verify(
            x => x.Update(It.IsAny<string>(), It.IsAny<UpdateDefinition<DomainDocumentFolderMetadata>>()),
            Times.AtLeastOnce()
        );
    }
}
