using FluentAssertions;
using MongoDB.Bson;
using Moq;
using UKSF.Api.Core;
using UKSF.Api.Core.Context;
using UKSF.Api.Core.Models.Domain;
using UKSF.Api.Core.Services;
using UKSF.Api.Services;
using Xunit;

namespace UKSF.Api.Tests.Services;

public partial class DocumentPermissionsServiceTests
{
    [Fact]
    public void GetInheritedPermissions_ShouldInheritViewersAndCollaboratorsIndependently()
    {
        var folderDId = ObjectId.GenerateNewId().ToString();
        var folderCId = ObjectId.GenerateNewId().ToString();
        var folderBId = ObjectId.GenerateNewId().ToString();
        var documentAId = ObjectId.GenerateNewId().ToString();

        var folderD = new DomainDocumentFolderMetadata
        {
            Id = folderDId,
            Parent = null,
            Permissions = new DocumentPermissions()
        };

        var folderC = new DomainDocumentFolderMetadata
        {
            Id = folderCId,
            Parent = folderDId,
            Permissions = new DocumentPermissions { Collaborators = new DocumentPermission { Rank = "Staff Sergeant" } }
        };

        var folderB = new DomainDocumentFolderMetadata
        {
            Id = folderBId,
            Parent = folderCId,
            Permissions = new DocumentPermissions { Viewers = new DocumentPermission { Rank = "Sergeant" } }
        };

        var documentA = new DomainDocumentMetadata { Id = documentAId, Folder = folderBId };

        _mockDocumentFolderMetadataContext.Setup(x => x.GetSingle(folderBId)).Returns(folderB);
        _mockDocumentFolderMetadataContext.Setup(x => x.GetSingle(folderCId)).Returns(folderC);
        _mockDocumentFolderMetadataContext.Setup(x => x.GetSingle(folderDId)).Returns(folderD);

        var result = _subject.GetInheritedPermissions(documentA);

        result.Should().NotBeNull();
        result.Viewers.Rank.Should().Be("Sergeant");
        result.Collaborators.Rank.Should().Be("Staff Sergeant");
    }

    [Fact]
    public void GetInheritedPermissions_ShouldReturnEmptyWhenNoPermissionsFoundInHierarchy()
    {
        var folderCId = ObjectId.GenerateNewId().ToString();
        var folderBId = ObjectId.GenerateNewId().ToString();
        var documentAId = ObjectId.GenerateNewId().ToString();

        var folderC = new DomainDocumentFolderMetadata
        {
            Id = folderCId,
            Parent = null,
            Permissions = new DocumentPermissions()
        };

        var folderB = new DomainDocumentFolderMetadata
        {
            Id = folderBId,
            Parent = folderCId,
            Permissions = new DocumentPermissions()
        };

        var documentA = new DomainDocumentMetadata { Id = documentAId, Folder = folderBId };

        _mockDocumentFolderMetadataContext.Setup(x => x.GetSingle(folderBId)).Returns(folderB);
        _mockDocumentFolderMetadataContext.Setup(x => x.GetSingle(folderCId)).Returns(folderC);

        var result = _subject.GetInheritedPermissions(documentA);

        result.Should().NotBeNull();
        result.Viewers.Should().NotBeNull();
        result.Viewers.Units.Should().BeEmpty();
        result.Viewers.Rank.Should().BeEmpty();
        result.Collaborators.Should().NotBeNull();
        result.Collaborators.Units.Should().BeEmpty();
        result.Collaborators.Rank.Should().BeEmpty();

        _mockDocumentFolderMetadataContext.Verify(x => x.GetSingle(folderBId), Times.Exactly(2));
        _mockDocumentFolderMetadataContext.Verify(x => x.GetSingle(folderCId), Times.Exactly(2));
    }

