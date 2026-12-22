using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using UKSF.Api.ArmaServer.DataContext;
using UKSF.Api.ArmaServer.Models;
using UKSF.Api.ArmaServer.Services;
using UKSF.Api.Core;
using UKSF.Api.Core.Exceptions;
using UKSF.Api.Core.Services;

namespace UKSF.Api.ArmaServer.Controllers;

[Route("[controller]")]
[Permissions(Permissions.Member)]
public class CampaignsController(
    ICampaignsContext campaignsContext,
    IOperationsContext operationsContext,
    IIntelPagesContext intelPagesContext,
    IOperationsService operationsService,
    IUksfLogger logger
) : ControllerBase
{
    [HttpGet]
    [Authorize]
    public IEnumerable<DomainCampaign> Get()
    {
        return campaignsContext.Get();
    }

    [HttpGet("{id}")]
    [Authorize]
    public DomainCampaign Get([FromRoute] string id)
    {
        var campaign = campaignsContext.GetSingle(id);
        if (campaign is null)
        {
            throw new NotFoundException("Campaign not found");
        }

        return campaign;
    }

    [HttpPost]
    [Permissions(Permissions.Command)]
    public async Task Post([FromBody] DomainCampaign campaign)
    {
        await campaignsContext.Add(campaign);
        logger.LogAudit($"Campaign added '{campaign.Name}'");
    }

    [HttpPut]
    [Permissions(Permissions.Command)]
    public async Task Put([FromBody] DomainCampaign campaign)
    {
        if (campaignsContext.GetSingle(campaign.Id) is null)
        {
            throw new NotFoundException("Campaign not found");
        }

        await campaignsContext.Replace(campaign);
        logger.LogAudit($"Campaign updated '{campaign.Name}'");
    }

    [HttpDelete("{id}")]
    [Permissions(Permissions.Command)]
    public async Task Delete([FromRoute] string id)
    {
        var campaign = campaignsContext.GetSingle(id);
        if (campaign is null)
        {
            throw new NotFoundException("Campaign not found");
        }

        if (campaign.Status == CampaignStatus.Past)
        {
            throw new BadRequestException("Past campaigns cannot be deleted");
        }

        foreach (var operation in operationsContext.Get(x => x.CampaignId == id).ToList())
        {
            await operationsService.DeleteOperation(operation.Id);
        }

        await intelPagesContext.DeleteMany(x => x.Scope == IntelScope.Campaign && x.OwnerId == id);
        await campaignsContext.Delete(id);
        logger.LogAudit($"Campaign deleted '{campaign.Name}'");
    }
}
