using System.IO;
using System.Linq;
using FluentAssertions;
using UKSF.Api.ArmaMissions.Exceptions;
using UKSF.Api.ArmaMissions.Services;
using Xunit;

namespace UKSF.Api.ArmaMissions.Tests.Services;

public class SqmParserLimitsTests
{
    private static string NestedText(int depth) => string.Concat(Enumerable.Repeat("class C{", depth)) + string.Concat(Enumerable.Repeat("};", depth));

    [Fact]
    public void Text_nested_past_the_depth_limit_is_a_syntax_error()
    {
        SqmParser.Parse(NestedText(64)).Classes.Should().ContainSingle();

        var act = () => SqmParser.Parse(NestedText(65));

        act.Should().Throw<SqmSyntaxException>().WithMessage("mission file nests deeper than 64");
    }

    [Fact]
    public void Reading_a_member_from_a_pbo_over_the_size_cap_is_refused()
    {
        var path = Path.Combine(Directory.CreateTempSubdirectory("uksf_pbo_cap_").FullName, "big.pbo");
        using (var stream = File.Create(path))
        {
            stream.SetLength(PboReader.MaxReadFileBytes + 1);
        }

        var act = () => PboReader.ReadFile(path, "mission.sqm");

        act.Should().Throw<PboOperationException>().WithMessage("big.pbo is larger than 67108864 bytes");
        Directory.Delete(Path.GetDirectoryName(path)!, true);
    }
}
