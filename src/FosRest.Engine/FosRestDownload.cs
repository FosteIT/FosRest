namespace FosRest.Engine;

/// <summary>
/// An answer that isn't JSON - an image, a PDF, a file's contents - as it came: its bytes, its content type, and the file
/// name the server suggested (<c>Content-Disposition</c>), if any. From <see cref="FosRestClient.DownloadAsync"/>.
/// </summary>
public sealed class FosRestDownload(byte[] content, string? contentType, string? fileName)
{
    public byte[] Content { get; } = content ?? throw new ArgumentNullException(nameof(content));
    /// <summary>The media type, e.g. <c>image/png</c>; null when the server sent none.</summary>
    public string? ContentType { get; } = contentType;
    /// <summary>The file name the server suggested, without any folder; null when it suggested none.</summary>
    public string? FileName { get; } = fileName;
    public int Length => Content.Length;

    /// <summary>Writes the content to <paramref name="path"/>, replacing a file already there.</summary>
    public Task SaveAsync(string path, CancellationToken cancellationToken = default) => File.WriteAllBytesAsync(path, Content, cancellationToken);

    public override string ToString() => $"{FileName ?? "(no name)"} ({ContentType ?? "unknown type"}, {Length} bytes)";
}
