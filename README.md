# Amazing Marvin MCP Server

An [MCP](https://modelcontextprotocol.io) server for Amazing Marvin. It lets AI assistants read your Marvin tasks and projects, mark tasks done, and capture tasks in a batch.

The server is an ASP.NET Core app in C# (.NET 10). It speaks Streamable HTTP and has its own OAuth 2.1 login. On the login page, the user enters a Marvin API token. The server encrypts the token and stores it for that connection.

See [docs/spec.md](docs/spec.md) for the full specification and [ROADMAP.md](ROADMAP.md) for planned work.

## Current status

v1 is running and tested with ChatGPT and Claude (Claude.ai and Claude Desktop). The current build has 14 tools.

- MCP endpoint: `POST /mcp` (stateless Streamable HTTP).
- OAuth 2.1 login with PKCE, Client ID Metadata Documents, and Dynamic Client Registration.
- One connection per Marvin API key. Each connection can be revoked on its own.
- Optional full access token for `get_doc`.
- One rate limiter and one cache per connection.
- SQLite storage and a small CLI to list and revoke connections.
- Docker image with a health check.

## Tools

| Tool | What it does | Needs full token |
| --- | --- | --- |
| `test_connection` | Checks the Marvin API token. Returns `ok`, `limitedTokenValid`, and `fullTokenConfigured`. | No |
| `get_today` | Lists items scheduled for a day (default today). | No |
| `get_due` | Lists open items due on or before a day (default today). | No |
| `get_completed` | Lists completed tasks for a day (default today). | No |
| `get_children` | Lists open child items of a project or category. Use `unassigned` for Inbox. | No |
| `list_categories` | Lists categories and projects. Cached for a short time. | No |
| `list_labels` | Lists labels. Cached for a short time. | No |
| `list_goals` | Lists goals. Cached for a short time. | No |
| `list_time_blocks` | Lists time blocks for a day. Uses an experimental Marvin endpoint. | No |
| `get_tracked_item` | Returns the task that is tracked now, or `null`. | No |
| `get_track_info` | Returns time tracks by task IDs (up to 100) or by date. | No |
| `get_doc` | Reads one raw Marvin document by ID. Uses an experimental endpoint. | Yes |
| `complete_task` | Marks a task done with Marvin's `markDone` endpoint. Uses an experimental endpoint. | No |
| `braindump` | Creates up to 10 tasks from a text list, one title per line. | No |

Details:

- Dates use `YYYY-MM-DD` and the configured local time offset. An omitted date means today in that offset.
- List tools accept `detail` (`brief` or `full`) and `depth` (`1`, a larger integer, or `all`). Results are cut at 200 items.
- Every tool returns `structuredContent` and one text block. The text block has a short summary line, a newline, and the same JSON in compact form.
- `braindump` saves titles exactly as written. It does not parse title shortcuts such as `#project` or `@label`. Labels must already exist and are matched by name. If one task fails, the call stops and reports what was created and what was not attempted. Creates are never retried automatically.
- `get_doc` returns raw documents as they are, including settings documents.
- There are no delete tools.

## Requirements

- Docker, or the .NET 10 SDK for local development.
- A public HTTPS domain name and a reverse proxy that terminates TLS.
- A Marvin account with an API token. A full access token is optional.

## Run with Docker

Build the image:

```sh
docker build -t marvin-mcp:latest .
```

Make an encryption key and keep it safe (for example in a password manager):

```sh
openssl rand -base64 32
```

Run the container:

```sh
docker run -d --name marvin-mcp \
  --restart unless-stopped \
  -p 127.0.0.1:8080:8080 \
  -v marvin-data:/data \
  -e MCP_PUBLIC_URL=https://marvin.example.com \
  -e MCP_ENCRYPTION_KEY='<base64 key>' \
  -e MARVIN_TIMEZONE_OFFSET_MINUTES=60 \
  marvin-mcp:latest
```

Put secrets in an environment file outside the repository or pass them from the host environment. Do not commit them.

Check the server:

```sh
curl http://127.0.0.1:8080/healthz
```

The answer is JSON with `status` and `version`. The health check does not call Marvin and does not need auth.

If you use Docker Compose, map the same port `127.0.0.1:8080:8080` and volume `/data`, and pass the same environment variables to the service. This repository has no Compose file.

## Configuration

All settings come from environment variables. The server fails at startup if a required value is missing or invalid.

| Variable | Required | Default | Meaning |
| --- | --- | --- | --- |
| `MCP_PUBLIC_URL` | Yes | — | Public base URL of this server, for example `https://marvin.example.com`. Used as OAuth issuer and resource URL. Must use `https://`, except `http://localhost` for local tests. No path and no trailing slash. |
| `MCP_ENCRYPTION_KEY` | Yes | — | 32 random bytes in base64. Encrypts Marvin tokens in the database. Generate with `openssl rand -base64 32`. |
| `MCP_DATA_DIR` | No | `/data` | Directory for `marvin.db`. |
| `MCP_ACCESS_TOKEN_TTL_MINUTES` | No | `60` | Access token lifetime. |
| `MCP_REFRESH_TOKEN_TTL_DAYS` | No | `30` | Refresh token lifetime. |
| `MARVIN_BASE_URL` | No | `https://serv.amazingmarvin.com/api` | Marvin API base URL. |
| `MARVIN_TIMEZONE_OFFSET_MINUTES` | No | `0` | Local offset from UTC in minutes, for example `60` for UTC+1. |
| `MARVIN_MIN_REQUEST_INTERVAL_SECONDS` | No | `3` | Minimum gap between Marvin requests. |
| `MARVIN_DAILY_QUERY_LIMIT` | No | `1440` | Maximum Marvin requests per day, per connection. |
| `MARVIN_HTTP_TIMEOUT_SECONDS` | No | `20` | Timeout for one Marvin request. |
| `MARVIN_CACHE_TTL_SECONDS` | No | `300` | Cache lifetime for reference data. |
| `ASPNETCORE_URLS` | No | `http://+:8080` | Listen address inside the container. |

Marvin credentials are never read from the environment. They come only from the login page.

## Reverse proxy

Publish the server behind a TLS reverse proxy on the same host as `MCP_PUBLIC_URL`, and forward to `http://127.0.0.1:8080`.

The proxy must:

- keep the `Host` header and request paths unchanged;
- pass `Authorization`, `Accept`, `Origin`, and all MCP headers unchanged;
- not buffer responses for `/mcp`.

The proxy must route these public paths to the container:

- `/mcp`
- `/oauth/authorize`, `/oauth/token`, `/oauth/register`, `/oauth/revoke`
- `/.well-known/oauth-protected-resource`, `/.well-known/oauth-protected-resource/mcp`
- `/.well-known/oauth-authorization-server`
- `/healthz`

TLS certificates belong to the proxy, not to the image.

## Connect a client

1. Add an MCP connector or server in your client with URL `https://marvin.example.com/mcp` (use your own host).
2. The client reads the OAuth metadata and opens the login page in a browser.
3. Enter your Marvin API token. Enter the full access token only if you need `get_doc`. The connection label is optional.
4. After a successful check with Marvin, the browser returns to the client.

The login page shows the client name and the redirect host. Check that the host is the one you expect before you enter a key.

Access tokens are valid for 60 minutes by default. Refresh tokens are valid for 30 days by default and rotate on each use. If a refresh token is reused, the whole connection is revoked.

## Manage connections

Use the CLI in the running container. It reads the SQLite file directly and does not need the network or `MCP_ENCRYPTION_KEY`.

```sh
docker exec marvin-mcp dotnet MarvinMcp.dll connections list
docker exec marvin-mcp dotnet MarvinMcp.dll connections revoke <id>
```

If your container or Compose service has another name, use that name in place of `marvin-mcp`.

- `connections list` prints a table: `ID`, `LABEL`, `CLIENT`, `FULL TOKEN`, `CREATED`, and `STATUS` (`active` or `revoked`).
- `connections revoke <id>` revokes the connection and all its tokens at once. It exits non-zero if the ID is unknown or already revoked.
- Revocation is immediate. The next MCP request from that connection gets `401`.
- To change a Marvin key, revoke the connection and log in again.

## Storage and security

- The database is `${MCP_DATA_DIR}/marvin.db` and lives on the Docker volume at `/data`.
- OAuth codes and tokens are stored only as SHA-256 hashes.
- Marvin tokens are encrypted with AES-256-GCM using `MCP_ENCRYPTION_KEY`.
- If you lose the encryption key, existing connections are unreadable and every client must log in again.
- If you lose the database, connections and client registrations are lost. Clients register and log in again.
- Revoking the key in Marvin is still the final way to cut off access.
- Tokens are never logged or returned in tool results.
- Tool calls are rate-limited per connection, because Marvin limits API use per account.

## Development

```sh
dotnet build MarvinMcp.slnx
dotnet test MarvinMcp.slnx
```

The tests use no network. CI runs the same build and tests on pushes to `main` and on pull requests (see `.github/workflows/ci.yml`).

To run the server locally:

```sh
export MCP_PUBLIC_URL=http://localhost:8080
export MCP_ENCRYPTION_KEY="$(openssl rand -base64 32)"
export MCP_DATA_DIR="/tmp/marvin-mcp-dev"
export ASPNETCORE_URLS=http://localhost:8080
dotnet run --project src/MarvinMcp/MarvinMcp.csproj
```

The local URL with `http://localhost` is only for tests. Use `https://` in a real deployment.

## Project layout

```
docs/spec.md                          specification
ROADMAP.md                            planned work
src/MarvinMcp/Program.cs              host, configuration, transport, CLI switch
src/MarvinMcp/AppConfig.cs            environment variables and validation
src/MarvinMcp/Auth/                   OAuth metadata, endpoints, login page, token store, encryption
src/MarvinMcp/Cli/                    connections list and revoke
src/MarvinMcp/Tools/                  MCP tools and result helpers
src/MarvinMcp/Marvin/                 API client, projection, limiter, cache
tests/MarvinMcp.Tests/                unit tests
Dockerfile                            multi-stage image build
.github/workflows/ci.yml              build and test workflow
```
