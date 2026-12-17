using System.Text.Encodings.Web;
using HVO.WebSite.v9.Configuration;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.WebUtilities;

namespace HVO.WebSite.v9.Infrastructure;

internal static class AuthenticationEndpoints
{
    public static void MapAuthenticationEndpoints(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet("/auth/login", (HttpContext context, string? returnUrl) =>
            IsLocalReturnUrl(returnUrl)
                ? Results.Challenge(new AuthenticationProperties { RedirectUri = Destination(context, returnUrl) },
                    [OidcAuthentication.OidcScheme])
                : Results.BadRequest("returnUrl must be a local URL."))
            .AllowAnonymous();

        endpoints.MapGet("/auth/logout", ConfirmSignOut).AllowAnonymous();
        endpoints.MapPost("/auth/logout", SignOutAsync).AllowAnonymous();
    }

    private static IResult ConfirmSignOut(HttpContext context, IAntiforgery antiforgery, string? returnUrl)
    {
        if (!IsLocalReturnUrl(returnUrl))
            return Results.BadRequest("returnUrl must be a local URL.");

        if (context.User.Identity?.IsAuthenticated != true)
            return Results.LocalRedirect(Destination(context, returnUrl));

        var tokens = antiforgery.GetAndStoreTokens(context);
        var encoder = HtmlEncoder.Default;
        var action = QueryHelpers.AddQueryString(context.Request.PathBase + "/auth/logout",
            "returnUrl", Destination(context, returnUrl));
        return Results.Content($"""
            <!DOCTYPE html>
            <html lang="en">
            <head><meta charset="utf-8"><meta name="viewport" content="width=device-width, initial-scale=1"><title>Sign out</title></head>
            <body>
                <h1>Sign out</h1>
                <form method="post" action="{encoder.Encode(action)}">
                    <input type="hidden" name="{encoder.Encode(tokens.FormFieldName)}" value="{encoder.Encode(tokens.RequestToken!)}">
                    <button type="submit">Sign out</button>
                    <a href="{encoder.Encode(Destination(context, returnUrl))}">Cancel</a>
                </form>
            </body>
            </html>
            """, "text/html");
    }

    private static async Task<IResult> SignOutAsync(HttpContext context, IAntiforgery antiforgery, string? returnUrl)
    {
        if (!IsLocalReturnUrl(returnUrl))
            return Results.BadRequest("returnUrl must be a local URL.");

        if (!await antiforgery.IsRequestValidAsync(context))
            return Results.BadRequest("A valid antiforgery token is required.");

        return Results.SignOut(new AuthenticationProperties { RedirectUri = Destination(context, returnUrl) },
            [OidcAuthentication.CookieScheme, OidcAuthentication.OidcScheme]);
    }

    private static string Destination(HttpContext context, string? returnUrl) =>
        returnUrl ?? context.Request.PathBase + "/";

    private static bool IsLocalReturnUrl(string? value)
    {
        if (value is null)
            return true;
        if (value.Length == 0 || value[0] != '/' || value.Any(char.IsControl))
            return false;

        var path = Uri.UnescapeDataString(value.Split('?', '#')[0]);
        return !path.StartsWith("//", StringComparison.Ordinal) && !path.Contains('\\') && !path.Any(char.IsControl);
    }
}
