# Inbox Redesign: Linked Accounts ("Header + Detail")

**Status:** Design proposal — awaiting decisions on the options below before any code is written.

## Goal

Replace the current Windows-notification-only Inbox dead end ("Live notifications require the Microsoft Store app") with a **header + detail** Inbox where users link their own accounts via official OAuth APIs.

- **Header:** a single row of account icons across the top of the Inbox page, plus a `+` button to link another account.
- **Detail:** clicking an account icon selects it (using Isla's existing selection styling) and shows that account's messages newest-first below the divider.
- **Connect / Reconnect:** an unlinked or expired account shows a clear **Connect** / **Reconnect** button in the detail area instead of a dead end.
- **Row actions:** clicking a message opens it in its web app / default browser; each row keeps the existing **dismiss `×`** button and footer **Clear** action. Because OAuth uses **read-only** scopes, dismissing or clearing hides items inside Isla without deleting or modifying mail on the server.

---

## Layout Sketch (Existing Inbox Sizes & Styles Only)

The expanded island card is `400 × 200` DIPs (`IslandLayout.cs`), with `Margin="20,14,20,16"` and a `32` DIP header (`ExpandedHeader`), giving `InboxExpandedView` **`360 × 138` DIPs**. All controls reuse existing theme brushes (`IslaForeground`, `IslaBackground`, `IslaSubtle`, `IslaTrack`, `IslaError`) and existing button/row styles (`IslaIconButton`, `IslaChip`, `PillActionButton`, and the `CornerRadius="8" Padding="8,4"` row template already in `InboxExpandedView.xaml`).

```text
|<------------------------- 360 DIPs ------------------------->|
+--------------------------------------------------------------+ ---
| [ G ]  [ O ]  [ + ]                              [ Refresh ] |  28 DIPs (header)
+--------------------------------------------------------------+ ---  9 DIPs (1px divider + 4px margin top/bottom)
| Alice Chen                                        2m   [ x ] |
| Re: Friday release checklist                                 |
| ------------------------------------------------------------ |  83 DIPs (ScrollViewer,
| GitHub                                           14m   [ x ] |           existing row template)
| [isla] Pull request #12 merged                               |
|                                                              |
| Updated 3:29 PM                                       Clear  |  18 DIPs (existing footer strip)
+--------------------------------------------------------------+ --- Total: 138 DIPs
```

### Header states (`28` DIPs tall)
- Each linked account is a `26 × 26` DIP button (`CornerRadius="8"`, `4` DIP horizontal gap) showing the service icon, with the account email/label in its tooltip.
- **Selected icon:** inverted/filled pill matching `IslaChip` (`IslaForeground` background or `IslaTrack` ring/fill, consistent with existing Isla selection indicators).
- **Unread / needs attention:** small `5 × 5` dot in the corner of the icon (`IslaForeground` for unread, `IslaError` if the account needs reconnect).
- **`+` button:** `26 × 26` DIP button using `IslaSubtle` hover; clicking it switches the detail area into an inline provider picker (same pattern as General Space's `+` picker).
- **Right-click on an account icon** (or remove action in Settings): `Disconnect account` (removes metadata and deletes its stored token).

### Detail states (`101` DIPs tall below divider)
1. **Messages list (default):** newest-first `ScrollViewer` reusing the existing `InboxExpandedView.xaml` row layout (`Title` = sender, `Body` = subject/snippet, right-aligned `AgeText` + `22 × 22` dismiss `×`), plus the `18` DIP footer (`Updated <time>` / `Offline` / `Do Not Disturb is on` on the left, `Clear` on the right).
2. **Empty state:** centered `No new messages` (`Opacity="0.5"`) + `Updated <time>`.
3. **Not connected / first run (0 accounts linked):** centered one-line prompt (`Link an account to see messages here`) + `PillActionButton` (`Add account`).
4. **Adding an account (`+` clicked):** inline list of available services (using the `CornerRadius="10"` hover row style) with a `Cancel` link; clicking a service starts browser sign-in, showing `Waiting for sign-in in browser…` + `Cancel`.
5. **Token expired / revoked:** centered `Session expired for <email>` + `PillActionButton` (`Reconnect`).

---

## Decisions & Options (Please Choose)

### 1. Which services at first?

Only services with an **official, documented API** for reading a user's inbox are eligible. **No scraping, no unofficial APIs, no user-token workarounds.**

| Service | Official inbox API? | Details |
| :--- | :--- | :--- |
| **Gmail** | **Yes** | Official Gmail REST API (`gmail.readonly` scope). Lists recent/unread inbox messages, reads sender/subject/snippet/date, opens threads in Gmail web (`mail.google.com`). |
| **Outlook / Microsoft 365** | **Yes** | Official Microsoft Graph API (`Mail.Read` delegated scope). Works for personal Outlook.com/Hotmail and M365 work/school accounts; returns sender/subject/preview/date and `webLink`. |
| **Facebook Messenger** | **No** | Meta's Messenger Platform API is restricted to Facebook Pages / business messaging. There is **no public official API** to read a personal Messenger inbox. **Excluded.** |
| **Discord** | **No** | Discord OAuth scopes cannot read a user's DMs or personal inbox, and using a user token ("self-bot") violates Discord's Terms of Service. Only Bot tokens invited to specific servers are official. **Excluded.** |
| **GitHub Notifications** *(optional)* | **Yes** | Official GitHub REST API (`notifications` scope). Lists PR/issue/mention notifications and opens each item's URL. |

**Options:**
- **1A (Recommended):** Start with **Gmail + Outlook / Microsoft 365**.
- **1B:** Start with **Gmail only** first (smallest initial slice, add Outlook second).
- **1C:** Start with **Gmail + Outlook / Microsoft 365 + GitHub Notifications**.

Also choose account multiplicity:
- **1-Multi (Recommended):** Allow linking multiple accounts (e.g. personal Gmail + work Gmail + Outlook), each as its own header icon with email tooltip.
- **1-Single:** At most one account per service.

---

### 2. How sign-in works

- Standard **OAuth 2.0 Authorization Code flow with PKCE** (RFC 7636 / RFC 8252) in the user's default browser.
- Isla opens a temporary local loopback listener on `http://127.0.0.1:<ephemeral-port>/callback` (`HttpListener`), launches the provider's sign-in URL, waits for the redirect, exchanges the code for tokens, and immediately closes the listener.
- **Isla never sees or stores passwords.**
- **Minimal read-only scopes:**
  - **Gmail:** `https://www.googleapis.com/auth/gmail.readonly` and `https://www.googleapis.com/auth/userinfo.email` (to label the account).
  - **Outlook / M365:** `Mail.Read`, `User.Read`, and `offline_access` (so access tokens renew silently).
  - *(If GitHub is chosen)* **GitHub:** `notifications` (read notifications).
- Because scopes are read-only, Isla cannot send, delete, archive, or alter messages. Dismiss `×` / `Clear` only hides those message IDs locally in Isla.

*(No competing security options here — browser OAuth + PKCE + read-only scopes is the baseline.)*

---

### 3. Where tokens are kept

Follows the exact DPAPI pattern already in `src/Isla/Widgets/Clipboard/EncryptedPinStore.cs`:

- **File:** `%APPDATA%\Isla\inbox-tokens.dat`
- **Encryption:** `ProtectedData.Protect(utf8Json, Entropy, DataProtectionScope.CurrentUser)` with entropy `"Isla.inbox-tokens"u8.ToArray()`. Tied to the current Windows user login; no extra password to manage.
- **Safe writes:** Atomic `.tmp` → `File.Move(..., overwrite: true)`. If an existing file fails decryption/deserialization, it is copied to `inbox-tokens.dat.bad` before overwriting.
- **Strict boundaries:**
  - Access/refresh tokens are **never** written to `settings.json`.
  - Tokens and auth codes are **never** written to `error.log` or debug output.
  - No secrets or tokens are ever committed to git.
  - Disconnecting an account removes its entry from `inbox-tokens.dat` and calls the provider's revocation endpoint where supported (Google supports `oauth2.googleapis.com/revoke`).
- **Non-secret metadata in `settings.json`:** account ID (GUID), provider ID (`gmail`, `outlook`, etc.), display email/label, icon order, and optional per-account peek preference.

---

### 4. Refresh cadence, offline behaviour, and expired tokens

**Refresh cadence — choose one:**
- **4A (Recommended):** Poll every **2 minutes** while Inbox is enabled, plus refresh on manual button click and when opening Inbox if data is older than 30 seconds.
- **4B:** Poll every **5 minutes** in the background + manual refresh button.
- **4C:** Refresh **only when Inbox is expanded** (plus manual refresh) — zero background traffic, but no new-message peeks.

**Offline behaviour (same for all options):**
- Keep showing the last fetched message list from memory.
- Show `Offline` (or `Offline · last updated 3:29 PM`) in the footer; do not pop up errors or spam `error.log`.
- Automatically resume on the next poll tick once connectivity returns.

**Expired or revoked tokens (same for all options):**
- Access tokens renew automatically using the DPAPI-stored refresh token.
- If renewal fails with an auth revocation/expiry error (`invalid_grant` / HTTP 401), mark that account `NeedsReconnect`, show an error dot (`IslaError`) on its header icon, and display a **Reconnect** button in its detail view. Other linked accounts keep working normally.

---

### 5. What happens to today's Windows-notification Inbox?

**Choose one:**
- **5A (Recommended):** Keep Windows Notifications as an extra header icon **only when running with Windows package identity** (Store/MSIX builds, i.e. `AccessStatus != NeedsIdentity`). Standalone `.exe` builds never show it, eliminating the "requires the Microsoft Store app" dead end.
- **5B:** Remove Windows-notification Inbox completely and make Inbox linked-accounts-only (simplest code surface; removes `WindowsNotificationSource` wiring from Inbox).
- **5C:** Keep Windows Notifications as an optional icon available from `+` on all builds (hidden by default; standalone users only see the Store note if they explicitly choose to add it).

---

### 6. Peeks on new messages

**Choose one:**
- **6A (Recommended):** Peek the island when a poll discovers **newly arrived unread messages** (reusing `InboxPeekView` and respecting Windows Do Not Disturb via `IDoNotDisturbProvider`). The first sync after startup seeds the known IDs without peeking so existing unread mail never floods the screen.
- **6B:** Peeks **off by default**, with a per-account toggle to opt in.
- **6C:** **No peeks** for linked accounts — messages appear only when you open the Inbox page.

---

### 7. OAuth app registrations required (user setup steps)

Because Isla is a desktop app with no backend server, each provider requires an OAuth Client ID registered in its developer console.

#### Google Cloud Console (Gmail)
1. Go to [Google Cloud Console](https://console.cloud.google.com/) and create (or select) a project (e.g. `Isla`).
2. Open **APIs & Services → Library**, search for **Gmail API**, and click **Enable**.
3. Open **Google Auth Platform → Audience / OAuth consent screen**:
   - Choose **External** (for personal Gmail accounts; use Internal only for a single Google Workspace org).
   - Fill in app name (`Isla`) and support/developer email.
   - Under **Data Access / Scopes**, add `https://www.googleapis.com/auth/gmail.readonly` and `https://www.googleapis.com/auth/userinfo.email`.
   - While in **Testing** mode, add your Gmail address(es) under **Test users** (supports up to 100 test users with no Google review required; note that publishing publicly to arbitrary Gmail users later requires Google's restricted-scope verification + CASA security assessment).
4. Open **Clients / Credentials → Create OAuth client ID**:
   - Application type: **Desktop app**.
   - Copy the generated **Client ID** (and **Client Secret** — Google's Desktop token endpoint requires sending it even with PKCE; Google documents it is treated as non-confidential for installed apps).

#### Microsoft Entra / Azure Portal (Outlook & Microsoft 365)
1. Go to [Microsoft Entra admin center](https://entra.microsoft.com/) (or Azure Portal → **App registrations**) and click **New registration**.
2. Name: `Isla`.
3. Supported account types: **Accounts in any organizational directory and personal Microsoft accounts** (covers Outlook.com, Hotmail, and Microsoft 365).
4. Redirect URI: choose **Public client/native (mobile & desktop)** and enter `http://localhost` (Microsoft Entra treats `http://localhost` as matching any ephemeral loopback port for native desktop apps).
5. Open **API permissions → Add a permission → Microsoft Graph → Delegated permissions**, and add:
   - `Mail.Read`
   - `User.Read`
   - `offline_access`
6. Copy the **Application (client) ID** from the Overview page. No client secret is needed (public client with PKCE).

#### How Isla loads your Client IDs — choose one:
- **7A (Recommended for private/local dev):** Read from an untracked local config file `%APPDATA%\Isla\oauth-clients.json` (with a simple guided link/button in the `+` picker if missing). Nothing sensitive or account-specific is ever checked into git.
- **7B:** Inject at build time via gitignored local MSBuild/environment properties (for building signed personal installers without an extra runtime file).

---

## Planned Files to Add or Change (Once Approved)

### New files (`src/Isla/Widgets/Inbox/`)
- `InboxAccountModels.cs` — `InboxProviderKind`, `LinkedAccountRecord` (settings metadata), `InboxMessage` (unified message DTO), `AccountSyncState` (`Idle`, `Syncing`, `Offline`, `NeedsReconnect`).
- `IInboxTokenStore.cs` & `EncryptedInboxTokenStore.cs` — DPAPI store at `%APPDATA%\Isla\inbox-tokens.dat` (modeled directly on `EncryptedPinStore.cs`).
- `OAuthLoopbackFlow.cs` — PKCE (`S256`) generator, temporary `http://127.0.0.1:<port>/callback` listener, browser launch, token exchange/refresh helpers.
- `OAuthClientConfig.cs` — loads provider Client IDs (per Option 7A/7B) without logging secrets.
- `IInboxAccountProvider.cs` — provider abstraction (`ConnectAsync`, `FetchMessagesAsync`, `RevokeAsync`, `OpenMessageUrl`).
- `GmailInboxProvider.cs` — official Gmail REST API (`users/me/messages` + metadata fetch + Gmail web URL).
- `OutlookInboxProvider.cs` — official Microsoft Graph API (`/me/mailFolders/inbox/messages` + `webLink`).
- `InboxAccountTabViewModel.cs` — header icon state (selected, unread dot, needs-reconnect dot, tooltip, provider glyph/icon).
- `InboxMessageRowViewModel.cs` — detail list row (sender, subject/snippet, relative `AgeText`, open URL, local dismiss).

### Modified files
- `src/Isla/Settings/AppSettings.cs` & `SettingsService.cs` — add `InboxSettings` (`LinkedAccounts`, refresh/peek prefs, locally dismissed message IDs capped to recent window).
- `src/Isla/Widgets/Inbox/InboxWidgetViewModel.cs` — header-account selection, polling timer, offline/reconnect state, peek deduplication, and (if Option 5A/5C) Windows-notification tab integration.
- `src/Isla/Widgets/Inbox/InboxExpandedView.xaml` — header icon strip + divider + detail list / Connect / Reconnect / `+` picker states inside the existing `360 × 138` DIP area.
- `src/Isla/Widgets/Inbox/InboxPeekView.xaml` — ensure peek renders both linked-account messages and (if kept) Windows notifications cleanly.
- `src/Isla/App.xaml.cs` — wire `EncryptedInboxTokenStore`, `HttpClient`, providers, and background polling/cleanup on shutdown.

### New tests (`tests/Isla.Tests/`)
- `EncryptedInboxTokenStoreTests.cs` — DPAPI round-trip, corrupt-file `.bad` backup, remove/disconnect cleanup.
- `OAuthLoopbackFlowTests.cs` — PKCE challenge generation, state mismatch rejection, cancellation/timeout cleanup.
- `GmailInboxProviderTests.cs` & `OutlookInboxProviderTests.cs` — fake `HttpMessageHandler` tests for message parsing, token refresh, offline handling, and `401`/`invalid_grant` → `NeedsReconnect`.
- `InboxWidgetViewModelTests.cs` — header tab switching, `+` connect flow, local dismiss/clear, initial-sync no-peek + new-message peek respecting Do Not Disturb, Windows tab visibility per Option 5.
