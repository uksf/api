using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using FluentAssertions;
using MongoDB.Bson;
using MongoDB.Driver;
using UKSF.Api.ArmaServer.Models;
using UKSF.Api.ArmaServer.Tests.Services;
using UKSF.Api.Core.Exceptions;
using Xunit;

namespace UKSF.Api.ArmaServer.Tests.Integration;

public sealed class MissionAoMongoTests : IDisposable
{
    private readonly MissionAoMongoHarness _harness = new();

    public void Dispose() => _harness.Dispose();

    private static string WithSumavaSize(int size) => CfgWorldsReaderTests.ConfigExport.Replace("mapSize = 20480;", $"mapSize = {size};");

    private Task SetSumavaGrid() =>
        _harness.Terrains.Update(
            _harness.Terrains.FindFirst(x => x.Name == "brf_sumava").Id,
            Builders<DomainTerrain>.Update.Set(x => x.Grid, new TerrainGrid(0, 20480, 100, -100, 3, 3))
        );

    [Fact]
    public async Task Dry_run_backfill_reports_every_mission_and_writes_nothing()
    {
        await _harness.PublishExport("5.23.20", CfgWorldsReaderTests.ConfigExport);
        await _harness.Gazetteer.Import();
        var (withFile, warnoOnly, fileless) = await _harness.SeedOperation();

        var report = await _harness.Service.Backfill(dryRun: true);

        report.Missions.Should().Be(3);
        report.WithPosition.Should().Be(3);
        report.Terrains.Should().Be(3);
        report.BySource.Should()
        .BeEquivalentTo(
            new System.Collections.Generic.Dictionary<string, int>
            {
                ["MissionMarker"] = 1,
                ["WarnoPlace"] = 1,
                ["SameOperation"] = 1
            }
        );
        report.Entries.Single(x => x.MissionId == warnoOnly).Terrain.Should().Be("brf_sumava");
        new[] { withFile, warnoOnly, fileless }.Should().OnlyContain(id => !MissionAoMongoHarness.HasAo(_harness.StoredMission(id)));
    }

    [Fact]
    public async Task Applied_backfill_stores_each_mission_ao_including_the_same_operation_fallback()
    {
        await _harness.PublishExport("5.23.20", CfgWorldsReaderTests.ConfigExport);
        await _harness.Gazetteer.Import();
        await SetSumavaGrid();
        var (withFile, warnoOnly, fileless) = await _harness.SeedOperation();

        var report = await _harness.Service.Backfill(dryRun: false);

        report.Entries.Should().OnlyContain(x => x.Applied);
        var markerAo = _harness.StoredMission(withFile)["ao"].AsBsonDocument;
        markerAo["x"].AsDouble.Should().Be(10732.552);
        markerAo["radius"].AsDouble.Should().Be(750);
        markerAo["source"].AsInt32.Should().Be(0);
        markerAo["worldSize"].AsDouble.Should().Be(20480);
        markerAo["grid"].AsString.Should().Be("107 089");
        _harness.StoredMission(fileless)["ao"]["grid"].AsString.Should().Be("107 089");
        _harness.StoredMission(warnoOnly)["ao"]["name"].AsString.Should().Be("Lipová Lhota");
        _harness.StoredMission(warnoOnly)["ao"]["source"].AsInt32.Should().Be(2);
        _harness.StoredMission(fileless)["ao"]["x"].AsDouble.Should().Be(10732.552);
        _harness.StoredMission(fileless)["ao"]["source"].AsInt32.Should().Be(5);
    }

    [Fact]
    public async Task Importing_a_changed_export_replaces_the_values_of_the_same_terrain_row()
    {
        await _harness.PublishExport("5.23.20", CfgWorldsReaderTests.ConfigExport, minutesAgo: 10);
        await _harness.Gazetteer.Import();
        var firstId = _harness.Terrains.FindFirst(x => x.Name == "brf_sumava").Id;

        await _harness.PublishExport("5.23.21", WithSumavaSize(12288));
        await _harness.Gazetteer.Import();

        _harness.Terrains.Get().Should().HaveCount(3);
        var sumava = _harness.Terrains.FindFirst(x => x.Name == "brf_sumava");
        sumava.Id.Should().Be(firstId);
        sumava.WorldSize.Should().Be(12288);
        sumava.SourceFile.Should().Be("config_5.23.21.cpp");
    }

