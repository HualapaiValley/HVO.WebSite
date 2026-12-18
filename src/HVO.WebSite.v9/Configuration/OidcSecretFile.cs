using HVO.Edge.Contracts;

namespace HVO.WebSite.v9.Configuration;

internal static class OidcSecretFile
{
    private const string InvalidFile = "Oidc:ClientSecretFile must refer to a readable, non-empty regular file.";

    public static string Read(string path)
    {
        string secret;
        try
        {
            using var stream = RegularSecretFile.OpenRead(Path.GetFullPath(path), allowSymbolicLinks: true);
            using var reader = new StreamReader(stream);
            secret = reader.ReadToEnd().Trim();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException
            or NotSupportedException or EntryPointNotFoundException)
        {
            // I/O exceptions can expose configuration values through paths or inner exceptions.
            throw new InvalidOperationException(InvalidFile);
        }

        return secret.Length > 0 ? secret : throw new InvalidOperationException(InvalidFile);
    }
}
