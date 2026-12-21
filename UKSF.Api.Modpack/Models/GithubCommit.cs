namespace UKSF.Api.Modpack.Models;

public class GithubCommit
{
    public string After { get; set; }
    public string Author { get; set; }
    public string BaseBranch { get; set; }
    public string Before { get; set; }
    public string Branch { get; set; }
    public string Message { get; set; }

    public GithubCommit Copy() => Clone();

    public GithubCommit Clone()
    {
        return new GithubCommit
        {
            After = After,
            Author = Author,
            BaseBranch = BaseBranch,
            Before = Before,
            Branch = Branch,
            Message = Message
        };
    }
}
