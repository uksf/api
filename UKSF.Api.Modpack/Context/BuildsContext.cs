using MongoDB.Bson.Serialization;
using MongoDB.Driver;
using UKSF.Api.Core.Context.Base;
using UKSF.Api.Core.Events;
using UKSF.Api.Core.Models;
using UKSF.Api.Core.Services;
using UKSF.Api.Modpack.Models;

namespace UKSF.Api.Modpack.Context;

public interface IBuildsContext : IMongoContext<DomainModpackBuild>, ICachedMongoContext
{
    Task<bool> Update(DomainModpackBuild build, ModpackBuildStep buildStep);
    Task Update(DomainModpackBuild build, UpdateDefinition<DomainModpackBuild> updateDefinition);
    Task<bool> TryUpdateOpen(string id, UpdateDefinition<DomainModpackBuild> update);
    Task<bool> TryFinish(string id, ModpackBuildResult result, DateTime end);
}

public class BuildsContext(IMongoCollectionFactory mongoCollectionFactory, IEventBus eventBus, IVariablesService variablesService)
    : CachedMongoContext<DomainModpackBuild>(mongoCollectionFactory, eventBus, variablesService, "modpackBuilds"), IBuildsContext
{
    public async Task<bool> Update(DomainModpackBuild build, ModpackBuildStep buildStep)
    {
        var committed = buildStep.Copy();
        committed.Revision = buildStep.Revision + 1;
        var updated = await FindAndUpdate(
            StepFilter(build.Id, buildStep.Index, buildStep.Revision),
            Builders<DomainModpackBuild>.Update.Set(x => x.Steps[buildStep.Index], committed)
        );
        if (updated is null)
        {
            return false;
        }

        buildStep.Revision = committed.Revision;
        RefreshUpdated(build.Id);
        DataEvent(EventType.Update, new ModpackBuildStepEventData(build.Id, committed));
        return true;
    }

    public Task<bool> TryUpdateOpen(string id, UpdateDefinition<DomainModpackBuild> update)
    {
        return CommitOpen(id, OpenFilter(id), update);
    }

    public Task<bool> TryFinish(string id, ModpackBuildResult result, DateTime end)
    {
        return CommitOpen(
            id,
            FinishFilter(id),
            Builders<DomainModpackBuild>.Update.Set(x => x.Running, false).Set(x => x.Finished, true).Set(x => x.BuildResult, result).Set(x => x.EndTime, end)
        );
    }

    private async Task<bool> CommitOpen(string id, FilterDefinition<DomainModpackBuild> filter, UpdateDefinition<DomainModpackBuild> update)
    {
        if (await FindAndUpdate(
                filter,
                Builders<DomainModpackBuild>.Update.Combine(update, Builders<DomainModpackBuild>.Update.Inc(x => x.Revision, 1))
            ) is null)
        {
            return false;
        }

        RefreshUpdated(id);
        var committed = GetSingle(id);
        if (committed is null)
        {
            return true;
        }

        DataEvent(EventType.Update, new ModpackBuildEventData(Snapshot(committed)));
        return true;
    }

    private static FilterDefinition<DomainModpackBuild> OpenFilter(string id)
    {
        return Builders<DomainModpackBuild>.Filter.Eq(x => x.Id, id) & Builders<DomainModpackBuild>.Filter.Ne(x => x.Finished, true);
    }

    private static FilterDefinition<DomainModpackBuild> FinishFilter(string id)
    {
        var noRunningStep = Builders<DomainModpackBuild>.Filter.Not(Builders<DomainModpackBuild>.Filter.ElemMatch(x => x.Steps, step => step.Running));
        return Builders<DomainModpackBuild>.Filter.Eq(x => x.Id, id) & Builders<DomainModpackBuild>.Filter.Ne(x => x.Finished, true) & noRunningStep;
    }

    private static FilterDefinition<DomainModpackBuild> StepFilter(string id, int index, long prior)
    {
        var steps = BsonClassMap.LookupClassMap(typeof(DomainModpackBuild)).GetMemberMap(nameof(DomainModpackBuild.Steps)).ElementName;
        var revision = BsonClassMap.LookupClassMap(typeof(ModpackBuildStep)).GetMemberMap(nameof(ModpackBuildStep.Revision)).ElementName;
        var path = $"{steps}.{index}.{revision}";
        FilterDefinition<DomainModpackBuild> matches = Builders<DomainModpackBuild>.Filter.Eq(path, prior);
        if (prior == 0)
        {
            matches = Builders<DomainModpackBuild>.Filter.Or(matches, Builders<DomainModpackBuild>.Filter.Exists(path, false));
        }

        var open = Builders<DomainModpackBuild>.Filter.Ne(x => x.Finished, true);
        return Builders<DomainModpackBuild>.Filter.Eq(x => x.Id, id) & matches & open;
    }

    public Task Update(DomainModpackBuild build, UpdateDefinition<DomainModpackBuild> updateDefinition)
    {
        return TryUpdateOpen(build.Id, updateDefinition);
    }

    private static DomainModpackBuild Snapshot(DomainModpackBuild source) =>
        new()
        {
            Id = source.Id,
            BuilderId = source.BuilderId,
            BuildNumber = source.BuildNumber,
            BuildResult = source.BuildResult,
            Commit = source.Commit?.Copy(),
            Environment = source.Environment,
            EnvironmentVariables = source.EnvironmentVariables is null ? null : new Dictionary<string, object>(source.EnvironmentVariables),
            Finished = source.Finished,
            IsRebuild = source.IsRebuild,
            Revision = source.Revision,
            Running = source.Running,
            StartTime = source.StartTime,
            EndTime = source.EndTime,
            Steps = source.Steps?.Select(step => step.Copy()).ToList() ?? [],
            Version = source.Version
        };

    protected override IEnumerable<DomainModpackBuild> OrderCollection(IEnumerable<DomainModpackBuild> collection)
    {
        return collection.OrderByDescending(x => x.BuildNumber);
    }
}
