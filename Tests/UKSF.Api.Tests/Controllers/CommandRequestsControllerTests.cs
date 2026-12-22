using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using FluentAssertions;
using MongoDB.Bson;
using Moq;
using UKSF.Api.Controllers;
using UKSF.Api.Core;
using UKSF.Api.Core.Context;
using UKSF.Api.Core.Exceptions;
using UKSF.Api.Core.Models;
using UKSF.Api.Core.Models.Domain;
using UKSF.Api.Core.Services;
using UKSF.Api.Models.Request;
using UKSF.Api.Services;
using Xunit;

namespace UKSF.Api.Tests.Controllers;

public partial class CommandRequestsControllerTests
{
    private readonly Mock<ICommandRequestService> _mockCommandRequestService = new();
    private readonly Mock<ICommandRequestCompletionService> _mockCommandRequestCompletionService = new();
    private readonly Mock<IHttpContextService> _mockHttpContextService = new();
    private readonly Mock<IUnitsContext> _mockUnitsContext = new();
    private readonly Mock<ICommandRequestContext> _mockCommandRequestContext = new();
    private readonly Mock<IDisplayNameService> _mockDisplayNameService = new();
    private readonly Mock<INotificationsService> _mockNotificationsService = new();
    private readonly Mock<IVariablesContext> _mockVariablesContext = new();
    private readonly Mock<IAccountService> _mockAccountService = new();
    private readonly Mock<IUksfLogger> _mockLogger = new();
    private readonly Mock<IAccountContext> _mockAccountContext = new();
    private readonly Mock<IRanksService> _mockRanksService = new();
    private readonly Mock<ILoaService> _mockLoaService = new();
    private readonly Mock<IChainOfCommandService> _mockChainOfCommandService = new();
    private readonly Mock<IMedicAttachmentService> _mockMedicAttachmentService = new();
    private readonly CommandRequestsController _subject;

    private readonly string _requesterId = ObjectId.GenerateNewId().ToString();
    private readonly string _recipientId = ObjectId.GenerateNewId().ToString();
    private readonly string _unitId = ObjectId.GenerateNewId().ToString();

    public CommandRequestsControllerTests()
    {
        _subject = new CommandRequestsController(
            _mockCommandRequestService.Object,
            _mockCommandRequestCompletionService.Object,
            _mockHttpContextService.Object,
            _mockUnitsContext.Object,
            _mockCommandRequestContext.Object,
            _mockDisplayNameService.Object,
            _mockNotificationsService.Object,
            _mockVariablesContext.Object,
            _mockAccountService.Object,
            _mockLogger.Object,
            _mockAccountContext.Object,
            _mockRanksService.Object,
            _mockLoaService.Object,
            _mockChainOfCommandService.Object,
            _mockMedicAttachmentService.Object
        );

        _mockHttpContextService.Setup(x => x.GetUserId()).Returns(_requesterId);
    }

    private DomainCommandRequest CreateTransferRequest()
    {
        return new DomainCommandRequest
        {
            Recipient = _recipientId,
            Value = _unitId,
            Reason = "Test transfer"
        };
    }

    private DomainCommandRequest CreateUnitRemovalRequest()
    {
        return new DomainCommandRequest
        {
            Recipient = _recipientId,
            Value = _unitId,
            Reason = "Test removal"
        };
    }

    private DomainCommandRequest CreateUnitRoleRequest(string position = "1iC")
    {
        return new DomainCommandRequest
        {
            Recipient = _recipientId,
            Value = _unitId,
            SecondaryValue = position,
            Reason = "Test role assignment"
        };
    }

    private DomainCommandRequest CreateRankRequest()
    {
        return new DomainCommandRequest
        {
            Recipient = _recipientId,
            Value = "Corporal",
            Reason = "Test rank change"
        };
    }

    private DomainCommandRequest CreateDischargeRequest()
    {
        return new DomainCommandRequest { Recipient = _recipientId, Reason = "Test discharge" };
    }

    private DomainCommandRequest CreateIndividualRoleRequest()
    {
        return new DomainCommandRequest
        {
            Recipient = _recipientId,
            Value = "New Role",
            Reason = "Test role change"
        };
    }

    private DomainCommandRequest CreateReinstateRequest()
    {
        return new DomainCommandRequest { Recipient = _recipientId, Reason = "Test reinstatement" };
    }

    private DomainUnit CreateUnit(string id, string name, UnitBranch branch)
    {
        return new DomainUnit
        {
            Id = id,
            Name = name,
            Branch = branch,
            Members = []
        };
    }

}
