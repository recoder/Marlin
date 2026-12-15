# Amazing Marvin MCP Server — Specification

Status: Draft v0.2 — for review. No code is written until this is approved.

## 1. Purpose

Expose the Amazing Marvin task manager to AI assistants through an MCP server.

- Language: C# (.NET 10).
- Packaging: Docker image.
- MCP protocol revision: `2026-07-28`.
- SDK: official MCP C# SDK v2 (NuGet `ModelContextProtocol.AspNetCore`, current 2.4.x).
- Backend: Marvin HTTP API at `https://serv.amazingmarvin.com/api` (community-documented, partly experimental).

The server is a thin, safe wrapper around the Marvin API. It adds:

1. A curated set of tools with stable input and output shapes.
2. Client-side rate limiting, because Marvin limits API use hard.
3. Input validation and a small field whitelist for updates.
4. Local date handling, because the Marvin server runs in UTC.
5. A small OAuth 2.1 login flow, so MCP clients connect through a browser with a Marvin API key. The server then keeps each connection's encrypted key. See section 7.

## 2. Scope

### 2.1 In scope (v1)

| Area | Tools |
| --- | --- |
| Connection | `test_connection` |
| Read views | `get_today`, `get_due`, `get_completed`, `get_children` |
| Reference data | `list_categories`, `list_labels`, `list_goals`, `list_time_blocks` |
| Single item | `get_doc` (full access only) |
| Create | `create_task`, `create_project`, `create_event` |
| Change | `complete_task`, `update_item`, `track_time` |
| Tracking | `get_tracked_item`, `get_track_info` |

### 2.2 Out of scope (v1)

- Delete of any kind. Marvin has no undo server-side. A delete tool can be added later behind a disabled-by-default flag.
- Raw document create (`/doc/create`) and writes to settings or other non-task documents.
- Notebooks, attachments, reminders, habits, goals editing, reward points, kudos, events editing.
- Multi-user accounts, passwords, email login, or an admin UI. Access is one connection per Marvin API key (section 7).
- A separate authorization service. The MCP server is its own OAuth 2.1 authorization server; the Marvin API key is the login (section 7).

## 3. Architecture

One ASP.NET Core process that serves the MCP endpoint and its own OAuth 2.1 authorization server. It keeps OAuth state and encrypted Marvin credentials in one SQLite file. The MCP protocol itself stays stateless: no MCP sessions.

```
MCP client  --(Streamable HTTP + Bearer, /mcp)-->  Marvin MCP server  --(HTTPS, REST)-->  serv.amazingmarvin.com/api
Browser     --(login page, /oauth/...)-------->  Marvin MCP server  --(HTTPS, REST)-->  serv.amazingmarvin.com/api
                                                  Marvin MCP server  <->  SQLite (/data/marvin.db)
```

- Transport: Streamable HTTP, single endpoint `POST /mcp`. No stdio, no legacy SSE.
- Protocol state: none. The `2026-07-28` revision removed sessions and the initialize handshake; every request is self-contained. The SDK handles `server/discover`, protocol version checks, `resultType`, and cache fields (`ttlMs`, `cacheScope`).
- OAuth endpoints and the login page share the same process and the same public host (`MCP_PUBLIC_URL`). See section 7.
- Tool list: fixed at build time, returned in a stable order.
- Health: `GET /healthz` returns `200` with a small JSON body (`status`, `version`). No Marvin call, no auth.
- Shutdown: finish in-flight tool calls, then stop.

Outbound HTTP to Marvin:

- One typed `HttpClient` (`IHttpClientFactory`), base URL from config.
- Timeout from config, default 20 s.
- No automatic redirects. No cookies.
- Never log tokens, request headers, or response bodies at Information level. Task titles and notes are user data.

## 4. Configuration

Read from environment variables (ASP.NET Core configuration). Secrets come only from the runtime environment; they are never put in the image, the Dockerfile, or a committed file.

| Variable | Required | Default | Meaning |
| --- | --- | --- | --- |
| `MCP_PUBLIC_URL` | yes | — | Public base URL of this server, for example `https://marvin.example.com`. Used as OAuth issuer and resource identifier. Must use `https://` except for localhost tests |
| `MCP_ENCRYPTION_KEY` | yes | — | 32 random bytes in base64 (`openssl rand -base64 32`). Encrypts Marvin credentials in the database |
| `MCP_DATA_DIR` | no | `/data` | Directory that holds `marvin.db` |
| `MCP_ACCESS_TOKEN_TTL_MINUTES` | no | `60` | Access token lifetime |
| `MCP_REFRESH_TOKEN_TTL_DAYS` | no | `30` | Refresh token lifetime |
| `MARVIN_BASE_URL` | no | `https://serv.amazingmarvin.com/api` | API base URL |
| `MARVIN_TIMEZONE_OFFSET_MINUTES` | no | `0` | Local offset from UTC in minutes (for example `60` for UTC+1) |
| `MARVIN_MIN_REQUEST_INTERVAL_SECONDS` | no | `3` | Minimum gap between two Marvin requests |
| `MARVIN_DAILY_QUERY_LIMIT` | no | `1440` | Maximum Marvin requests per day |
| `MARVIN_HTTP_TIMEOUT_SECONDS` | no | `20` | Timeout per Marvin request |
| `MARVIN_CACHE_TTL_SECONDS` | no | `300` | Cache lifetime for reference data |
| `ASPNETCORE_URLS` | no | `http://+:8080` | Listen address inside the container |

