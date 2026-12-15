using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace MarvinMcp.Auth;

public sealed record ClientRecord(string ClientId, string ClientName, IReadOnlyList<string> RedirectUris, string Source, long CreatedAt);

public sealed record GrantRecord(string Id, string? Label, string ClientId, byte[] ApiTokenEncrypted, byte[]? FullTokenEncrypted, long CreatedAt, long? RevokedAt);

public sealed record AuthCodeRecord(string CodeHash, string ClientId, string RedirectUri, string CodeChallenge, string Resource, string GrantId, long ExpiresAt, long? UsedAt);

public sealed record AccessTokenRecord(string TokenHash, string GrantId, string ClientId, string? CodeHash, long ExpiresAt, long? RevokedAt);

public sealed record RefreshTokenRecord(string TokenHash, string GrantId, string ClientId, string? CodeHash, long ExpiresAt, long? RotatedAt, long? RevokedAt);

public sealed record ConnectionListItem(string Id, string? Label, string ClientName, bool HasFullToken, long CreatedAt, bool Revoked);

/// <summary>SQLite storage for OAuth clients, connections, authorization codes, and tokens.</summary>
public sealed class AuthStore
{
    private readonly string _connectionString;

    public AuthStore(string dbPath)
    {
        var directory = Path.GetDirectoryName(dbPath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }
        _connectionString = new SqliteConnectionStringBuilder { DataSource = dbPath }.ToString();
    }

    public void Initialize()
    {
        using var connection = Open();
        using (var wal = connection.CreateCommand())
        {
            wal.CommandText = "PRAGMA journal_mode=WAL;";
            wal.ExecuteScalar();
        }
        using var command = connection.CreateCommand();
        command.CommandText = """
            CREATE TABLE IF NOT EXISTS clients (
                client_id TEXT PRIMARY KEY,
                client_name TEXT NOT NULL,
                redirect_uris TEXT NOT NULL,
                source TEXT NOT NULL,
                created_at INTEGER NOT NULL
            );
            CREATE TABLE IF NOT EXISTS grants (
                id TEXT PRIMARY KEY,
                label TEXT NULL,
                client_id TEXT NOT NULL,
                api_token_encrypted BLOB NOT NULL,
                full_token_encrypted BLOB NULL,
                created_at INTEGER NOT NULL,
                revoked_at INTEGER NULL
            );
            CREATE TABLE IF NOT EXISTS auth_codes (
                code_hash TEXT PRIMARY KEY,
                client_id TEXT NOT NULL,
                redirect_uri TEXT NOT NULL,
                code_challenge TEXT NOT NULL,
                resource TEXT NOT NULL,
                grant_id TEXT NOT NULL,
                expires_at INTEGER NOT NULL,
                used_at INTEGER NULL
            );
            CREATE TABLE IF NOT EXISTS access_tokens (
                token_hash TEXT PRIMARY KEY,
                grant_id TEXT NOT NULL,
                client_id TEXT NOT NULL,
                code_hash TEXT NULL,
                expires_at INTEGER NOT NULL,
                revoked_at INTEGER NULL
            );
            CREATE TABLE IF NOT EXISTS refresh_tokens (
                token_hash TEXT PRIMARY KEY,
                grant_id TEXT NOT NULL,
                client_id TEXT NOT NULL,
                code_hash TEXT NULL,
                expires_at INTEGER NOT NULL,
                rotated_at INTEGER NULL,
                revoked_at INTEGER NULL
            );
            CREATE INDEX IF NOT EXISTS ix_grants_client ON grants(client_id);
            CREATE INDEX IF NOT EXISTS ix_access_grant ON access_tokens(grant_id);
            CREATE INDEX IF NOT EXISTS ix_refresh_grant ON refresh_tokens(grant_id);
            """;
        command.ExecuteNonQuery();
    }

