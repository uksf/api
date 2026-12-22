using System;
using System.IO;
using System.Linq;
using System.Text;
using FluentAssertions;
using UKSF.Api.ArmaServer.Models;
using UKSF.Api.ArmaServer.Services;
using Xunit;

namespace UKSF.Api.ArmaServer.Tests.Services;

public class CfgWorldsReaderGridTests
{
    private const string GridConfig = """
                                      class bin\config.bin {
                                      	class CfgWorlds {
                                      		class CAWorld {
                                      			description = "$STR_A3_World";
                                      			class Grid {
                                      				offsetX = 0;
                                      				offsetY = 0;
                                      				class Zoom1 {
                                      					zoomMax = 0.15;
                                      					formatX = "000";
                                      					formatY = "000";
                                      					stepX = 100;
                                      					stepY = -100;
                                      				};
                                      				class Zoom2 {
                                      					zoomMax = 0.85;
                                      					formatX = "00";
                                      					formatY = "00";
                                      					stepX = 1000;
                                      					stepY = -1000;
                                      				};
                                      			};
                                      		};
                                      		class brf_sumava: CAWorld {
                                      			description = "Šumava";
                                      			mapSize = 12288;
                                      			class Grid: Grid {
                                      				offsetY = 12800;
                                      			};
                                      		};
                                      		class lettered: CAWorld {
                                      			mapSize = 5120;
                                      			class Grid {
                                      				class Zoom1 {
                                      					zoomMax = 0.1;
                                      					formatX = "Aa";
                                      					formatY = "00";
                                      					stepX = 100;
                                      					stepY = -100;
                                      				};
                                      			};
                                      		};
                                      	};
                                      };
                                      """;

    [Fact]
    public void Reads_the_finest_grid_with_an_inherited_and_overridden_origin_and_the_display_name()
    {
        var terrains = CfgWorldsReader.Read(new StringReader(GridConfig)).ToDictionary(x => x.Name);

        terrains["brf_sumava"].Grid.Should().Be(new TerrainGrid(0, 12800, 100, -100, 3, 3));
        terrains["brf_sumava"].DisplayName.Should().Be("Šumava");
        terrains["lettered"].Grid.Should().BeNull();
        terrains["lettered"].DisplayName.Should().BeNull();
    }

    [Fact]
    public void Non_finite_sizes_and_positions_are_dropped()
    {
        const string config = """
                              class CfgWorlds {
                              	class Bad {
                              		mapSize = NaN;
                              	};
                              	class Good {
                              		mapSize = 1024;
                              		class Names {
                              			class A {
                              				name = "A";
                              				position[] = {Infinity, 1};
                              			};
                              			class B {
                              				name = "B";
                              				position[] = {5, 6};
                              			};
                              		};
                              	};
                              };
                              """;

        CfgWorldsReader.Read(new StringReader(config)).Single().Places.Select(x => x.Name).Should().Equal("B");
    }
}