Rules:

- Startup fails with a clear message if `MCP_PUBLIC_URL` is missing, is not an absolute URL, or does not use `https://` (localhost and 127.0.0.1 are allowed for local tests).
- Startup fails if `MCP_ENCRYPTION_KEY` is missing or is not 32 base64-encoded bytes.
- No Marvin token is read from the environment. Credentials come only from the login page and are stored per connection (section 7).
- All tools are always in `tools/list`. `get_doc` and `update_item` need a full access token on the connection; without it they return the tool error `full_access_required` (section 7.3).
- No tool input can change the base URL, the public URL, or the credentials.

## 5. Marvin API constraints and how the server handles them

Marvin's OpenAPI file lists these limits:

- Do not create more than 1 item per second.
- Do not send more than 1 request every 3 seconds.
- Do not exceed 1440 requests per day.

Handling:

1. **Single scheduler.** All Marvin calls pass one in-process limiter per connection, because Marvin's budget is per Marvin account. It enforces a minimum gap between requests (default 3 s, configurable) and a daily counter. The counter resets at local midnight and lives in memory only (a restart resets it; that is acceptable).
2. **Queue with timeout.** A tool call waits for its turn, up to `MARVIN_MIN_REQUEST_INTERVAL_SECONDS + MARVIN_HTTP_TIMEOUT_SECONDS`. If it cannot run, the tool returns a `rate_limited` error that says to retry later. The server never bursts.
3. **Caching.** `list_categories`, `list_labels`, `list_goals` results are cached for `MARVIN_CACHE_TTL_SECONDS` with single-flight (one request fills the cache for all waiting callers). This protects the daily budget. `get_today`, `get_due`, `get_completed`, `get_children`, `get_doc` are never cached.
4. **One logical tool call may need more than one API call.** `update_item` reads the item first, then writes. The spec states the cost of each tool (section 6.4).
5. **Local dates.** The Marvin server is UTC. Every date input defaults to "today" in the configured offset. Every request that takes a date sends it explicitly (`?date=`, `?by=`, or `X-Date`). `create_task`, `create_project`, and `complete_task` send `timeZoneOffset` from config unless the tool call overrides it.
6. **Experimental endpoints.** Marvin marks several endpoints as experimental. The server may use them (for example `markDone`, `children`, `todayTimeBlocks`), but each tool description says so, and errors are passed through, not hidden.
7. **Create returns no ID (today).** Marvin's docs say `/addTask` and `/addProject` will include `_id` and `_rev` "in the future". The server returns whatever Marvin returns. If Marvin does not return an ID, the tool result says `id: null` and the description tells the caller to find the item with `get_children` or `get_today`. No follow-up lookup is added in v1.

## 6. Tools

### 6.1 General conventions

- Names: `snake_case`, one verb or view per tool.
- Inputs: flat, small, all optional except the obvious key (`id`, `title`). Dates are `YYYY-MM-DD` strings. Durations are minutes (not milliseconds); the server converts.
- Annotations per MCP: read tools `readOnlyHint=true`; writes `readOnlyHint=false`, `destructiveHint=false` (no tool deletes data), `idempotentHint` true for `update_item` and `track_time`, false for creates and `complete_task`. `openWorldHint=false` (Marvin is the only external system).
- Output: every tool returns `structuredContent` with a stable JSON object, and one `text` block that holds a short summary line, a newline, and the same JSON as compact text. Clients that pass only the text block to the model (for example Claude) still get the full result. The JSON schema is generated from C# record types.
- Errors: tool failures are MCP tool results with `isError=true` and a short message. JSON-RPC protocol errors are reserved for malformed requests. Stack traces and secrets never appear in results.
- Item view (`ItemView`) used by list tools and writes. It has base fields and metadata fields.
- Base fields are always present:

```json
{
  "id": "string",
  "kind": "task | project",
  "title": "string",
  "done": false,
  "parentId": "string | null",
  "day": "YYYY-MM-DD | null",
  "note": "string",
  "recurring": false
}
```

- Metadata fields are the item fields in section 6.5.1. They follow the `detail` projection input (section 6.6):
  - `brief` (default): a metadata field with no value is left out.
  - `full`: every metadata field is present, with `null` when it has no value.
- List tools take `detail` and `depth` (section 6.6). With `depth` greater than `1`, included child items are in a `children` array on their parent item.
- Write tools return one item in `full` detail.

Field rules:

- `_id` is exposed as `id`. Sync internals (`_rev`, `fieldUpdates`, `updatedAt`, `masterRank`, `rank`, `createdAt`) are dropped from `ItemView`.
- `timeEstimate` (milliseconds in Marvin) is exposed as `timeEstimateMinutes` (number or null). Inputs take minutes and the server multiplies by 60000.
- Priority is normalized to `p1`, `p2`, `p3`, or null. Tasks use `isStarred` 3/2/1. Projects use `priority` high/mid/low; a project with `isStarred = -1` shows as null (`p3` projects are `priority: "low"`). This mapping is stated in tool descriptions.
- `day: "unassigned"` becomes `null`.
- Kind is `project` for documents in `Categories` with `type = "project"` or no type, and `category` is reported as `project` only inside `list_categories`, where `kind` is `"category"` or `"project"`.
- Unknown or extra Marvin fields are not passed through. Callers who need the raw document use `get_doc`.

### 6.2 Read tools

All read tools use the connection's Marvin API token (`X-API-Token`) unless noted.

