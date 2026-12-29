namespace Conduit.Server;

/// <summary>The error answers of the API. <c>code</c> is part of the contract with the client.</summary>
internal static class Problems
{
    public static IResult NoAccess() =>
        Create(StatusCodes.Status403Forbidden, "no_access", "You do not have access to any folder.");

    public static IResult GroupsUnavailable() =>
        Create(StatusCodes.Status503ServiceUnavailable, "groups_unavailable", "Your access cannot be checked right now.");

    public static IResult DatabaseUnavailable() =>
        Create(StatusCodes.Status503ServiceUnavailable, "database_unavailable", "The database is not available right now.");

    public static IResult NotConfigured() =>
        Create(StatusCodes.Status503ServiceUnavailable, "not_configured", "This server is not set up yet.");

    private static IResult Create(int status, string code, string title) =>
        Results.Problem(statusCode: status, title: title, extensions: new Dictionary<string, object?> { ["code"] = code });
}
