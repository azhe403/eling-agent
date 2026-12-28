namespace Eling.Desktop.Models;

/// <summary>Why a backend call did not succeed, as far as the user has to know.</summary>
public enum ApiFailure
{
    None,

    /// <summary>The backend does not have this route: it is older than this app.</summary>
    Unsupported,
    NotFound,
    Conflict,
    Rejected,
    Unreachable,

    /// <summary>Cloudflare Access refused the instance's service token before Eling answered.</summary>
    AccessRefused
}

/// <summary>A backend call that keeps the reason it failed, so the page can say it beside the control.</summary>
public sealed record ApiResult<T>(
    T? Value,
    ApiFailure Failure = ApiFailure.None,
    string Error = "")
{
    public bool IsSuccess => Failure == ApiFailure.None;
}