| Tool | Marvin endpoint | Inputs | Returns | API calls |
| --- | --- | --- | --- | --- |
| `test_connection` | `POST /test` | none | `{ ok, limitedTokenValid, fullTokenConfigured }` | 1 |
| `get_today` | `GET /todayItems?date=` | `date?` | `{ date, items: ItemView[] }` | 1 |
| `get_due` | `GET /dueItems?by=` | `by?` (default today) | `{ by, items: ItemView[] }` | 1 |
| `get_completed` | `GET /doneItems?date=` | `date?` | `{ date, items: ItemView[] }` | 1 |
| `get_children` | `GET /children?parentId=` | `parentId` (`"unassigned"` for Inbox) | `{ parentId, items: ItemView[] }`, open items only | 1 |
| `list_categories` | `GET /categories` | none | `{ items: [{ id, title, parentId, kind, color, icon }] }` (cached) | 0–1 |
| `list_labels` | `GET /labels` | none | `{ items: [{ id, title, groupId, color, icon }] }` (cached) | 0–1 |
| `list_goals` | `GET /goals` | none | `{ items: [{ id, title, status, parentId, dueDate, importance, difficulty }] }` (cached) | 0–1 |
| `list_time_blocks` | `GET /todayTimeBlocks?date=` | `date?` | `{ date, items: [{ id, title, startTime, durationMinutes, isSection, note }] }` | 1 |
| `get_tracked_item` | `GET /trackedItem` | none | `{ item: { id, db, title } | null }` | 1 |
| `get_track_info` | `POST /tracks` | `taskIds[]` (max 100) or `date` | `{ tracks: [{ taskId, times[] }] }` | 1 |
| `get_doc` | `GET /doc?id=` | `id` | `{ doc }` raw document, or `{ error: "not_found" }` | 1 |

Notes:

- `get_doc` needs a full access token on the connection. Without it, the tool returns `full_access_required`. Marvin returns HTTP 200 with `{ "error": "not_found" }` for missing documents; the server maps that to a clear "not found" tool error. `get_doc` returns the raw document on purpose, because it also serves profile/settings lookups such as label groups. The tool description warns that settings documents are returned as-is.
- `list_time_blocks` returns compact time block objects. Times are `HH:mm`, duration is in minutes (Marvin already uses minutes there).
- `get_today`, `get_due`, `get_completed`, and `get_children` take the optional `detail` and `depth` projection inputs (section 6.6).
- `get_tracked_item` returns `{ item: null }` when no task is tracked.
- Read tools do not take an offset input. One offset comes from config; the caller can pass explicit dates instead. This keeps schemas small.

### 6.3 Write tools

All write tools use the connection's Marvin API token except `update_item` (full access token).

#### `create_task` — `POST /addTask`

Inputs: `title` (required), `note?`, `day?` (YYYY-MM-DD; omit for unscheduled), `dueDate?`, `parentId?`, `labelIds?[]`, `timeEstimateMinutes?`, `priority?` (`p1|p2|p3`), `plannedWeek?`, `plannedMonth?`, `dailySection?` (`Morning|Afternoon|Evening`), `bonusSection?` (`Essential|Bonus`), `isReward?`, `autoComplete?` (default `false`).

Behaviour:

- Sends `X-Auto-Complete: false` by default, so title text is treated literally and is not parsed for `+today`, `#Project`, `@label`, and similar shortcuts. `autoComplete: true` enables Marvin's title parsing and is documented as such.
- `priority` maps to `isStarred`: `p1` → 3, `p2` → 2, `p3` → 1. `null` omits the field.
- `timeZoneOffset` is sent from config.
- An omitted field is left out of the request body, so Marvin leaves the task unscheduled.

Returns: `{ created: <raw Marvin response>, id: <string | null> }`.

#### `create_project` — `POST /addProject`

Same shape as `create_task`, with these differences:

- `priority` maps to `priority`: `p1` → `high`, `p2` → `mid`, `p3` → `low`.
- Extra inputs: `color?` (hex), `icon?`, `isFrogged?`.
- `autoComplete` default `false`.

Returns: `{ created: <raw Marvin response>, id: <string | null> }`.

#### `create_event` — `POST /addEvent` (experimental)

Inputs: `title` (required), `start` (required, ISO 8601 with offset or `Z`), `lengthMinutes` (required), `note?`.

- The server converts `lengthMinutes` to `length` in milliseconds and normalizes `start` to UTC ISO 8601.
- The tool description states that calendar sync happens in the Marvin client, so the event syncs only when Marvin is open on a device.

Returns: `{ created: <raw Marvin response> }`.

#### `complete_task` — `POST /markDone` (experimental)

Inputs: `id` (required), `timeZoneOffsetMinutes?` (default from config).

- Tasks only. Marvin rejects projects with HTTP 400; the server maps that to a clear error that says to use `update_item` with `done: true`.
- Not idempotent in terms of side effects: a second call on a done task is passed to Marvin and its answer is returned. Retries are not automatic (see section 8).
- Returns: `{ ok: true, id }`. Marvin returns little; the tool result does not confirm field values.

#### `update_item` — `POST /doc/update` (experimental, full access)

Inputs: `id` (required) plus any of the whitelisted fields: `title`, `note`, `day`, `dueDate`, `startDate`, `endDate`, `plannedWeek`, `plannedMonth`, `parentId`, `labelIds`, `timeEstimateMinutes`, `priority`, `done`, `backburner`, `dailySection`, `bonusSection`, `isFrogged`.

