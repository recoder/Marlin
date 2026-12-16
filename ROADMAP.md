# Roadmap

No dates yet. The order below is a guide, not a commitment. Changes to `docs/spec.md` are discussed before any work starts.

## Current v1

### Server and transport

- ASP.NET Core app on .NET 10, in Docker.
- Stateless Streamable HTTP endpoint at `POST /mcp`.
- `GET /healthz` with `status` and `version`.
- One typed HTTP client for Marvin, with rate limits and caching.
- Every tool result has `structuredContent` and one text block with a summary plus the full JSON.

### OAuth 2.1 and access control

- OAuth 2.1 authorization code flow with PKCE `S256`.
- Client ID Metadata Documents and Dynamic Client Registration for public clients.
- Login page with Marvin API token and optional full access token.
- `iss` parameter in authorization responses.
- Tokens are opaque and stored as hashes. Marvin tokens use AES-256-GCM encryption.
- Refresh token rotation and reuse detection.
- Revocation endpoint and a CLI to list and revoke connections.
- Login page security headers, CSRF checks, and failed-login rate limiting.
- Login fixes already done:
  - accept login form posts with `Origin: null` when the browser uses `no-referrer`;
  - accept full access tokens when `/doc` answers `not_found`;
  - allow redirect chains from the login form to other HTTPS callback hosts.

### Tools in the current build

- Connection: `test_connection`.
- Read views: `get_today`, `get_due`, `get_completed`, `get_children`.
- Reference data: `list_categories`, `list_labels`, `list_goals`, `list_time_blocks`.
- Tracking: `get_tracked_item`, `get_track_info`.
- Raw document: `get_doc` (full access token).
- Writes: `complete_task`, `braindump`.
- Item projection with `detail` (`brief` or `full`) and `depth`, with a 200-item cap.

### Delivery

- Unit tests for mapping, validation, limiter, cache, OAuth, crypto, CLI, and tool metadata.
- GitHub Actions CI build and test workflow.

## Next

### 1. Finish client compatibility

- Retest Muse connector login after the `form-action` redirect fix.
- If Muse still fails, diagnose the token exchange or MCP handshake with server logs and the browser error.
- Test other OAuth-capable MCP clients when users report problems.
- Decide how to handle clients that omit the RFC 8707 `resource` parameter. This needs a spec discussion first.

### 2. Complete the v1 write tools from the spec

These tools are in the spec but not in the current build:

- `create_task` and `create_project`, with the shared field mapping and `autoComplete` default off.
- `create_event` (experimental endpoint).
- `update_item` (full access token, whitelist only, type guard, `fieldUpdates` timestamps, no-op patch returns early).
- `track_time` with `START` and `STOP`, and a clear warning that `STOP` does not update task duration or times by itself.

Supporting work:

- Unit tests for every new tool and error path.
- Keep rate-limit and API-call cost behavior aligned with the spec.
- Update the README tool table and the spec when the tool set changes.

### 3. Finish metadata support

- Make all item metadata fields writable through `update_item`.
- Write labels by name, with `unknown_label` and `ambiguous_label` errors.
- Enforce exclusive label groups on writes and report swapped labels in `changedFields`.
- Write custom sections by name.
- Keep settings-based reads (custom sections, backburner and orbit state) optional when a connection has no full access token.

## Later

Items from spec section 2.2 and the open questions in section 12. Each needs a decision before work starts.

- Delete tool behind a disabled-by-default flag. Marvin has no server-side undo.
- Option to hide or enable experimental Marvin endpoints with a flag.
- Optional read-only connection scope.
- Notebooks, attachments, reminders, habits, goals editing, reward points, kudos, and event editing.
- Raw document create and settings writes.
- Multi-user accounts, password or email login, and an admin UI.
- Local stdio transport that skips OAuth and reads a Marvin key from the environment.
- Example Compose file in the repository, if it helps deployment.

## Not planned

- Delete enabled by default.
- Automatic retries for creates.
- A separate authorization service.
- Picking a label when two labels have the same name.
- Creating labels or custom sections from a tool call.
- Passing unknown Marvin fields through write tools.
