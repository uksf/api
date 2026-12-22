using System.Collections.Concurrent;
using UKSF.Api.Core.Extensions;
using UKSF.Api.Core.Services;
using UKSF.Api.Integrations.Instagram.Models;

namespace UKSF.Api.Integrations.Instagram.Services;

public interface IInstagramService
{
    Task<List<InstagramImage>> GetImagesFromLocalCache();
}

public class InstagramService(IVariablesService variablesService) : IInstagramService
{
    public async Task<List<InstagramImage>> GetImagesFromLocalCache()
    {
        var folder = variablesService.GetVariable("INSTAGRAM_LOCAL_CACHE").AsString();
        if (!Directory.Exists(folder))
        {
            return [];
        }

        var imageFiles = Directory.EnumerateFiles(folder).Shuffle().Take(12);
        var images = new ConcurrentBag<InstagramImage>();
        var tasks = imageFiles.Select(async x =>
            {
                var imageData = await GetImageDataFromLocalCache(x);
                images.Add(new InstagramImage { Id = Path.GetFileNameWithoutExtension(x), Base64 = imageData });
            }
        );
        await Task.WhenAll(tasks);

        return images.ToList();
    }

    private static async Task<string> GetImageDataFromLocalCache(string imagePath)
    {
        return "data:image/jpeg;base64," + Convert.ToBase64String(await File.ReadAllBytesAsync(imagePath));
    }
}