    public void UpsertClient(ClientRecord client)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO clients (client_id, client_name, redirect_uris, source, created_at)
            VALUES ($id, $name, $uris, $source, $created)
            ON CONFLICT(client_id) DO UPDATE SET
                client_name = excluded.client_name,
                redirect_uris = excluded.redirect_uris,
                source = excluded.source
            """;
        command.Parameters.AddWithValue("$id", client.ClientId);
        command.Parameters.AddWithValue("$name", client.ClientName);
        command.Parameters.AddWithValue("$uris", JsonSerializer.Serialize(client.RedirectUris));
        command.Parameters.AddWithValue("$source", client.Source);
        command.Parameters.AddWithValue("$created", client.CreatedAt);
        command.ExecuteNonQuery();
    }

    public ClientRecord? GetClient(string clientId)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT client_id, client_name, redirect_uris, source, created_at FROM clients WHERE client_id = $id";
        command.Parameters.AddWithValue("$id", clientId);
        using var reader = command.ExecuteReader();
        if (!reader.Read())
        {
            return null;
        }
        var uris = JsonSerializer.Deserialize<List<string>>(reader.GetString(2)) ?? [];
        return new ClientRecord(reader.GetString(0), reader.GetString(1), uris, reader.GetString(3), reader.GetInt64(4));
    }

    public void CreateGrant(string id, string? label, string clientId, byte[] apiTokenEncrypted, byte[]? fullTokenEncrypted, long createdAt)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO grants (id, label, client_id, api_token_encrypted, full_token_encrypted, created_at, revoked_at)
            VALUES ($id, $label, $client, $api, $full, $created, NULL)
            """;
        command.Parameters.AddWithValue("$id", id);
        command.Parameters.AddWithValue("$label", (object?)label ?? DBNull.Value);
        command.Parameters.AddWithValue("$client", clientId);
        command.Parameters.AddWithValue("$api", apiTokenEncrypted);
        command.Parameters.AddWithValue("$full", (object?)fullTokenEncrypted ?? DBNull.Value);
        command.Parameters.AddWithValue("$created", createdAt);
        command.ExecuteNonQuery();
    }

    public GrantRecord? GetGrant(string id)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT id, label, client_id, api_token_encrypted, full_token_encrypted, created_at, revoked_at FROM grants WHERE id = $id";
        command.Parameters.AddWithValue("$id", id);
        using var reader = command.ExecuteReader();
        if (!reader.Read())
        {
            return null;
        }
        return new GrantRecord(
            reader.GetString(0),
            reader.IsDBNull(1) ? null : reader.GetString(1),
            reader.GetString(2),
            reader.GetFieldValue<byte[]>(3),
            reader.IsDBNull(4) ? null : reader.GetFieldValue<byte[]>(4),
            reader.GetInt64(5),
            reader.IsDBNull(6) ? null : reader.GetInt64(6));
    }

    public void CreateAuthCode(AuthCodeRecord code)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO auth_codes (code_hash, client_id, redirect_uri, code_challenge, resource, grant_id, expires_at, used_at)
            VALUES ($hash, $client, $redirect, $challenge, $resource, $grant, $expires, NULL)
            """;
        command.Parameters.AddWithValue("$hash", code.CodeHash);
        command.Parameters.AddWithValue("$client", code.ClientId);
        command.Parameters.AddWithValue("$redirect", code.RedirectUri);
        command.Parameters.AddWithValue("$challenge", code.CodeChallenge);
        command.Parameters.AddWithValue("$resource", code.Resource);
        command.Parameters.AddWithValue("$grant", code.GrantId);
        command.Parameters.AddWithValue("$expires", code.ExpiresAt);
        command.ExecuteNonQuery();
    }

    public AuthCodeRecord? GetAuthCode(string codeHash)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT code_hash, client_id, redirect_uri, code_challenge, resource, grant_id, expires_at, used_at FROM auth_codes WHERE code_hash = $hash";
        command.Parameters.AddWithValue("$hash", codeHash);
        using var reader = command.ExecuteReader();
        if (!reader.Read())
        {
            return null;
        }
        return new AuthCodeRecord(
            reader.GetString(0),
            reader.GetString(1),
            reader.GetString(2),
            reader.GetString(3),
            reader.GetString(4),
            reader.GetString(5),
            reader.GetInt64(6),
            reader.IsDBNull(7) ? null : reader.GetInt64(7));
    }

    public bool TryMarkAuthCodeUsed(string codeHash, long now)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = "UPDATE auth_codes SET used_at = $now WHERE code_hash = $hash AND used_at IS NULL";
        command.Parameters.AddWithValue("$now", now);
        command.Parameters.AddWithValue("$hash", codeHash);
        return command.ExecuteNonQuery() == 1;
    }

    public void AddAccessToken(string tokenHash, string grantId, string clientId, string? codeHash, long expiresAt)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO access_tokens (token_hash, grant_id, client_id, code_hash, expires_at, revoked_at)
            VALUES ($hash, $grant, $client, $code, $expires, NULL)
            """;
        command.Parameters.AddWithValue("$hash", tokenHash);
        command.Parameters.AddWithValue("$grant", grantId);
        command.Parameters.AddWithValue("$client", clientId);
        command.Parameters.AddWithValue("$code", (object?)codeHash ?? DBNull.Value);
        command.Parameters.AddWithValue("$expires", expiresAt);
        command.ExecuteNonQuery();
    }

    public void AddRefreshToken(string tokenHash, string grantId, string clientId, string? codeHash, long expiresAt)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO refresh_tokens (token_hash, grant_id, client_id, code_hash, expires_at, rotated_at, revoked_at)
            VALUES ($hash, $grant, $client, $code, $expires, NULL, NULL)
            """;
        command.Parameters.AddWithValue("$hash", tokenHash);
        command.Parameters.AddWithValue("$grant", grantId);
        command.Parameters.AddWithValue("$client", clientId);
        command.Parameters.AddWithValue("$code", (object?)codeHash ?? DBNull.Value);
        command.Parameters.AddWithValue("$expires", expiresAt);
        command.ExecuteNonQuery();
    }

    public AccessTokenRecord? GetAccessToken(string tokenHash)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT token_hash, grant_id, client_id, code_hash, expires_at, revoked_at FROM access_tokens WHERE token_hash = $hash";
        command.Parameters.AddWithValue("$hash", tokenHash);
        using var reader = command.ExecuteReader();
        if (!reader.Read())
        {
            return null;
        }
        return new AccessTokenRecord(
            reader.GetString(0),
            reader.GetString(1),
            reader.GetString(2),
            reader.IsDBNull(3) ? null : reader.GetString(3),
            reader.GetInt64(4),
            reader.IsDBNull(5) ? null : reader.GetInt64(5));
    }

    public RefreshTokenRecord? GetRefreshToken(string tokenHash)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT token_hash, grant_id, client_id, code_hash, expires_at, rotated_at, revoked_at FROM refresh_tokens WHERE token_hash = $hash";
        command.Parameters.AddWithValue("$hash", tokenHash);
        using var reader = command.ExecuteReader();
        if (!reader.Read())
        {
            return null;
        }
        return new RefreshTokenRecord(
            reader.GetString(0),
            reader.GetString(1),
            reader.GetString(2),
            reader.IsDBNull(3) ? null : reader.GetString(3),
            reader.GetInt64(4),
            reader.IsDBNull(5) ? null : reader.GetInt64(5),
            reader.IsDBNull(6) ? null : reader.GetInt64(6));
    }

    public bool MarkRefreshRotated(string tokenHash, long now)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            UPDATE refresh_tokens SET rotated_at = $now
            WHERE token_hash = $hash AND rotated_at IS NULL AND revoked_at IS NULL
            """;
        command.Parameters.AddWithValue("$now", now);
        command.Parameters.AddWithValue("$hash", tokenHash);
        return command.ExecuteNonQuery() == 1;
    }

    public bool RevokeAccessToken(string tokenHash, long now)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = "UPDATE access_tokens SET revoked_at = $now WHERE token_hash = $hash AND revoked_at IS NULL";
        command.Parameters.AddWithValue("$now", now);
        command.Parameters.AddWithValue("$hash", tokenHash);
        return command.ExecuteNonQuery() == 1;
    }

    public void RevokeGrant(string grantId, long now)
    {
        using var connection = Open();
        using var transaction = connection.BeginTransaction();
        Execute(connection, transaction, "UPDATE grants SET revoked_at = $now WHERE id = $grant AND revoked_at IS NULL", ("$now", now), ("$grant", grantId));
        Execute(connection, transaction, "UPDATE access_tokens SET revoked_at = $now WHERE grant_id = $grant AND revoked_at IS NULL", ("$now", now), ("$grant", grantId));
        Execute(connection, transaction, "UPDATE refresh_tokens SET revoked_at = $now WHERE grant_id = $grant AND revoked_at IS NULL", ("$now", now), ("$grant", grantId));
        Execute(connection, transaction, "DELETE FROM auth_codes WHERE grant_id = $grant AND used_at IS NULL", ("$grant", grantId));
        transaction.Commit();
    }

    public void RevokeIssuedByCode(string codeHash, long now)
    {
        using var connection = Open();
        using var transaction = connection.BeginTransaction();
        Execute(connection, transaction, "UPDATE access_tokens SET revoked_at = $now WHERE code_hash = $code AND revoked_at IS NULL", ("$now", now), ("$code", codeHash));
        Execute(connection, transaction, "UPDATE refresh_tokens SET revoked_at = $now WHERE code_hash = $code AND revoked_at IS NULL", ("$now", now), ("$code", codeHash));
        transaction.Commit();
    }

    public IReadOnlyList<ConnectionListItem> ListConnections()
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT g.id, g.label, COALESCE(c.client_name, g.client_id), g.full_token_encrypted IS NOT NULL, g.created_at, g.revoked_at
            FROM grants g LEFT JOIN clients c ON c.client_id = g.client_id
            ORDER BY g.created_at, g.id
            """;
        using var reader = command.ExecuteReader();
        var items = new List<ConnectionListItem>();
        while (reader.Read())
        {
            items.Add(new ConnectionListItem(
                reader.GetString(0),
                reader.IsDBNull(1) ? null : reader.GetString(1),
                reader.GetString(2),
                reader.GetInt64(3) != 0,
                reader.GetInt64(4),
                !reader.IsDBNull(5)));
        }
        return items;
    }

    public bool RevokeConnection(string id, long now)
    {
        using var connection = Open();
        using var transaction = connection.BeginTransaction();
        using (var check = connection.CreateCommand())
        {
            check.Transaction = transaction;
            check.CommandText = "SELECT revoked_at FROM grants WHERE id = $id";
            check.Parameters.AddWithValue("$id", id);
            using var reader = check.ExecuteReader();
            if (!reader.Read() || !reader.IsDBNull(0))
            {
                return false;
            }
        }
        Execute(connection, transaction, "UPDATE grants SET revoked_at = $now WHERE id = $id AND revoked_at IS NULL", ("$now", now), ("$id", id));
        Execute(connection, transaction, "UPDATE access_tokens SET revoked_at = $now WHERE grant_id = $id AND revoked_at IS NULL", ("$now", now), ("$id", id));
        Execute(connection, transaction, "UPDATE refresh_tokens SET revoked_at = $now WHERE grant_id = $id AND revoked_at IS NULL", ("$now", now), ("$id", id));
        Execute(connection, transaction, "DELETE FROM auth_codes WHERE grant_id = $id AND used_at IS NULL", ("$id", id));
        transaction.Commit();
        return true;
    }

    private SqliteConnection Open()
    {
        var connection = new SqliteConnection(_connectionString);
        connection.Open();
        return connection;
    }

    private static void Execute(SqliteConnection connection, SqliteTransaction transaction, string sql, params (string Name, object Value)[] parameters)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }
        command.ExecuteNonQuery();
    }
}
