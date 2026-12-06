using System.Net.Http.Headers;

namespace FosRest.Engine;

/// <summary>A file to upload in a <see cref="FosRestMultipartBody"/>: bytes, a stream, or a path read when the request is sent.</summary>
public sealed class FosRestFile
{
    private readonly byte[]? _bytes;
    private readonly Stream? _stream;
    private readonly string? _path;

    public FosRestFile(string fileName, byte[] content, string? contentType = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(fileName);
        FileName = fileName;
        _bytes = content ?? throw new ArgumentNullException(nameof(content));
        ContentType = contentType ?? ContentTypeOf(fileName);
    }

    public FosRestFile(string fileName, Stream content, string? contentType = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(fileName);
        FileName = fileName;
        _stream = content ?? throw new ArgumentNullException(nameof(content));
        ContentType = contentType ?? ContentTypeOf(fileName);
    }

    private FosRestFile(string path)
    {
        _path = path;
        FileName = System.IO.Path.GetFileName(path);
        ContentType = ContentTypeOf(path);
    }

    /// <summary>A file on disk, read when the request is sent. Its content type comes from its extension.</summary>
    public static FosRestFile FromPath(string path)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        var full = System.IO.Path.GetFullPath(path);
        if (!File.Exists(full)) throw new FileNotFoundException($"File '{full}' not found.", full);
        return new FosRestFile(full);
    }

    /// <summary>The name the server is told.</summary>
    public string FileName { get; }
    public string ContentType { get; init; }

    internal async Task<HttpContent> ContentAsync(CancellationToken ct)
    {
        HttpContent content = _bytes is not null ? new ByteArrayContent(_bytes)
            : _stream is not null ? new StreamContent(_stream)
            : new ByteArrayContent(await File.ReadAllBytesAsync(_path!, ct).ConfigureAwait(false));
        content.Headers.ContentType = MediaTypeHeaderValue.Parse(ContentType);
        return content;
    }

    /// <summary>A content type for common file extensions; anything else is <c>application/octet-stream</c>.</summary>
    public static string ContentTypeOf(string fileName) => System.IO.Path.GetExtension(fileName).ToLowerInvariant() switch
    {
        ".txt" or ".log" => "text/plain",
        ".csv" => "text/csv",
        ".htm" or ".html" => "text/html",
        ".json" => "application/json",
        ".xml" => "application/xml",
        ".pdf" => "application/pdf",
        ".zip" => "application/zip",
        ".png" => "image/png",
        ".jpg" or ".jpeg" => "image/jpeg",
        ".gif" => "image/gif",
        ".bmp" => "image/bmp",
        ".svg" => "image/svg+xml",
        ".webp" => "image/webp",
        ".doc" => "application/msword",
        ".docx" => "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
        ".xls" => "application/vnd.ms-excel",
        ".xlsx" => "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
        ".ppt" => "application/vnd.ms-powerpoint",
        ".pptx" => "application/vnd.openxmlformats-officedocument.presentationml.presentation",
        ".msg" => "application/vnd.ms-outlook",
        ".eml" => "message/rfc822",
        _ => "application/octet-stream",
    };
}

/// <summary>
/// A <c>multipart/form-data</c> request body - file uploads and their form fields. Give it as
/// <see cref="FosRestRequest.Body"/>; the engine sets the content type and its boundary.
/// </summary>
public sealed class FosRestMultipartBody
{
    private readonly List<(string Name, string? Value, FosRestFile? File)> _parts = [];

    /// <summary>Adds a form field.</summary>
    public FosRestMultipartBody Add(string name, string value)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        _parts.Add((name, value ?? "", null));
        return this;
    }

    /// <summary>Adds a file.</summary>
    public FosRestMultipartBody Add(string name, FosRestFile file)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        _parts.Add((name, null, file ?? throw new ArgumentNullException(nameof(file))));
        return this;
    }

    /// <summary>The parts' names, in order.</summary>
    public IReadOnlyList<string> Names => _parts.Select(p => p.Name).ToList();

    /// <summary>The body's bytes and its content type, boundary included.</summary>
    internal async Task<(byte[] Body, string ContentType)> EncodeAsync(CancellationToken ct)
    {
        using var content = new MultipartFormDataContent("fosrest-" + Guid.NewGuid().ToString("N"));
        foreach (var (name, value, file) in _parts)
        {
            if (file is null) content.Add(new StringContent(value!), name);
            else content.Add(await file.ContentAsync(ct).ConfigureAwait(false), name, file.FileName);
        }
        var bytes = await content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
        return (bytes, content.Headers.ContentType!.ToString());
    }
}
