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
    private readonly Mock<IClock> _mockIClock = new();
    private readonly Mock<IDocumentFolderMetadataContext> _mockIDocumentFolderMetadataContext = new();
    private readonly Mock<IDocumentPermissionsService> _mockIDocumentPermissionsService = new();
    private readonly Mock<IFileContext> _mockIFileContext = new();
    private readonly Mock<IHttpContextService> _mockIHttpContextService = new();
    private readonly Mock<IUksfLogger> _mockIUksfLogger = new();
    private readonly Mock<IVariablesService> _mockIVariablesService = new();
    private readonly DocumentFolderService _subject;
    private readonly DateTime _utcNow = DateTime.UtcNow;

    public DocumentFolderServiceTests()
    {
        _mockIHttpContextService.Setup(x => x.GetUserId()).Returns(ObjectId.GenerateNewId().ToString());
        _mockIDocumentPermissionsService.Setup(x => x.CanContextView(It.IsAny<DomainMetadataWithPermissions>())).Returns(true);
        _mockIDocumentPermissionsService.Setup(x => x.CanContextCollaborate(It.IsAny<DomainMetadataWithPermissions>())).Returns(true);
        _mockIClock.Setup(x => x.UtcNow()).Returns(_utcNow);

        _subject = new DocumentFolderService(
            _mockIDocumentFolderMetadataContext.Object,
            _mockIHttpContextService.Object,
            _mockIDocumentPermissionsService.Object,
            _mockIFileContext.Object,
            _mockIVariablesService.Object,
            _mockIClock.Object,
            _mockIUksfLogger.Object
        );
    }

    private void Given_folder_metadata()
    {
        _mockIDocumentFolderMetadataContext.Setup(x => x.Get())
                                           .Returns(
                                               new List<DomainDocumentFolderMetadata>
                                               {
                                                   new()
                                                   {
                                                       Id = "1",
                                                       Parent = ObjectId.Empty.ToString(),
                                                       Name = "UKSF",
                                                       FullPath = "UKSF"
                                                   },
                                                   new()
                                                   {
                                                       Id = "2",
                                                       Parent = "1",
                                                       Name = "JSFAW",
                                                       FullPath = "UKSF\\JSFAW"
                                                   },
                                                   new()
                                                   {
                                                       Id = "3",
                                                       Parent = "1",
                                                       Name = "SFSG",
                                                       FullPath = "UKSF\\SFSG"
                                                   },
                                                   new()
                                                   {
                                                       Id = "4",
                                                       Parent = "2",
                                                       Name = "Training",
                                                       FullPath = "UKSF\\JSFAW\\Training"
                                                   },
                                                   new()
                                                   {
                                                       Id = "5",
                                                       Parent = "3",
                                                       Name = "Training",
                                                       FullPath = "UKSF\\SFSG\\Training"
                                                   }
                                               }
                                           );
        _mockIDocumentFolderMetadataContext.Setup(x => x.GetSingle("2"))
        .Returns(
            new DomainDocumentFolderMetadata
            {
                Id = "2",
                Parent = "1",
                Name = "JSFAW",
                FullPath = "UKSF\\JSFAW"
            }
        );
        _mockIDocumentFolderMetadataContext.Setup(x => x.GetSingle("3"))
        .Returns(
            new DomainDocumentFolderMetadata
            {
                Id = "3",
                Parent = "1",
                Name = "SFSG",
                FullPath = "UKSF\\SFSG"
            }
        );
    }

    private void Given_folder_metadata_with_documents_having_different_permissions()
    {
        var folderWithDocuments = new DomainDocumentFolderMetadata
        {
            Id = "2",
            Parent = "1",
            Name = "JSFAW",
            FullPath = "UKSF\\JSFAW",
            Documents =
            [
                new()
                {
                    Id = "doc1",
                    Folder = "2",
                    Name = "Training.json",
                    FullPath = "UKSF\\JSFAW\\Training.json",
                    Created = _utcNow.AddDays(-3),
                    LastUpdated = _utcNow.AddDays(-1)
                },

                new()
                {
                    Id = "doc2",
                    Folder = "2",
                    Name = "Secret.json",
                    FullPath = "UKSF\\JSFAW\\Secret.json",
                    Created = _utcNow.AddDays(-2),
                    LastUpdated = _utcNow.AddDays(-1)
                },

                new()
                {
                    Id = "doc3",
                    Folder = "2",
                    Name = "Public.json",
                    FullPath = "UKSF\\JSFAW\\Public.json",
                    Created = _utcNow.AddDays(-1),
                    LastUpdated = _utcNow
                }
            ]
        };

        _mockIDocumentFolderMetadataContext.Setup(x => x.GetSingle("2")).Returns(folderWithDocuments);
    }

    private void Given_multiple_folders_with_documents()
    {
        var folders = new List<DomainDocumentFolderMetadata>
        {
            new()
            {
                Id = "1",
                Parent = ObjectId.Empty.ToString(),
                Name = "UKSF",
                FullPath = "UKSF",
                Documents = []
            },
            new()
            {
                Id = "2",
                Parent = "1",
                Name = "JSFAW",
                FullPath = "UKSF\\JSFAW",
                Documents =
                [
                    new()
                    {
                        Id = "doc_folder2_1",
                        Folder = "2",
                        Name = "Restricted.json",
                        FullPath = "UKSF\\JSFAW\\Restricted.json"
                    },

                    new()
                    {
                        Id = "doc_folder2_2",
                        Folder = "2",
                        Name = "Open.json",
                        FullPath = "UKSF\\JSFAW\\Open.json"
                    }
                ]
            },
            new()
            {
                Id = "3",
                Parent = "1",
                Name = "SFSG",
                FullPath = "UKSF\\SFSG",
                Documents =
                [
                    new()
                    {
                        Id = "doc_folder3_1",
                        Folder = "3",
                        Name = "Mission.json",
                        FullPath = "UKSF\\SFSG\\Mission.json"
                    },

                    new()
                    {
                        Id = "doc_folder3_2",
                        Folder = "3",
                        Name = "Classified.json",
                        FullPath = "UKSF\\SFSG\\Classified.json"
                    }
                ]
            }
        };

        _mockIDocumentFolderMetadataContext.Setup(x => x.Get(It.IsAny<Func<DomainDocumentFolderMetadata, bool>>()))
                                           .Returns((Func<DomainDocumentFolderMetadata, bool> filter) => folders.Where(filter).ToList());
    }

    [Fact]
    public void GetAllFolders_WithDocumentsInMultipleFolders_ShouldFilterDocumentsByPermission()
    {
        Given_multiple_folders_with_documents();

        _mockIDocumentPermissionsService.Setup(x => x.CanContextView(It.IsAny<DomainDocumentFolderMetadata>())).Returns(true);

        _mockIDocumentPermissionsService.Setup(x => x.CanContextView(It.Is<DomainDocumentMetadata>(d => d.Id == "doc_folder2_1"))).Returns(false);
        _mockIDocumentPermissionsService.Setup(x => x.CanContextView(It.Is<DomainDocumentMetadata>(d => d.Id == "doc_folder2_2"))).Returns(true);
        _mockIDocumentPermissionsService.Setup(x => x.CanContextView(It.Is<DomainDocumentMetadata>(d => d.Id == "doc_folder3_1"))).Returns(true);
        _mockIDocumentPermissionsService.Setup(x => x.CanContextView(It.Is<DomainDocumentMetadata>(d => d.Id == "doc_folder3_2"))).Returns(false);

        var result = _subject.GetAllFolders();

        var folder2 = result.First(f => f.Id == "2");
        var folder3 = result.First(f => f.Id == "3");

        folder2.Documents.Should().HaveCount(1);
        folder2.Documents.Should().Contain(d => d.Id == "doc_folder2_2");
        folder2.Documents.Should().NotContain(d => d.Id == "doc_folder2_1");

        folder3.Documents.Should().HaveCount(1);
        folder3.Documents.Should().Contain(d => d.Id == "doc_folder3_1");
        folder3.Documents.Should().NotContain(d => d.Id == "doc_folder3_2");
    }
}
