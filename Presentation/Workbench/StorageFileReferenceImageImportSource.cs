using AIPromptManager.Workspaces;
using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Windows.Storage;
using Windows.Storage.Streams;

namespace AIPromptManager.Views;

internal sealed class StorageFileReferenceImageImportSource :
    IReferenceImageImportSource
{
    private readonly StorageFile _file;

    public StorageFileReferenceImageImportSource(StorageFile file)
    {
        _file = file ?? throw new ArgumentNullException(nameof(file));
    }

    public string FileName => _file.Name;

    public async ValueTask<Stream> OpenReadAsync(
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        IRandomAccessStreamWithContentType randomAccessStream =
            await _file.OpenReadAsync().AsTask(cancellationToken);
        return randomAccessStream.AsStreamForRead();
    }
}
