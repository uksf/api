using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using UKSF.Api.Core;
using UKSF.Api.Core.Context;
using UKSF.Api.Core.Models.Domain;
using UKSF.Api.Services;

namespace UKSF.Api.Controllers;

[Permissions(Permissions.Member)]
[Route("training-categories")]
public class TrainingCategoriesController(ITrainingCategoriesContext categoriesContext, ITrainingCategoriesService categoriesService) : ControllerBase
{
    [Authorize]
    [HttpGet]
    public IEnumerable<DomainTrainingCategory> GetCategories()
    {
        return categoriesContext.Get();
    }

    [Permissions(Permissions.Command)]
    [HttpPost]
    public async Task<IEnumerable<DomainTrainingCategory>> AddCategory([FromBody] DomainTrainingCategory category)
    {
        await categoriesService.AddAsync(category.Name);
        return categoriesContext.Get();
    }

    [Permissions(Permissions.Command)]
    [HttpPatch("{categoryId}")]
    public async Task<IEnumerable<DomainTrainingCategory>> EditCategory([FromRoute] string categoryId, [FromBody] DomainTrainingCategory category)
    {
        await categoriesService.RenameAsync(categoryId, category.Name);
        return categoriesContext.Get();
    }

    [Permissions(Permissions.Command)]
    [HttpDelete("{categoryId}")]
    public async Task<IEnumerable<DomainTrainingCategory>> DeleteCategory([FromRoute] string categoryId)
    {
        await categoriesService.DeleteAsync(categoryId);
        return categoriesContext.Get();
    }
}
