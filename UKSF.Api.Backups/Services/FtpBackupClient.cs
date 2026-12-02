using FluentFTP;
using UKSF.Api.Backups.Models;
using UKSF.Api.Core.Exceptions;
using UKSF.Api.Core.Extensions;
using UKSF.Api.Core.Services;

namespace UKSF.Api.Backups.Services;

public interface IFtpBackupClient
{
    bool IsConfigured { get; }
    Task<string> Upload(string localPath, string fileName, CancellationToken cancellationToken = default);
    Task<List<BackupCloudFile>> List(CancellationToken cancellationToken = default);
    Task Delete(string path, CancellationToken cancellationToken = default);
}

public class FtpBackupClient(IVariablesService variablesService) : IFtpBackupClient
{
    private const string DefaultDirectory = "/uksf-backups";
    private const string PartialSuffix = ".partial";

    public bool IsConfigured => !string.IsNullOrWhiteSpace(Variable("BACKUP_FTP_HOST"));

    public async Task<string> Upload(string localPath, string fileName, CancellationToken cancellationToken = default)
    {
        await using var client = await Connect(cancellationToken);

        var directory = Directory();
        var finalPath = $"{directory}/{fileName}";
        var partialPath = finalPath + PartialSuffix;

        var status = await client.UploadFile(localPath, partialPath, FtpRemoteExists.Overwrite, true, FtpVerify.None, null, cancellationToken);
        if (status != FtpStatus.Success)
        {
            throw new UksfException($"Backup upload to FTP failed with status {status}", 500);
        }

        var localBytes = new FileInfo(localPath).Length;
        var remoteBytes = await client.GetFileSize(partialPath, -1, cancellationToken);
        if (remoteBytes != localBytes)
        {
            throw new UksfException($"Backup upload to FTP is incomplete - {remoteBytes} of {localBytes} bytes arrived", 500);
        }

        await client.MoveFile(partialPath, finalPath, FtpRemoteExists.Overwrite, cancellationToken);
        return finalPath;
    }

    public async Task<List<BackupCloudFile>> List(CancellationToken cancellationToken = default)
    {
        await using var client = await Connect(cancellationToken);

        var directory = Directory();
        if (!await client.DirectoryExists(directory, cancellationToken))
        {
            return [];
        }

        var items = await client.GetListing(directory, cancellationToken);
        return items.Where(x => x.Type == FtpObjectType.File)
                    .Select(x => new BackupCloudFile
                        {
                            Id = x.FullName,
                            Name = x.Name,
                            Bytes = x.Size,
                            CreatedUtc = x.Modified
                        }
                    )
                    .ToList();
    }

    public async Task Delete(string path, CancellationToken cancellationToken = default)
    {
        await using var client = await Connect(cancellationToken);
        await client.DeleteFile(path, cancellationToken);
    }

    private async Task<AsyncFtpClient> Connect(CancellationToken cancellationToken)
    {
        var client = new AsyncFtpClient(Required("BACKUP_FTP_HOST"), Required("BACKUP_FTP_USERNAME"), Required("BACKUP_FTP_PASSWORD"))
        {
            Config = { EncryptionMode = FtpEncryptionMode.Explicit, DataConnectionType = FtpDataConnectionType.AutoPassive }
        };

        try
        {
            await client.Connect(cancellationToken);
            return client;
        }
        catch
        {
            await client.DisposeAsync();
            throw;
        }
    }

    private string Directory()
    {
        var directory = Variable("BACKUP_FTP_DIRECTORY");
        return string.IsNullOrWhiteSpace(directory) ? DefaultDirectory : directory.TrimEnd('/');
    }

    private string Variable(string key)
    {
        return variablesService.GetVariable(key).AsStringWithDefault(null);
    }

    private string Required(string key)
    {
        var value = Variable(key);
        if (string.IsNullOrWhiteSpace(value))
        {
            throw new UksfException($"Backup FTP upload is not configured - variable '{key}' is missing", 500);
        }

        return value;
    }
}
