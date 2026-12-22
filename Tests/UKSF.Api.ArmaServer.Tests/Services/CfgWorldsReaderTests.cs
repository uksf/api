using System.IO;
using System.Linq;
using FluentAssertions;
using UKSF.Api.ArmaServer.Models;
using UKSF.Api.ArmaServer.Services;
using Xunit;

namespace UKSF.Api.ArmaServer.Tests.Services;

public class CfgWorldsReaderTests
{
    public const string ConfigExport = """
                                       class CfgPatches {
                                       	class A3_Map_Altis {
                                       		units[] = {};
                                       	};
                                       };
                                       class CfgWorlds {
                                       	class DefaultWorld {
                                       		class Grid {
                                       			offsetX = 0;
                                       		};
                                       	};
                                       	class CAWorld: DefaultWorld {
                                       		description = "";
                                       	};
                                       	class Altis: CAWorld {
                                       		class clutter {
                                       			class StrBigFallenBranches_pine: DefaultClutter {
                                       				model = "A3\Plants_F\Clutter\c_bigFallenBranches_pine.p3d";
                                       				scaleMin = 0.3;
                                       			};
                                       		};
                                       		description = "Altis {main}";
                                       		mapSize = 30720;
                                       		class Names {
                                       			class CityC_Kavala {
                                       				name = "";
                                       				position[] = {3620.39, 13092.8};
                                       				type = "CityCenter";
                                       				radiusA = 200;
                                       				radiusB = 200;
                                       			};
                                       			class Aggelochori {
                                       				name = "Aggelochori";
                                       				position[] = {3687.78, 13776.1};
                                       				type = "NameVillage";
                                       				demography = "CIV";
                                       				radiusA = 400;
                                       				radiusB = 100;
                                       				angle = 0;
                                       			};
                                       			class Kavala {
                                       				name = "Kavala";
                                       				position[] = {3458.95, 12966.4};
                                       				type = "NameCityCapital";
                                       				radiusA = 300;
                                       				radiusB = 300;
                                       			};
                                       		};
                                       	};
                                       	class Altis_Night: Altis {
                                       		description = "Altis at night";
                                       	};
                                       	class brf_sumava: CAWorld {
                                       		mapSize = 20480;
                                       		class Names {
                                       			class lipova_lhota {
                                       				name = "Lipová Lhota";
                                       				position[] = {5000, 6000};
                                       				type = "NameVillage";
                                       				radiusA = 300;
                                       				radiusB = 250;
                                       			};
                                       		};
                                       	};
                                       };
                                       class CfgWorldsTextures {
                                       	class Altis {
                                       		mapSize = 99;
                                       	};
                                       };
                                       """;

    [Fact]
    public void Reads_world_size_and_named_places_with_inheritance()
    {
        var terrains = CfgWorldsReader.Read(new StringReader(ConfigExport)).ToDictionary(x => x.Name);

        terrains.Keys.Should().BeEquivalentTo("altis", "altis_night", "brf_sumava");
        terrains["altis"].WorldSize.Should().Be(30720);
        terrains["altis"]
            .Places.Should()
            .BeEquivalentTo(
                [new TerrainPlace("Aggelochori", "NameVillage", 3687.78, 13776.1, 400), new TerrainPlace("Kavala", "NameCityCapital", 3458.95, 12966.4, 300)]
            );
        terrains["altis_night"].WorldSize.Should().Be(30720);
        terrains["altis_night"].Places.Should().HaveCount(2);
        terrains["brf_sumava"].Places.Should().BeEquivalentTo([new TerrainPlace("Lipová Lhota", "NameVillage", 5000, 6000, 300)]);
    }

    [Fact]
    public void Reads_decoded_terrain_config_with_braces_on_their_own_lines()
    {
        const string decoded = """
                               class CfgWorlds
                               {
                               	class CAWorld;
                               	class DefaultClutter;
                               	class brf_sumava: CAWorld
                               	{
                               		cutscenes[] = {};
                               		description = "Šumava";
                               		class Names
                               		{
                               			class nv_tynec
                               			{
                               				name = "Týnec";
                               				position[] = {10090.78,9598.96};
                               				type = "NameVillage";
                               				radiusA = 300;
                               				radiusB = 200;
                               				angle = 0;
                               			};
                               		};
                               		mapSize = 12288;
                               		centerPosition[] = {6144,6144};
                               	};
                               };
                               """;

        var terrain = CfgWorldsReader.Read(new StringReader(decoded)).Single();

        terrain.Name.Should().Be("brf_sumava");
        terrain.WorldSize.Should().Be(12288);
        terrain.Places.Should().BeEquivalentTo([new TerrainPlace("Týnec", "NameVillage", 10090.78, 9598.96, 300)]);
    }

    [Fact]
    public void A_file_without_cfg_worlds_gives_no_terrains()
    {
        CfgWorldsReader.Read(new StringReader("class CfgPatches {\n\tclass X {};\n};\n")).Should().BeEmpty();
    }
}
