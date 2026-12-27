using System;
using System.Collections.Generic;
using System.Linq;
using Eling.Core.Apiker;
using ReactiveUI;
using ReactiveUI.Reactive;

namespace Eling.Desktop.Models;

/// <summary>The outcome of one run as the response card shows it.</summary>
public sealed class ApikerResponse : ReactiveObject
{
    private readonly ApikerRunResult? _runResult;
    private bool _isRaw;

    /// <summary>A null result means the backend could not be asked.</summary>
    public ApikerResponse(ApikerRunResult? result, string curl, byte[]? bytes = null)
    {
        _runResult = result;
        Curl = curl;
        Bytes = bytes;
        Headers = result?.Headers.ToList() ?? [];
        PrettyBody = ApikerJson.Pretty(result?.Body ?? "");
        ContentType = HeaderValue("content-type") ?? "";
        DownloadFileName = result is { IsBinary: true }
            ? ApikerDownload.FileNameFor(HeaderValue("content-disposition"), ContentType, result.StatusCode)
            : "";
    }

    public bool IsFailure => _runResult is null || !_runResult.Ok && _runResult.StatusCode == 0;

    public bool IsAnswer => !IsFailure;

    public string FailureTitle => _runResult?.TimedOut == true ? "Request timed out" : "Request failed";

    public string Error => _runResult?.Error ?? (_runResult is null ? "Failed to send the request." : "");

    public string NoResponseText => $"No response after {_runResult?.DurationMs ?? 0} ms.";

    public string StatusText => $"{_runResult?.StatusCode} {_runResult?.ReasonPhrase}";

    public bool IsSuccess => _runResult?.StatusCode < 300;

    public bool IsRedirect => _runResult?.StatusCode is >= 300 and < 400;

    public bool IsClientError => _runResult?.StatusCode is >= 400 and < 500;

    public bool IsServerError => _runResult?.StatusCode >= 500;

    public string DurationText => $"{_runResult?.DurationMs} ms";

    public IReadOnlyList<KeyValuePair<string, string>> Headers { get; }

    public string HeadersTitle => $"Headers ({Headers.Count})";

    public string Body => _runResult?.Body ?? "";

    public string PrettyBody { get; }

    public bool IsRaw
    {
        get => _isRaw;
        set
        {
            this.RaiseAndSetIfChanged(ref _isRaw, value);
            this.RaisePropertyChanged(nameof(IsPretty));
            this.RaisePropertyChanged(nameof(ShownBody));
        }
    }

    public bool IsPretty => !IsRaw;

    public string ShownBody => IsRaw ? Body : PrettyBody;

    /// <summary>The file extension the body is coloured as; empty for plain text.</summary>
    public string Language =>
        ContentType.Contains("json", StringComparison.OrdinalIgnoreCase) || Body.TrimStart().StartsWith('{') || Body.TrimStart().StartsWith('[') ? ".json"
        : ContentType.Contains("html", StringComparison.OrdinalIgnoreCase) ? ".html"
        : ContentType.Contains("xml", StringComparison.OrdinalIgnoreCase) ? ".xml"
        : "";

    public bool IsBinary => _runResult?.IsBinary == true;

    public bool HasText => !IsBinary && Body.Length > 0;

    public bool IsEmpty => !IsBinary && Body.Length == 0;

    public bool IsTruncated => _runResult?.BodyTruncated == true;

    public byte[]? Bytes { get; }

    public bool HasBytes => Bytes is { Length: > 0 };

    public bool IsBinaryHidden => IsBinary && !HasBytes;

    public string ContentType { get; }

    public bool IsImage => IsBinary && ContentType.StartsWith("image/", StringComparison.OrdinalIgnoreCase);

    public bool IsPdf => IsBinary && string.Equals(ContentType.Split(';')[0].Trim(), "application/pdf", StringComparison.OrdinalIgnoreCase);

    public byte[]? ImageBytes => IsImage ? Bytes : null;

    public string SizeText => Bytes is { } bytes ? ApikerDownload.FormatBytes(bytes.Length) : "";

    public string DownloadFileName { get; }

    public string Curl { get; }

    public bool HasCurl => Curl.Length > 0;

    private string? HeaderValue(string name)
    {
        var value = Headers.FirstOrDefault(pair => string.Equals(pair.Key, name, StringComparison.OrdinalIgnoreCase)).Value?.Trim();
        return string.IsNullOrEmpty(value) ? null : value;
    }
}