Behaviour:

1. `GET /doc?id=` to read the current document. Reject if it does not exist.
2. Type guard: accept only documents with `db` in `{ "Tasks", "Categories" }`. Refuse everything else (`ProfileItems`, settings, reminders, and so on).
3. Only at least one whitelisted field may be sent. Reject unknown fields instead of ignoring them.
4. Build `setters` from the whitelist. For each changed field, also set `fieldUpdates.<key>` to the current epoch milliseconds, and set `updatedAt`. This matches Marvin's own conflict handling.
5. Convert units: `timeEstimateMinutes` → `timeEstimate` in ms; `priority` → the right field for the item kind (`isStarred` for tasks, `priority` for projects).
6. `done: true` is accepted but the description directs the model to `complete_task` for tasks, because `complete_task` also stops tracking, repeats the task, and gives reward points.
7. Returns the updated document as `ItemView`, plus `changedFields: string[]`.

Cost: 2 API calls (read, write). A no-op patch (no field differs from the current doc) returns success without the write call.

#### `track_time` — `POST /track`

Inputs: `taskId` (required), `action` (`START` or `STOP`, required).

- Returns `{ startId, stopId, startTimes, stopTimes, issues }` from Marvin.
- Tool description warns, as Marvin's docs do, that on `STOP` the caller must update the task's `duration` and `times` in Marvin (for example with `update_item`) or the Marvin UI will miss data; not automatic in v1.
- Idempotent: `START` while tracking or `STOP` while not tracking is passed to Marvin and its answer returned.

### 6.4 API call cost summary

| Cost | Tools |
| --- | --- |
| 0 or 1 (cached) | `list_categories`, `list_labels`, `list_goals` |
| 1 | all other read tools, all create tools, `complete_task`, `track_time` |
| 2 | `update_item` (2 when a field changes, 1 or 0 otherwise) |

With the default 3-second gap and 1440 requests per day, a long agent session can use the budget in under 2 hours of steady calls. The server reports the remaining daily budget in the `rate_limited` error text.

### 6.5 Item metadata

Metadata is the group of item fields that help to narrow down the list of next tasks: labels, importance, urgency, weight, dread, energy, task size, sections, backburner, orbit, and the related planning fields.

The server uses two kinds of data:

1. **Item values.** Stored on each task or project document. Tools read and write these values.
2. **Account settings.** Stored in Marvin settings documents. They define labels, label groups, exclusive label groups, custom sections, and the settings for backburner and orbit. In v1 the server only reads settings. No tool writes settings.

Settings live in documents that need a full access token (section 7.3). The tools that need settings names still work on a connection with only the API token. They show the item values they can read, and state which names are not available (section 6.5.3).

#### 6.5.1 Metadata fields

| Metadata | Marvin fields | Read | Write |
| --- | --- | --- | --- |
| Labels | `labelIds` | Label names on the item | Yes, by name |
| Label groups | `groupId` on each label, `isExclusive` on each group (settings) | Group name, and if the group is exclusive | No. Groups are read-only |
| Importance | Tasks: `isStarred` (3 = P1, 2 = P2, 1 = P3, -1 = low). Projects: `priority` (`high`, `mid`, `low`) | `priority`: `p1`, `p2`, `p3`, or `null` | Yes |
| Urgency | `isUrgent` (levels 1–4) | Level name, or `null` | Yes |
| Mental weight | `mentalWeight` (levels 1–4; 2 = weighing, 4 = crushing) | Level name, or `null` | Yes |
| Dread | `isFrogged` (levels 1–4) | Level name, or `null` | Yes |
| Energy | `energyAmount` (1 = low, 2 = high), `focusLevel` (1 = low, 2 = high), `isPhysical` (bool) | `energy`, `focus`: `low`, `high`, or `null`; `physical`: `true` or `false` | Yes |
| Task size | `taskSize` (levels 1–5, XS–XL) | Size name, or `null` | Yes |
| Day section | `dailySection` | `Morning`, `Afternoon`, `Evening`, or `null` | Yes |
| Bonus section | `bonusSection` | `Essential`, `Bonus`, or `null` | Yes |
| Custom section | `customSection` (section ID) | Section name from the settings (`profile.strategySettings.customStructure`) | Yes, by name |
| Planning fields | `plannedWeek`, `plannedMonth`, `reviewDate`, `startDate`, `endDate`, `dueDate` | Dates, or `null` | Yes (section 6.3) |
| Estimate | `timeEstimate` (ms) | `timeEstimateMinutes`, or `null` | Yes |
| Backburner | `backburner` (bool); also set by labels, a parent, or `startDate` (settings) | Explicit flag and effective state (section 6.5.2) | Yes, the flag only |
| Orbit | `orbit` (bool); also set by labels or auto-orbit rules (settings); `noAutoOrbit`, `firstOrbitDate` are stored helpers | Explicit flag and effective state (section 6.5.2) | Yes, the flag only |
| Snooze | `itemSnoozeTime` (epoch ms), `permaSnoozeTime` (`HH:mm`) | Date-time, time of day, or `null` | Yes |

All item fields in the table are writable through `update_item`. The fields that Marvin does not accept at creation (for example `endDate`, `startDate`, `orbit`, and `customSection`) are set after creation (section 6.3).

#### 6.5.2 Rules for reads and writes

