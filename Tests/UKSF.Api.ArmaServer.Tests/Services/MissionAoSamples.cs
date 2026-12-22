using UKSF.Api.ArmaServer.Models;

namespace UKSF.Api.ArmaServer.Tests.Services;

internal static class MissionAoSamples
{
    public const string GridWarnoDelta = """
                                         {"ops":[{"attributes":{"background":"transparent","bold":true},"insert":"07/11/26"},{"insert":"\n\n"},{"attributes":{"background":"transparent","bold":true},"insert":"Situation:"},{"insert":"\n\nEnemy forces have pushed up the west side of the map.\n\n"},{"attributes":{"background":"transparent","bold":true},"insert":"Mission"},{"attributes":{"background":"transparent"},"insert":": "},{"insert":"\nSeize the crossroads at GR 0451 1123 and hold it"},{"attributes":{"list":"bullet"},"insert":"\n"},{"insert":"\n"},{"attributes":{"background":"transparent","bold":true},"insert":"Orders:"},{"insert":"\n1900 commanders\n1930 all others\n"},{"insert":{"image":"data:image/png;base64,iVBORw0KGgo="}},{"insert":"\n"}]}
                                         """;

    public const string PlaceWarnoDelta = """
                                          {"ops":[{"attributes":{"background":"transparent","bold":true},"insert":"28/11/26"},{"insert":"\n\n"},{"attributes":{"background":"transparent","bold":true},"insert":"Situation:"},{"insert":"\nUKSF will be moving south of FF to secure Lipova Lhota and surrounding positions. This should force the enemy to re-route logistics via Budetice.\n\n"},{"attributes":{"background":"transparent","bold":true},"insert":"Mission"},{"attributes":{"background":"transparent"},"insert":": "},{"insert":"\nCapture Lipova Lhota, ASPIS and Tedrazice"},{"attributes":{"list":"bullet"},"insert":"\n"},{"insert":"\n"},{"attributes":{"background":"transparent","bold":true},"insert":"Orders:"},{"insert":"\n1900 commanders\n1930 all others\n\n"},{"attributes":{"background":"transparent","bold":true},"insert":"General SOM: PLAN MAP"},{"insert":"\n"},{"insert":{"image":"data:image/png;base64,iVBORw0KGgo="}},{"insert":"\n"}]}
                                          """;

    public const string EdenSqm = """
                                  version=54;
                                  class Mission
                                  {
                                  	class Entities
                                  	{
                                  		items=3;
                                  		class Item0
                                  		{
                                  			dataType="Marker";
                                  			position[]={9006.3555,133.73862,6631.54};
                                  			name="marker_23";
                                  			type="MFC_NATO_BLU_INF_PL";
                                  			id=1;
                                  		};
                                  		class Item1
                                  		{
                                  			dataType="Marker";
                                  			position[]={10732.552,18.721001,8977.4355};
                                  			name="mkr_ao";
                                  			text="AO Gliniska";
                                  			markerType="ELLIPSE";
                                  			type="ellipse";
                                  			a=750;
                                  			b=500;
                                  			id=2;
                                  		};
                                  		class Item2
                                  		{
                                  			dataType="Object";
                                  			class PositionInfo
                                  			{
                                  				position[]={7320.8066,57.127769,6321.5444};
                                  			};
                                  			side="West";
                                  			flags=7;
                                  			class Attributes
                                  			{
                                  				isPlayable=1;
                                  			};
                                  			id=3;
                                  			type="B_Soldier_F";
                                  		};
                                  	};
                                  };
                                  """;

    public const string PlayersOnlySqm = """
                                         version=54;
                                         class Mission
                                         {
                                         	class Entities
                                         	{
                                         		items=3;
                                         		class Item0
                                         		{
                                         			dataType="Logic";
                                         			class PositionInfo
                                         			{
                                         				position[]={7000,252.47081,7000};
                                         			};
                                         			name="Jarvis";
                                         			isPlayable=1;
                                         			id=180;
                                         			type="HeadlessClient_F";
                                         		};
                                         		class Item1
                                         		{
                                         			dataType="Object";
                                         			class PositionInfo
                                         			{
                                         				position[]={7300,57.1,6300};
                                         			};
                                         			class Attributes
                                         			{
                                         				isPlayable=1;
                                         			};
                                         			id=3;
                                         			type="B_Soldier_F";
                                         		};
                                         		class Item2
                                         		{
                                         			dataType="Object";
                                         			class PositionInfo
                                         			{
                                         				position[]={7340,57.1,6340};
                                         			};
                                         			class Attributes
                                         			{
                                         				isPlayer=1;
                                         			};
                                         			id=4;
                                         			type="B_Soldier_F";
                                         		};
                                         	};
                                         };
                                         """;

    public const string LegacySqm = """
                                    version=11;
                                    class Mission
                                    {
                                    	addOns[]=
                                    	{
                                    		"pja310"
                                    	};
                                    	class Markers
                                    	{
                                    		items=1;
                                    		class Item0
                                    		{
                                    			position[]={19447.301,3.2732391,19256.711};
                                    			name="AO";
                                    			type="Empty";
                                    			markerType="RECTANGLE";
                                    			a=400;
                                    			b=600;
                                    		};
                                    	};
                                    };
                                    """;

    public static DomainTerrain Terrain() =>
        new()
        {
            Name = "brf_sumava",
            WorldSize = 20480,
            Grid = new TerrainGrid(0, 20480, 100, -100, 3, 3),
            Places =
            [
                new TerrainPlace("Lipová Lhota", "NameVillage", 5000, 6000, 300),
                new TerrainPlace("Tědražice", "NameVillage", 6000, 6000, 200),
                new TerrainPlace("Budětice", "NameCity", 9000, 2000, 500),
                new TerrainPlace("Gliniska", "NameVillage", 10500, 9000, 300),
                new TerrainPlace("Krasno", "NameVillage", 4600, 11200, 300),
                new TerrainPlace("Malý Bor", "NameVillage", 9000, 9500, 300),
                new TerrainPlace("Hill", "Hill", 4510, 11230, 0)
            ]
        };
}
