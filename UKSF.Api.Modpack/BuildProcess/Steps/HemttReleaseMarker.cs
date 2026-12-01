namespace UKSF.Api.Modpack.BuildProcess.Steps;

public static class HemttReleaseMarker
{
    public static string PathFor(string sourcePath)
    {
        return Path.Join(sourcePath, ".hemttout", "uksf-release-commit");
    }

    public static string Read(string sourcePath)
    {
        var path = PathFor(sourcePath);
        return File.Exists(path) ? File.ReadAllText(path).Trim() : null;
    }

    public static void Clear(string sourcePath)
    {
        var path = PathFor(sourcePath);
        if (File.Exists(path))
        {
            File.Delete(path);
        }
    }

    public static void Write(string sourcePath, string commit)
    {
        var path = PathFor(sourcePath);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, commit);
    }
}
