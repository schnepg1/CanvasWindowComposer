# Guidian connection + "Focused task" widget

Triage `[TRIAGE: MULTI-AGENT]`: spans `Modules/`, `Source/Ai`, `Source/Application`,
`Source/Overlays` and `Tests`; adds floating WPF windows and async network state.

## Confirmed contract

- Dev issuer (config default, not production):
  `https://f00a27a6-8faf-404c-94ae-f73d6848afb1-00-1yxweanxn0wrc.spock.replit.dev`.
- `GET /.well-known/oauth-authorization-server` returns authorize/token/revoke/register on that
  host, `code` only, `authorization_code` only, scopes `roadmap:read roadmap:write`, `S256`,
  `token_endpoint_auth_methods_supported:["none"]`.
- `/.well-known/oauth-protected-resource` (and its `/mcp` variant) return
  `resource=<issuer>/mcp`, `authorization_servers:[<issuer>]`, bearer header.
- `POST /oauth/register {client_name, redirect_uris}` → `client_id`, never a secret. Guidian rejects
  a loopback redirect without a port (`Invalid loopback redirect URI`), so the redirect URI always
  carries the listener's port (`http://127.0.0.1:<port>/oauth/callback`) and is registered after the
  bind, once per sign-in: a registration names one redirect URI, so an old client id cannot be reused.
- `/oauth/authorize` requires PKCE `S256` and a `state` of at least 16 characters, then redirects to
  `/sign-in`; an unregistered client or redirect URI is a 400 page, not a callback error.
- Codes expire after five minutes and are single use. Tokens are bearer, 30 days, and there is no
  refresh grant, so expiry means a new authorization. `POST /oauth/revoke` takes only `token`.
- MCP is Streamable HTTP at `/mcp`, bearer auth, negotiated `protocolVersion`, `Mcp-Session-Id`
  reuse and `DELETE /mcp` to end a session. 401 means the token is gone.
- Tools: `get_my_account` → `{userId, email, subscriptionTier, subscriptionStatus}`;
  `list_roadmaps{userId}`; `get_roadmap_with_milestones{userId, roadmapId, limit?, offset?,
  startAfterId?, currentMilestoneId?}`. Payloads may be wrapped in `content[].text`.
- Focus is server-designated: the milestone with `aiFocus === true`, shown as its highest
  `position` incomplete subtask, otherwise the milestone, otherwise an empty card.
- `/api/ai-focus` is Clerk-only and is never called with the OAuth token.

## Modules

- `Modules/Ai/Guidian/` (`CanvasDesktop.Ai.Guidian`, no new project):
  `GuidianOptions`, `GuidianState` (`GuidianCredential`, `IGuidianCredentialStore`),
  `GuidianDiscovery`, `GuidianRegistration`, `GuidianPkce`, `GuidianAuth`,
  `GuidianProjections`, `GuidianMcpSession` (+ `IGuidianMcp`), `GuidianFocusService`,
  `GuidianSession`.
- `Modules/Ai/LoopbackOAuthBrowser` gained a callback-path argument and an async
  authorization-URL factory, so registration runs after the bind and before the browser opens.
- `Source/Ai/Guidian/`: `WindowsGuidianCredentialStore` (DPAPI, atomic, zeroing),
  `GuidianServices` (one session per configured issuer), `GuidianConnectionPanel`.
- `Source/Overlays/Guidian/`: `FocusedTaskState`, `FocusedTaskPanel`, `FocusedTaskWindow`.
- `Source/Overlays/Overview/OverviewManager.Guidian.cs`: widget lifecycle, 5-minute visible-only
  refresh, dispatcher marshalling, `DockAndToolbars` layer. The card exists only while Guidian has
  a state to report: disconnected hides it, so a canvas without a Guidian account is unchanged.

## Flows

Connect: discovery → stored credential (same issuer, unexpired) → otherwise bind → register if no
cached client id → system browser → callback → state check → token exchange → DPAPI → MCP
`initialize` → `notifications/initialized` → `tools/list` → `get_my_account` → focus → `Ready`.

Refresh: on mode entry, manual refresh, reconnect and a five-minute timer while visible. Requests
are single-flight; failures keep the last focus as stale and never present it as live.

Disconnect: revoke (best effort) → end the MCP session → clear the credential → hide the card.

## Verification

`Tests/Ai/Module/GuidianTests.cs` covers issuer normalization, the RFC 7636 vector, discovery
validation, registration payloads and the secret rejection, MCP initialize/version/session header,
SSE bodies with `content[].text` unwrapping, 401 → expired, the focus rule (subtask, milestone,
empty), and that a session without a stored credential stays disconnected without any request.
