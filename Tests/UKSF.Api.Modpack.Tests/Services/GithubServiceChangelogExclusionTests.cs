using System;
using System.Collections.Generic;
using FluentAssertions;
using Octokit;
using UKSF.Api.Modpack.Services;
using Xunit;

namespace UKSF.Api.Modpack.Tests.Services;

public class GithubServiceChangelogExclusionTests
{
    private static Issue CreateIssue(string title, int number, params string[] labelNames)
    {
        var labels = new List<Label>();
        for (var i = 0; i < labelNames.Length; i++)
        {
            labels.Add(new Label(i, "", labelNames[i], "", "", "", false));
        }

        return new Issue(
            "",
            $"https://github.com/uksf/modpack/issues/{number}",
            "",
            "",
            number,
            ItemState.Open,
            title,
            null,
            null,
            null,
            labels,
            null,
            null,
            null,
            0,
            null,
            null,
            DateTimeOffset.UtcNow,
            null,
            number,
            "",
            false,
            null,
            null,
            null,
            null
        );
    }

    [Theory]
    [InlineData("type/bug", "fault/bi")]
    [InlineData("type/bug", "fault/other mod")]
    [InlineData("type/bug", "type/by design")]
    [InlineData("type/feature", "type/cleanup")]
    public void BuildChangelog_excludes_issue_when_any_label_is_excluded(string includeLabel, string excludeLabel)
    {
        var issues = new List<Issue> { CreateIssue("Excluded issue", 1, includeLabel, excludeLabel), CreateIssue("Included issue", 2, includeLabel) };

        var result = GithubService.BuildChangelog(issues, []);

        result.Should().NotContain("Excluded issue");
        result.Should().Contain("Included issue");
    }
}
