namespace MarvinMcp.Auth;

public static class OAuthDocuments
{
    public static Dictionary<string, object?> ProtectedResource(AppConfig config) => new()
    {
        ["resource"] = config.McpResourceUrl,
        ["authorization_servers"] = new[] { config.PublicUrl },
        ["scopes_supported"] = new[] { "marvin" },
        ["bearer_methods_supported"] = new[] { "header" },
    };

    public static Dictionary<string, object?> AuthorizationServer(AppConfig config) => new()
    {
        ["issuer"] = config.PublicUrl,
        ["authorization_endpoint"] = $"{config.PublicUrl}/oauth/authorize",
        ["token_endpoint"] = $"{config.PublicUrl}/oauth/token",
        ["registration_endpoint"] = $"{config.PublicUrl}/oauth/register",
        ["revocation_endpoint"] = $"{config.PublicUrl}/oauth/revoke",
        ["response_types_supported"] = new[] { "code" },
        ["grant_types_supported"] = new[] { "authorization_code", "refresh_token" },
        ["code_challenge_methods_supported"] = new[] { "S256" },
        ["token_endpoint_auth_methods_supported"] = new[] { "none" },
        ["revocation_endpoint_auth_methods_supported"] = new[] { "none" },
        ["client_id_metadata_document_supported"] = true,
        ["authorization_response_iss_parameter_supported"] = true,
        ["scopes_supported"] = new[] { "marvin" },
    };
}