- **Read output uses names, not stored numbers.** Level 1–4 values and two-value fields are shown as the names Marvin shows in the app. The server keeps the mapping in one place.
- **`brief` detail shows only set metadata.** A metadata field with no value is left out of a `brief` item. A `full` item shows every metadata field, with `null` for unset fields (section 6.6).
- **Write input uses names.** The server checks every name and maps it to the stored value. An unknown name is a tool error (`invalid_value`). The server never skips a bad value.
- **Labels are written by name.** An unknown label name is a tool error (`unknown_label`). The server never creates a label. If two labels have the same name, the result is `ambiguous_label`; the server never picks one.
- **The server enforces exclusive label groups.** If a write adds a label from an exclusive group, the server removes the other labels of that group in the same write. A label added by the server swap is reported in `changedFields`.
- **Custom sections are written by name.** The server resolves the name to the section ID with the settings. An unknown name is an error. The server never creates a section.
- **Backburner and orbit show two values.** The tool result shows the explicit flag on the item and the effective state. The effective state includes the other sources: labels, parent, and `startDate` for backburner; labels and auto-orbit rules for orbit. The effective state also says which source applies.
- **Writes change the explicit flag only.** The server does not write a backburner or orbit label, move a parent, or change a label to change the effective state.
- **Settings reads are cached.** The server reads settings at most once for `MARVIN_CACHE_TTL_SECONDS`, like other reference data (section 5).

#### 6.5.3 Metadata on a connection without full access

A connection with only the API token can read labels (`GET /labels`). Writes need `update_item`, which needs a full access token (section 7.3). These values need settings, so they are available only with a full access token:

- label group names and the exclusive flag;
- custom section names (`customSection` is shown as its ID instead);
- the effective backburner and orbit state from settings, labels, and auto-orbit rules.

Without a full access token, the tool result shows the values it can read and adds a short note that the settings-based names and states are not available. It does not fail the call.

### 6.6 Item projection

The item list tools in section 6.2 (`get_today`, `get_due`, `get_completed`, `get_children`) accept two optional projection inputs:

| Input | Values | Default | Meaning |
| --- | --- | --- | --- |
| `detail` | `"brief"` or `"full"` | `"brief"` | How much metadata each item shows |
| `depth` | `1`, an integer greater than `1`, or `"all"` | `1` | How many levels of child items the result includes |

Rules:

- **Projection is not filtering.** Filters (`date`, `by`, `parentId`, and later metadata filters) decide which items are in the result. Projection decides how much detail each item shows. A filter never removes fields. A projection never removes items.
- **`brief` detail.** Each item shows the base fields and only the metadata fields that have a value. An unset metadata field is left out of the JSON object. This is the default.
- **`full` detail.** Each item shows the base fields and every metadata field from section 6.5.1. An unset metadata field is present with the value `null`.
- **`depth: 1`.** The result includes only the first level of items. No `children` arrays are present. This is the default.
- **`depth: N`.** The result includes child items up to N levels below the first level. With `depth: 2`, each first-level item includes its direct children in a `children` array. Items at the deepest included level have no `children` array.
- **`depth: "all"`.** The result includes every descendant item in `children` arrays.
- **Tree cap.** A tool result holds at most 200 items, including nested items. If the requested depth or the item set would put more than 200 items in the result, the server includes the first 200 items in the tool's stable order and cuts the rest. The result then has `truncated: true` and a short note that says to use a smaller `depth` or a narrower list. Without a cut, `truncated` is `false`.
- **Invalid values.** `detail` must be `"brief"` or `"full"`. `depth` must be `1`, an integer greater than `1`, or `"all"`. Any other value is a tool error.

The defaults (`detail: "brief"`, `depth: 1`) keep a plain tool call small. Callers ask for `full` detail or more depth only when they need it.

## 7. Access model: OAuth 2.1 with Marvin key login

The server is published on a subdomain behind a TLS reverse proxy, for example `https://marvin.example.com`. It is both the MCP resource server and its own OAuth 2.1 authorization server. There is no account and no password. The login is a small HTML page where the user enters Marvin API credentials. The MCP spec leaves the authorization server design to the implementation, so this is a valid OAuth 2.1 authorization-code flow with PKCE.

This replaces a static bearer token. A client that supports only the standard OAuth discovery flow cannot use a pasted static token. With this model, any compliant client connects through the browser. Access tokens are short-lived, each connection can be revoked alone, and no long-lived secret is copied into the agent configuration. The Marvin API key stays the root credential.

The flow below follows the authorization chapter of MCP `2026-07-28`: Protected Resource Metadata, authorization server metadata discovery, client registration, the `resource` parameter, PKCE, audience-bound tokens, and the `WWW-Authenticate` challenge. Only the login method is specific to this server: a Marvin key instead of a user account.

### 7.1 Flow

1. Client calls `POST /mcp` without a valid access token. Server answers `401` with:

```
WWW-Authenticate: Bearer resource_metadata="https://marvin.example.com/.well-known/oauth-protected-resource/mcp", scope="marvin"
```