    [Fact]
    public void GetInheritedPermissions_ShouldTraverseParentHierarchyUntilPermissionsFound()
    {
        var folderDId = ObjectId.GenerateNewId().ToString();
        var folderCId = ObjectId.GenerateNewId().ToString();
        var folderBId = ObjectId.GenerateNewId().ToString();
        var documentAId = ObjectId.GenerateNewId().ToString();

        var folderD = new DomainDocumentFolderMetadata
        {
            Id = folderDId,
            Parent = null,
            Permissions = new DocumentPermissions
            {
                Viewers = new DocumentPermission { Rank = "Sergeant" }, Collaborators = new DocumentPermission { Rank = "Staff Sergeant" }
            }
        };

        var folderC = new DomainDocumentFolderMetadata
        {
            Id = folderCId,
            Parent = folderDId,
            Permissions = new DocumentPermissions()
        };

        var folderB = new DomainDocumentFolderMetadata
        {
            Id = folderBId,
            Parent = folderCId,
            Permissions = new DocumentPermissions()
        };

        var documentA = new DomainDocumentMetadata { Id = documentAId, Folder = folderBId };

        _mockDocumentFolderMetadataContext.Setup(x => x.GetSingle(folderBId)).Returns(folderB);
        _mockDocumentFolderMetadataContext.Setup(x => x.GetSingle(folderCId)).Returns(folderC);
        _mockDocumentFolderMetadataContext.Setup(x => x.GetSingle(folderDId)).Returns(folderD);

        var result = _subject.GetInheritedPermissions(documentA);

        result.Should().NotBeNull();
        result.Viewers.Rank.Should().Be("Sergeant");
        result.Collaborators.Rank.Should().Be("Staff Sergeant");

        _mockDocumentFolderMetadataContext.Verify(x => x.GetSingle(folderBId), Times.Exactly(2));
        _mockDocumentFolderMetadataContext.Verify(x => x.GetSingle(folderCId), Times.Exactly(2));
        _mockDocumentFolderMetadataContext.Verify(x => x.GetSingle(folderDId), Times.Exactly(2));
    }

    [Fact]
    public void GetInheritedPermissions_WhenOnlyCollaboratorsDefinedInHierarchy_ShouldInheritOnlyCollaborators()
    {
        var parentId = ObjectId.GenerateNewId().ToString();
        var childId = ObjectId.GenerateNewId().ToString();
        var documentId = ObjectId.GenerateNewId().ToString();

        var parentFolder = new DomainDocumentFolderMetadata
        {
            Id = parentId,
            Parent = null,
            Permissions = new DocumentPermissions { Collaborators = new DocumentPermission { Rank = "Lieutenant" } }
        };

        var childFolder = new DomainDocumentFolderMetadata
        {
            Id = childId,
            Parent = parentId,
            Permissions = new DocumentPermissions()
        };

        var document = new DomainDocumentMetadata { Id = documentId, Folder = childId };

        _mockDocumentFolderMetadataContext.Setup(x => x.GetSingle(childId)).Returns(childFolder);
        _mockDocumentFolderMetadataContext.Setup(x => x.GetSingle(parentId)).Returns(parentFolder);

        var result = _subject.GetInheritedPermissions(document);

        result.Should().NotBeNull();
        result.Viewers.Should().NotBeNull();
        result.Viewers.Units.Should().BeEmpty();
        result.Viewers.Rank.Should().BeEmpty();
        result.Collaborators.Rank.Should().Be("Lieutenant");
    }

    [Fact]
    public void GetInheritedPermissions_WhenOnlyViewersDefinedInHierarchy_ShouldInheritOnlyViewers()
    {
        var parentId = ObjectId.GenerateNewId().ToString();
        var childId = ObjectId.GenerateNewId().ToString();
        var documentId = ObjectId.GenerateNewId().ToString();

        var parentFolder = new DomainDocumentFolderMetadata
        {
            Id = parentId,
            Parent = null,
            Permissions = new DocumentPermissions { Viewers = new DocumentPermission { Rank = "Corporal" } }
        };

        var childFolder = new DomainDocumentFolderMetadata
        {
            Id = childId,
            Parent = parentId,
            Permissions = new DocumentPermissions()
        };

        var document = new DomainDocumentMetadata { Id = documentId, Folder = childId };

        _mockDocumentFolderMetadataContext.Setup(x => x.GetSingle(childId)).Returns(childFolder);
        _mockDocumentFolderMetadataContext.Setup(x => x.GetSingle(parentId)).Returns(parentFolder);

        var result = _subject.GetInheritedPermissions(document);

        result.Should().NotBeNull();
        result.Viewers.Rank.Should().Be("Corporal");
        result.Collaborators.Should().NotBeNull();
        result.Collaborators.Units.Should().BeEmpty();
        result.Collaborators.Rank.Should().BeEmpty();
    }
}
