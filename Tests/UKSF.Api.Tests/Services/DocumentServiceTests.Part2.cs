using System;
using System.Linq.Expressions;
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

public partial class DocumentServiceTests
{
    [Fact]
    public async Task UpdateDocument_WhenUserHasDocumentCollaboratorPermissionsButNotFolderPermissions_ShouldAllowUpdate()
    {
        Given_folder_metadata();

        _mockIDocumentPermissionsService.Setup(x => x.CanContextView(It.Is<DomainDocumentFolderMetadata>(f => f.Id == "2"))).Returns(true);
        _mockIDocumentPermissionsService.Setup(x => x.CanContextCollaborate(It.Is<DomainDocumentFolderMetadata>(f => f.Id == "2"))).Returns(false);

        _mockIDocumentPermissionsService.Setup(x => x.CanContextView(It.Is<DomainDocumentMetadata>(d => d.Id == "1"))).Returns(true);
        _mockIDocumentPermissionsService.Setup(x => x.CanContextCollaborate(It.Is<DomainDocumentMetadata>(d => d.Id == "1"))).Returns(true);

        var updateRequest = new CreateDocumentRequest { Name = "UpdatedDocument.json" };

        var result = await _subject.UpdateDocument("2", "1", updateRequest);

        result.Should().NotBeNull();
        _mockIDocumentMetadataContext.Verify(
            x => x.FindAndUpdate(It.IsAny<Expression<Func<DomainDocumentFolderMetadata, bool>>>(), It.IsAny<UpdateDefinition<DomainDocumentFolderMetadata>>()),
            Times.Once
        );
    }

    [Fact]
    public async Task DeleteDocument_WhenUserHasDocumentCollaboratorPermissionsButNotFolderPermissions_ShouldAllowDelete()
    {
        Given_folder_metadata();
        _mockIFileContext.Setup(x => x.Exists("1.json")).Returns(true);

        _mockIDocumentPermissionsService.Setup(x => x.CanContextView(It.Is<DomainDocumentFolderMetadata>(f => f.Id == "2"))).Returns(true);
        _mockIDocumentPermissionsService.Setup(x => x.CanContextCollaborate(It.Is<DomainDocumentFolderMetadata>(f => f.Id == "2"))).Returns(false);

        _mockIDocumentPermissionsService.Setup(x => x.CanContextView(It.Is<DomainDocumentMetadata>(d => d.Id == "1"))).Returns(true);
        _mockIDocumentPermissionsService.Setup(x => x.CanContextCollaborate(It.Is<DomainDocumentMetadata>(d => d.Id == "1"))).Returns(true);

        await _subject.DeleteDocument("2", "1");

        _mockIDocumentMetadataContext.Verify(x => x.Update("2", It.IsAny<UpdateDefinition<DomainDocumentFolderMetadata>>()), Times.Once);
    }

    [Fact]
    public async Task UpdateDocument_WhenUserLacksPermissionsOnBothFolderAndDocument_ShouldThrowException()
    {
        Given_folder_metadata();

        _mockIDocumentPermissionsService.Setup(x => x.CanContextView(It.Is<DomainDocumentFolderMetadata>(f => f.Id == "2"))).Returns(true);
        _mockIDocumentPermissionsService.Setup(x => x.CanContextCollaborate(It.Is<DomainDocumentFolderMetadata>(f => f.Id == "2"))).Returns(false);

        _mockIDocumentPermissionsService.Setup(x => x.CanContextView(It.Is<DomainDocumentMetadata>(d => d.Id == "1"))).Returns(true);
        _mockIDocumentPermissionsService.Setup(x => x.CanContextCollaborate(It.Is<DomainDocumentMetadata>(d => d.Id == "1"))).Returns(false);

        var updateRequest = new CreateDocumentRequest { Name = "UpdatedDocument.json" };

        var act = async () => await _subject.UpdateDocument("2", "1", updateRequest);
        await act.Should().ThrowAsync<FolderException>().WithMessage("Cannot edit documents in this folder 'JSFAW'");
    }

    [Fact]
    public async Task DeleteDocument_WhenUserLacksPermissionsOnBothFolderAndDocument_ShouldThrowException()
    {
        Given_folder_metadata();

        _mockIDocumentPermissionsService.Setup(x => x.CanContextView(It.Is<DomainDocumentFolderMetadata>(f => f.Id == "2"))).Returns(true);
        _mockIDocumentPermissionsService.Setup(x => x.CanContextCollaborate(It.Is<DomainDocumentFolderMetadata>(f => f.Id == "2"))).Returns(false);

        _mockIDocumentPermissionsService.Setup(x => x.CanContextView(It.Is<DomainDocumentMetadata>(d => d.Id == "1"))).Returns(true);
        _mockIDocumentPermissionsService.Setup(x => x.CanContextCollaborate(It.Is<DomainDocumentMetadata>(d => d.Id == "1"))).Returns(false);

        var act = async () => await _subject.DeleteDocument("2", "1");
        await act.Should().ThrowAsync<FolderException>().WithMessage("Cannot delete documents from this folder 'JSFAW'");
    }

    [Fact]
    public async Task UpdateDocumentContent_WhenUserLacksPermissionsOnBothFolderAndDocument_ShouldThrowException()
    {
        Given_folder_metadata();

        _mockIDocumentPermissionsService.Setup(x => x.CanContextView(It.Is<DomainDocumentFolderMetadata>(f => f.Id == "2"))).Returns(true);
        _mockIDocumentPermissionsService.Setup(x => x.CanContextCollaborate(It.Is<DomainDocumentFolderMetadata>(f => f.Id == "2"))).Returns(false);

        _mockIDocumentPermissionsService.Setup(x => x.CanContextView(It.Is<DomainDocumentMetadata>(d => d.Id == "1"))).Returns(true);
        _mockIDocumentPermissionsService.Setup(x => x.CanContextCollaborate(It.Is<DomainDocumentMetadata>(d => d.Id == "1"))).Returns(false);

        var act = async () => await _subject.UpdateDocumentContent(
            "2",
            "1",
            new UpdateDocumentContentRequest { NewText = "New text", LastKnownUpdated = _utcNow.AddDays(-1) }
        );
        await act.Should().ThrowAsync<FolderException>().WithMessage("Cannot edit documents in this folder 'JSFAW'");
    }
}