2. Client reads the Protected Resource Metadata (RFC 9728). `resource` is the canonical MCP URI (`https://marvin.example.com/mcp`). `authorization_servers` lists `https://marvin.example.com`. `scopes_supported` is `["marvin"]`.
3. Client reads the authorization server metadata at `/.well-known/oauth-authorization-server` (RFC 8414). It lists the endpoint URLs and these values: `response_types_supported: ["code"]`, `grant_types_supported: ["authorization_code", "refresh_token"]`, `code_challenge_methods_supported: ["S256"]`, `token_endpoint_auth_methods_supported: ["none"]`, `revocation_endpoint`, `client_id_metadata_document_supported: true`. `issuer` is exactly `MCP_PUBLIC_URL`, with no trailing slash.
4. Client registers as a public client (section 7.2).
5. Client opens `GET /oauth/authorize` in the browser with `response_type=code`, `client_id`, `redirect_uri`, `state`, `code_challenge`, `code_challenge_method=S256`, `resource`, and `scope`.
6. Server validates the request: known client, exact redirect URI match, supported scope, and `resource` equal to the canonical MCP URI. Browser gets the login page.
7. Login page. It shows the client name and the redirect host. Fields:
   - Marvin API token (required)
   - Full access token (optional)
   - Connection label (optional; shown by the CLI)
   Server checks the tokens with Marvin. On failure, it shows the page again with a short error and empty fields. On success, it creates a connection (grant) and stores the tokens encrypted.
8. Server creates a single-use authorization code (60 s) and redirects to `redirect_uri` with `code`, `state`, and `iss`.
9. Client calls `POST /oauth/token` with `grant_type=authorization_code`, `code`, `redirect_uri`, `client_id`, `code_verifier`, and `resource`. Server checks every binding and the PKCE verifier. Response:

```json
{
  "access_token": "...",
  "token_type": "Bearer",
  "expires_in": 3600,
  "refresh_token": "...",
  "scope": "marvin"
}
```

10. Client sends `Authorization: Bearer <access_token>` on each `POST /mcp`. A missing, expired, revoked, or wrong-resource token gets `401` with the `WWW-Authenticate` header from step 1. If a token was sent, the challenge also has `error="invalid_token"`.
11. Refresh: `grant_type=refresh_token` with `refresh_token`, `client_id`, and `resource`. The refresh token rotates on each use. If an old refresh token is presented again, the whole connection is revoked.
12. `POST /oauth/revoke` revokes one access token. Revoking a refresh token revokes the connection and all its tokens.

All tokens are opaque random strings (32 bytes, base64url), not JWT.

### 7.2 Endpoints and client registration

| Method | Path | Auth | Purpose |
| --- | --- | --- | --- |
| `GET` | `/.well-known/oauth-protected-resource/mcp` and `/.well-known/oauth-protected-resource` | open | RFC 9728 metadata; both paths return the same document |
| `GET` | `/.well-known/oauth-authorization-server` | open | RFC 8414 metadata |
| `POST` | `/oauth/register` | open | Dynamic Client Registration (RFC 7591); public clients only, no client secret |
| `GET` | `/oauth/authorize` | browser | Login page |
| `POST` | `/oauth/authorize` | browser | Check the key form, redirect with the code |
| `POST` | `/oauth/token` | client | Code exchange and refresh |
| `POST` | `/oauth/revoke` | client | Revoke a token |
| `POST` | `/mcp` | Bearer access token | MCP endpoint |
| `GET` | `/healthz` | open | Health check |

Client registration uses two paths:

- **Client ID Metadata Documents** (preferred in `2026-07-28`). The `client_id` is an HTTPS URL. The server fetches that document, requires `client_id` in the document to match the URL exactly, requires `client_name` and `redirect_uris`, caches the document per HTTP cache headers, and validates `redirect_uri` against it.
- **Dynamic Client Registration** (`POST /oauth/register`). Deprecated in `2026-07-28` but kept for at least 12 months for older clients. Input: `redirect_uris`, `client_name`, `application_type`. Output: a generated `client_id`. No client secret.

Both paths create the same `clients` record, so the rest of the flow is the same. Registrations do not expire. There is no self-service deletion of a client; it goes away with the database.

### 7.3 Marvin credentials per connection

- Each connection (grant) holds one Marvin API token and one optional full access token. Credentials never come from environment variables.
- Limited tools send the API token as `X-API-Token`. Full-access tools (`get_doc`, `update_item`) send the full access token as `X-Full-Access-Token`.
- All tools are always in `tools/list`, because the list is fixed at build time. A full-access tool called on a connection without a full access token returns the tool error `full_access_required` with a message to log in again and add the full access token.
- No tool result, error text, or log line contains a Marvin token or an OAuth token.
- A `401` or `403` from Marvin becomes `marvin_auth_failed` (section 8). It does not revoke the OAuth tokens automatically. The user must reconnect with a new Marvin key.
- Rate limiting (section 5) is per connection, because Marvin's budget is per Marvin account.

### 7.4 Storage and lifetimes

One SQLite file at `${MCP_DATA_DIR}/marvin.db`, on a Docker volume. One process owns it (WAL mode).

| Table | Content |
| --- | --- |
| `clients` | `client_id`, `client_name`, `redirect_uris` (JSON), `source` (`metadata_document` or `dynamic`), `created_at` |
| `grants` | `id`, `label`, `api_token_encrypted`, `full_token_encrypted`, `created_at`, `revoked_at` |
| `auth_codes` | SHA-256 hash of the code, `client_id`, `redirect_uri`, `code_challenge`, `resource`, `grant_id`, `expires_at`, `used_at` |
| `access_tokens` | SHA-256 hash of the token, `grant_id`, `client_id`, `expires_at`, `revoked_at` |
| `refresh_tokens` | SHA-256 hash of the token, `grant_id`, `client_id`, `expires_at`, `rotated_at`, `revoked_at` |

Rules:

- Raw codes and tokens are never stored, only their SHA-256 hashes.
- Marvin tokens are encrypted with AES-256-GCM using `MCP_ENCRYPTION_KEY`. A copy of the database file gives no usable Marvin credentials without that key.
- A new `MCP_ENCRYPTION_KEY` makes all existing connections unreadable; every client must log in again. Revoking keys in Marvin is still the final way to cut off access.
- If the database is lost, connections and client registrations are lost. Clients register and log in again. Marvin keys are not lost, because they stay in Marvin.
- Revoking a connection (section 7.6) marks the grant and its tokens revoked and deletes its unused auth codes. Because every `/mcp` request looks up the access token in the database, revocation is immediate.

| Object | Lifetime | Notes |
| --- | --- | --- |
| Authorization code | 60 s | Single use |
| Access token | 60 min (`MCP_ACCESS_TOKEN_TTL_MINUTES`) | Bound to the connection and the client |
| Refresh token | 30 days (`MCP_REFRESH_TOKEN_TTL_DAYS`) | Rotates on each refresh; reuse revokes the connection |
| Client registration | no expiry | Removed only with the database |

### 7.5 Security rules

- TLS only. `MCP_PUBLIC_URL` must use `https://` (localhost allowed for tests). The reverse proxy terminates TLS and forwards to the container.
- Exact string match for `redirect_uri` against the registered value. No wildcards, no prefix match.
- PKCE with `S256` is mandatory for every client. Reject requests with no challenge or with `plain`.
- Authorization code: single use, 60 s, bound to client, redirect URI, PKCE challenge, resource, and connection. Any mismatch returns `invalid_grant`. A reused code fails and revokes the tokens already issued from it.
- Audience: every access token is bound to `resource` = the canonical MCP URI. A token request with another `resource` fails. A token is accepted only at `/mcp`.
- Authorization responses carry `iss` (RFC 9207).
- OAuth error responses use standard codes (`invalid_request`, `invalid_client`, `invalid_grant`, `invalid_scope`, `unsupported_grant_type`) and include no secrets.
- Login page:
  - Shows the client name and the redirect host. The client name is not trusted; the redirect host is the stronger signal for the user.
  - The form has a CSRF token and checks `Origin` (or `Referer`) on submit.
  - No external resources (CSP `default-src 'none'` with a hash or nonce for one small inline style), `frame-ancestors 'none'`, `X-Content-Type-Options: nosniff`, `Referrer-Policy: no-referrer`.
  - All displayed values are HTML-escaped. Keys are never logged or echoed back; OAuth request bodies are not logged at any level.
  - Failed key checks are rate-limited per IP and globally (for example 5 per minute per IP, 30 per minute total), because each check costs one Marvin request from the account budget.
  - Tokens are checked with Marvin before the connection is created: the API token must be valid, and a full access token (when given) must also be accepted by Marvin.
- The Marvin key is the credential. Anyone with a valid Marvin key can connect; there is no separate admin approval or allowlist.
- `/mcp`: validate the `Origin` header as the Streamable HTTP spec requires. No `Origin` is normal for non-browser clients and passes the bearer check. An `Origin` that is not the server's own origin gets `403`.
- Single scope `marvin` in v1. Every access token has it and it allows all tools the connection's tokens allow. A "read-only connection" option is not in v1.
- `/healthz`, the metadata documents, and client registration are open. They contain no secrets.

### 7.6 CLI

The same image and binary include a small CLI. It opens the SQLite file directly, does not start the web server, and needs no network access. It does not decrypt Marvin keys, so it does not need `MCP_ENCRYPTION_KEY`; it needs `MCP_DATA_DIR`.

```
marvin-mcp connections list
marvin-mcp connections revoke <id>
```

- `connections list`: prints a table of connections: `id`, `label`, `client`, `full token` (`yes`/`no`), `created`, `status` (`active` or `revoked`).
- `connections revoke <id>`: revokes the connection and all its tokens at once. Prints one confirmation line. Exits non-zero for an unknown or already revoked id.
- No command creates tokens or changes Marvin keys. To change a key, revoke the connection and log in again.
- In Docker (entry point is `dotnet MarvinMcp.dll`):

```
docker exec marvin-mcp dotnet MarvinMcp.dll connections list
docker exec marvin-mcp dotnet MarvinMcp.dll connections revoke <id>
```

## 8. Errors and retries

| Upstream condition | Tool result | Retry |
| --- | --- | --- |
| Network error or timeout, GET | `upstream_unreachable` with the endpoint name | none |
| Network error or timeout, `addTask` / `addProject` / `addEvent` | `upstream_unreachable`; state that the write may or may not have happened and must be checked before retry | never automatic |
| HTTP 5xx, GET, `doc/update`, `track` | `upstream_error` | one retry after a short delay, only for GET and `doc/update` |
| HTTP 401 / 403 from Marvin | `marvin_auth_failed` (says which token kind: API or full) | none |
| Connection has no full access token | `full_access_required` with a hint to log in again and add the full access token | none |
| HTTP 400 from Marvin | `invalid_request` with Marvin's message (truncated, token-scrubbed) | none |
| HTTP 404, or `{ error: "not_found" }` | `not_found` | none |
| Rate limiter denies or queue timeout | `rate_limited` with `retryAfterSeconds` and `dailyRemaining` | caller decides |

- Retries are disabled for `markDone`, `addTask`, `addProject`, and `addEvent`. `doc/update` is all-or-nothing per Marvin's docs and can be retried on 5xx.
- `update_item` read-then-write is not atomic. If another client changes the item between the read and the write, the server's `fieldUpdates` timestamps still apply, but a concurrent change to the same field can be overwritten. This is accepted for v1 and noted in the tool description.

