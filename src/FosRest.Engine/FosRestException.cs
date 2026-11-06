using System.Net;

namespace FosRest.Engine;

/// <summary>A FosRest failure that is not an HTTP error response: unknown engine, missing session, bad configuration.</summary>
public class FosRestException : Exception
{
    public FosRestException(string message) : base(message) { }
    public FosRestException(string message, Exception? inner) : base(message, inner) { }
}

/// <summary>A request that got an error status back, or no response at all.</summary>
public class FosRestApiException : FosRestException
{
    public FosRestApiException(
        string engine, HttpMethod method, string requestUri, HttpStatusCode? statusCode,
        string? errorCode, string? errorMessage, string? responseBody, Exception? inner = null)
        : base(BuildMessage(engine, requestUri, statusCode, errorCode, errorMessage, inner), inner)
    {
        Engine = engine;
        Method = method;
        RequestUri = requestUri;
        StatusCode = statusCode;
        ErrorCode = errorCode;
        ErrorMessage = errorMessage;
        ResponseBody = responseBody;
    }

    public string Engine { get; }
    public HttpMethod Method { get; }
    /// <summary>The URL requested, without any query-string credential.</summary>
    public string RequestUri { get; }
    /// <summary>Null when no response arrived (DNS, refused connection, TLS, timeout).</summary>
    public HttpStatusCode? StatusCode { get; }
    public string? ErrorCode { get; }
    public string? ErrorMessage { get; }
    public string? ResponseBody { get; }

    /// <summary>No HTTP response arrived at all - usually a wrong base URL.</summary>
    public bool IsConnectionFailure => StatusCode is null;

    private static string BuildMessage(string engine, string uri, HttpStatusCode? status, string? code, string? message, Exception? inner)
    {
        if (status is null) return $"{engine} API request to '{uri}' failed: {inner?.Message}";
        var details = string.Join(" - ", new[] { code, message }.Where(s => !string.IsNullOrEmpty(s)));
        return $"{engine} API request failed with status code '{(int)status} ({status})'."
            + (details.Length > 0 ? $" Error details: {details}" : string.Empty);
    }
}

/// <summary>Signing in or refreshing a token failed.</summary>
public class FosRestAuthException : FosRestException
{
    public FosRestAuthException(string message, string? errorCode = null, Exception? inner = null) : base(message, inner)
    {
        ErrorCode = errorCode;
    }

    /// <summary>The OAuth2 <c>error</c> value, when the token endpoint sent one.</summary>
    public string? ErrorCode { get; }
}
