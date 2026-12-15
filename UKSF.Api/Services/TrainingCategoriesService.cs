using MongoDB.Bson;
using MongoDB.Driver;
using UKSF.Api.Core;
using UKSF.Api.Core.Context;
using UKSF.Api.Core.Exceptions;
using UKSF.Api.Core.Models.Domain;

namespace UKSF.Api.Services;

public interface ITrainingCategoriesService
{
    Task AddAsync(string name);
    Task RenameAsync(string categoryId, string name);
    Task DeleteAsync(string categoryId);
    Task AssignAsync(string trainingId, string categoryId);
}

public class TrainingCategoriesService(ITrainingCategoriesContext categoriesContext, ITrainingsContext trainingsContext, IUksfLogger logger)
    : ITrainingCategoriesService
{
    public async Task AddAsync(string name)
    {
        var trimmed = ValidName(name);
        await RejectDuplicate(
            trimmed,
            () => categoriesContext.Add(new DomainTrainingCategory { Name = trimmed, CanonicalName = DomainTrainingCategory.Canonical(trimmed) })
        );
        logger.LogAudit($"Training category added '{trimmed}'");
    }

    public async Task RenameAsync(string categoryId, string name)
    {
        var trimmed = ValidName(name);
        var id = ExistingCategoryId(categoryId) ?? throw new NotFoundException("Training category not found");
        await RejectDuplicate(
            trimmed,
            () => categoriesContext.Update(
                id,
                Builders<DomainTrainingCategory>.Update.Set(x => x.Name, trimmed).Set(x => x.CanonicalName, DomainTrainingCategory.Canonical(trimmed))
            )
        );
        logger.LogAudit($"Training category '{id}' renamed to '{trimmed}'");
    }

    public async Task DeleteAsync(string categoryId)
    {
        var id = ExistingCategoryId(categoryId) ?? throw new NotFoundException("Training category not found");
        await trainingsContext.UpdateMany(x => x.CategoryId == id, Builders<DomainTraining>.Update.Set(x => x.CategoryId, null));
        await categoriesContext.Delete(id);
        logger.LogAudit($"Training category '{id}' deleted");
    }

    public async Task AssignAsync(string trainingId, string categoryId)
    {
        var training = CanonicalId(trainingId) is { } id ? trainingsContext.GetSingle(id) : null;
        if (training is null)
        {
            throw new NotFoundException("Training not found");
        }

        var target = categoryId is null
            ? null
            : ExistingCategoryId(categoryId) ?? throw new BadRequestException($"Training category '{categoryId}' does not exist");
        await trainingsContext.Update(training.Id, x => x.CategoryId, target);
        logger.LogAudit($"Training '{training.Id}' category set to '{target}'");
    }

    private string ExistingCategoryId(string categoryId) => CanonicalId(categoryId) is { } id && categoriesContext.GetSingle(id) is not null ? id : null;

    private static string CanonicalId(string id) => ObjectId.TryParse(id, out var parsed) ? parsed.ToString() : null;

    private static string ValidName(string name)
    {
        var trimmed = name?.Trim();
        return string.IsNullOrEmpty(trimmed) ? throw new BadRequestException("Training category name is required") : trimmed;
    }

    private static async Task RejectDuplicate(string name, Func<Task> write)
    {
        try
        {
            await write();
        }
        catch (MongoWriteException exception) when (exception.WriteError.Category == ServerErrorCategory.DuplicateKey)
        {
            throw new BadRequestException($"Training category '{name}' already exists");
        }
    }
}