## 9. Docker deployment

- Multi-stage `Dockerfile`: `mcr.microsoft.com/dotnet/sdk:10.0` build stage, `mcr.microsoft.com/dotnet/aspnet:10.0` runtime stage. Publish in Release, framework-dependent. `dotnet publish -c Release -o /app/publish`.
- Runtime image: non-root user (`app`), working directory `/app`, `EXPOSE 8080`, `ENV ASPNETCORE_URLS=http://+:8080`, entry point `dotnet MarvinMcp.dll`. Extra arguments go to the CLI (section 7.6).
- Data: a named volume or bind mount at `/data`. It holds `marvin.db`. The root filesystem can stay read-only when `/data` is writable. This is the only place the process writes.
- Health: `HEALTHCHECK` calls `GET /healthz`.
- Secrets: only `MCP_ENCRYPTION_KEY`, passed with `docker run -e` or an env file outside the repository. No Marvin key is in the environment. `docker-compose.yml` (if added) reads values from the host environment and contains no literal values.
- Network: publish `127.0.0.1:8080:8080`. A reverse proxy on the same host terminates TLS for the subdomain and forwards to `http://127.0.0.1:8080`. The proxy must:
  - keep the `Host` header and the request paths unchanged;
  - pass `Authorization`, `Accept`, `Origin`, and all MCP headers unchanged;
  - not buffer responses, or at least disable buffering for `/mcp` (the server also sends `X-Accel-Buffering: no`).
- TLS certificates belong to the reverse proxy, not to the image.
- `MCP_PUBLIC_URL` must equal the public URL exactly, for example `https://marvin.example.com` with no trailing slash.
- Image must not contain the source, a `.env`, or test data.

Example run command (documented in `README` later, not in the image):

```
docker run -d --name marvin-mcp \
  -p 127.0.0.1:8080:8080 \
  -v marvin-data:/data \
  -e MCP_PUBLIC_URL=https://marvin.example.com \
  -e MCP_ENCRYPTION_KEY='<output of: openssl rand -base64 32>' \
  -e MARVIN_TIMEZONE_OFFSET_MINUTES=60 \
  marvin-mcp:latest
```

- Make the encryption key once and keep it safe (for example in a password manager). If it is lost, every connection must log in again.
- Manage connections:

```
docker exec marvin-mcp dotnet MarvinMcp.dll connections list
docker exec marvin-mcp dotnet MarvinMcp.dll connections revoke <id>
```

Clients then connect to `https://marvin.example.com/mcp`. On first use, the client opens the browser at the login page.

## 10. Repository layout (planned)

```
docs/spec.md                          this file
src/MarvinMcp/MarvinMcp.csproj        server project
src/MarvinMcp/Program.cs              host, configuration, transport, CLI switch
src/MarvinMcp/Auth/                   OAuth metadata, endpoints, login page, token store, encryption
src/MarvinMcp/Cli/                    connections list and revoke
src/MarvinMcp/Tools/                  one class per tool group
src/MarvinMcp/Marvin/                 typed client, DTOs, limiter, cache
src/MarvinMcp/Models/                 ItemView and tool input/output records
tests/MarvinMcp.Tests/                unit tests for mapping, limiter, validation, auth
Dockerfile
.dockerignore
README.md                             setup, reverse proxy, client connection
```

Project names are a suggestion and can change.

## 11. Verification plan

- Unit tests (no network): token mapping, priority mapping, unit conversion, date defaulting, `update_item` whitelist and type guard, error mapping, limiter spacing and daily counter, cache single-flight; auth: metadata documents, client registration validation, exact redirect URI match, PKCE `S256` check, code expiry, single use and reuse, token hashing, refresh rotation and reuse detection, credential encryption round-trip, CLI revoke.
- One manual end-to-end check with a real Marvin account and a real MCP client that supports OAuth: connect to `https://<subdomain>/mcp`, enter the Marvin API token on the login page, approve, run `test_connection`, `create_task` with a `parentId` and `priority`, `get_children`, `update_item`, `complete_task`, then confirm in the Marvin app. With a short access token lifetime, check the refresh. Then list connections, revoke one, and check that the next call gets `401` and a new login is required.
- Container check: build image, run with env vars and a volume, call `/healthz`, both metadata documents, `/mcp` without a token (expect `401` with `resource_metadata`), a failed login on the page, a container restart (the connection still works), and `/mcp` with and without a bearer token.
- Not planned for v1: tests against the live Marvin API in CI, load tests, browser automation tests.

## 12. Open questions (to confirm before coding)

1. **Transport.** Streamable HTTP only (follows from section 7), or also a local stdio mode that skips OAuth and reads a Marvin key from the environment? Some desktop clients accept only stdio.
2. **`update_item` and `get_doc`.** Include them behind the optional full-access token (recommended), or start with the limited token only and no edit tool?
3. **Delete.** No delete tool in v1 (recommended), or an explicit delete tool that answers false to `destructiveHint`? No delete tool is the safe default.
4. **Tool scope.** Is the v1 list in section 2.1 right, or should any of notebooks, attachments, reminders, habits, or reward points move into v1?
5. **Item view.** Normalized `ItemView` (recommended) or pass Marvin's raw task/project objects through?
6. **Stability policy.** Should tools marked experimental in Marvin stay enabled by default, or be hidden unless a flag is set?