    [Fact]
    public async Task Backfill_keeps_using_a_stored_terrain_that_a_newer_export_no_longer_has()
    {
        await _harness.PublishExport("5.23.20", CfgWorldsReaderTests.ConfigExport, minutesAgo: 10);
        await _harness.Gazetteer.Import();
        await _harness.PublishExport("5.23.21", CfgWorldsReaderTests.ConfigExport.Replace("brf_sumava", "other_map"));
        var (_, warnoOnly, _) = await _harness.SeedOperation();

        await _harness.Service.Backfill(dryRun: false);

        _harness.StoredMission(warnoOnly)["ao"]["name"].AsString.Should().Be("Lipová Lhota");
    }

    [Fact]
    public async Task A_legacy_stored_ao_gets_a_grid_when_a_failed_source_is_preserved()
    {
        await _harness.PublishExport("5.23.20", CfgWorldsReaderTests.ConfigExport);
        await _harness.Gazetteer.Import();
        await SetSumavaGrid();
        var (withFile, _, _) = await _harness.SeedOperation();
        var oldAo = new MissionAo
        {
            X = 10732,
            Y = 8977,
            Terrain = "brf_sumava",
            WorldSize = 20480,
            Source = MissionAoSource.MissionMarker
        };
        await _harness.Missions.Update(withFile, Builders<DomainMission>.Update.Set(x => x.Ao, oldAo));
        await File.WriteAllBytesAsync(_harness.PboPath, [1, 2, 3]);

        await _harness.Service.RefreshMissionsUsingFile(MissionAoMongoHarness.MissionFile);

        _harness.StoredMission(withFile)["ao"]["grid"].AsString.Should().Be("107 089");
    }

    [Fact]
    public async Task A_mission_file_that_cannot_be_read_keeps_the_stored_ao_on_refresh()
    {
        await _harness.PublishExport("5.23.20", CfgWorldsReaderTests.ConfigExport);
        await _harness.Gazetteer.Import();
        var (withFile, _, _) = await _harness.SeedOperation();
        await _harness.Service.RefreshMissionsUsingFile(MissionAoMongoHarness.MissionFile);
        await File.WriteAllBytesAsync(_harness.PboPath, [1, 2, 3]);

        await _harness.Service.RefreshMissionsUsingFile(MissionAoMongoHarness.MissionFile);

        _harness.StoredMission(withFile)["ao"]["x"].AsDouble.Should().Be(10732.552);
    }

    [Theory]
    [InlineData("description.ext", "onLoadName = \"No SQM\";")]
    [InlineData("mission.sqm", "version = 54;\nclass ScenarioData\n{\n    author = \"Tester\";\n};\n")]
    public async Task A_mission_file_without_mission_data_keeps_the_stored_ao_on_refresh(string fileName, string content)
    {
        await _harness.PublishExport("5.23.20", CfgWorldsReaderTests.ConfigExport);
        await _harness.Gazetteer.Import();
        var (withFile, _, _) = await _harness.SeedOperation();
        await _harness.Service.RefreshMissionsUsingFile(MissionAoMongoHarness.MissionFile);
        var before = _harness.StoredMission(withFile)["ao"];
        _harness.RepackMission(fileName, content);

        await _harness.Service.RefreshMissionsUsingFile(MissionAoMongoHarness.MissionFile);

        var ao = _harness.StoredMission(withFile)["ao"];
        ao["x"].AsDouble.Should().Be(10732.552);
        ao["y"].AsDouble.Should().Be(before["y"].AsDouble);
    }

    [Fact]
    public async Task Refreshing_for_an_uploaded_file_updates_only_missions_that_use_it()
    {
        await _harness.PublishExport("5.23.20", CfgWorldsReaderTests.ConfigExport);
        await _harness.Gazetteer.Import();
        var (withFile, warnoOnly, _) = await _harness.SeedOperation();

        await _harness.Service.RefreshMissionsUsingFile(MissionAoMongoHarness.MissionFile);

        _harness.StoredMission(withFile)["ao"]["name"].AsString.Should().Be("Gliniska");
        MissionAoMongoHarness.HasAo(_harness.StoredMission(warnoOnly)).Should().BeFalse();
    }
}
