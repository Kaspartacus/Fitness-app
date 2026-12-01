# FitnessApp

Manual private Docker staging on Dev is documented in [the staging guide](deploy/staging/README.md).
It requires separately approved Docker-access/certificate commissioning and explicit
human approval before every Docker mutation; repository implementation does not activate deployment.

FitnessApp is a private, mobile-first fitness application in an intentionally public source repository. Protected functionality requires an approved ASP.NET Core Identity account. The current vertical slices provide SQLite persistence, account administration and authentication, password reset by email, strength programs, running plans and results, a shared calendar, nutrition logging, and profile/settings through the Danish UI.

This README is the public developer setup and operational guide. The private `Kaspers Vault` Obsidian vault is the source of truth for Fitness App project documentation, including `30 Udvikling/Repository-workflow.md`, `30 Udvikling/Design-evidens.md`, and `20 Arkitektur/Nutrition-implementering.md`. [AGENTS.md](AGENTS.md) is the concise Codex entrypoint; code, configuration, migrations, and tests remain authoritative for implemented behavior.

## Prerequisites

- .NET SDK 10.0.103 or a later compatible .NET 10 feature-band SDK, as controlled by `global.json`
- OpenSSL for generating local signing material
- Python 3 for safely JSON-encoding the one-shot User Secrets input below
- A trusted ASP.NET Core development certificate for browser-based HTTPS testing

No Node.js runtime, container engine, or cloud account is required.

## Repository structure

The only solution file is `FitnessApp.slnx`. On Dev, run commands from `/home/codex/projects/fitness-app` or the explicitly selected Fitness App worktree; confirm the Git root first. The original Mac checkout is the inner `Desktop/Fitness app/Fitness-app` directory; its outer `Fitness app` folder is only a container. Other Git worktrees are separate checkouts of this same application, not separate solutions; their default local databases are separate, so do not use them as the ordinary startup folder.

In Codex, set this inner repository as the project's primary folder and start new tasks there. Changing a shell command's working directory does not retroactively load child skills or project configuration into an already-started task. Keep repository skills in `.agents/skills/`; do not copy them into the outer container. See [Codex project folders](https://learn.chatgpt.com/docs/projects) and [skill discovery](https://learn.chatgpt.com/docs/build-skills).

### AI workspace layout

The similarly named folders have different native Codex roles; they are not competing harnesses:

| Location | Responsibility |
| --- | --- |
| `AGENTS.md` and project/test-level `AGENTS.md` | Short shared rules and relevant layer constraints. |
| `.agents/skills/<skill>/SKILL.md` | Reusable, task-specific procedures, loaded when selected. |
| `.agents/skills/<skill>/agents/openai.yaml` | Skill UI metadata, not another executable agent. |
| `.codex/agents/*.toml` | Specialist definitions: cleanup maintainer, large-task implementer and read-only reviewers. |
| `.codex/hooks.json` and `.codex/hooks/` | Optional, explicitly trusted session-context hook. |
| Private Obsidian project notes | Durable decisions and project knowledge, not a duplicate procedure catalog. |

Keep both `.agents/skills/` and `.codex/agents/` in these supported locations. There is no active `.ai/` tree; its legacy guidance was consolidated into the native locations and the vault. Git does not track empty directories, so old checkouts may retain empty `.ai` folders. Remove only verified-empty leftovers, never unknown contents. See [Codex skills](https://learn.chatgpt.com/docs/build-skills) and [custom agents](https://learn.chatgpt.com/docs/agent-configuration/subagents).

Keep always-loaded guidance small: discover skill names/descriptions first, load only the selected workflow and relevant project notes, and inspect affected paths before widening the search. Do not copy the skill catalog, vault, or a full repository map into `AGENTS.md`. Checkpoints, cleanup state, and recovery archives stay local and ignored under `.codex/`; they are not permanent guidance. The exact-message shortcut `Sæt i gang` routes to the cleanup maintainer through `AGENTS.md`; a longer message containing those words does not trigger it.

Task size determines staffing, not a separate Agent OS. The primary agent handles small/standard work; large work separates coordination, implementation and read-only review. The detailed [lean orchestration procedure](.agents/skills/fitness-feature/SKILL.md#lean-orchestration) limits duplicated discovery, context transfer and verification. These are workflow safeguards, not enforced token limits or a measured cost/quality guarantee.

### Application layout

There is one hosted application and one startup project: `FitnessApp.Server`. The Blazor WebAssembly client and ASP.NET Core API run together from the existing server host:

```bash
dotnet run --project src/FitnessApp.Server --launch-profile https
```

Nutrition, strength training, running, calendar, and settings are features of this existing layered modular monolith; none adds a solution, application, executable, web host, or independent startup process.

```text
src/
  FitnessApp.Client          Blazor WebAssembly user interface
  FitnessApp.Server          ASP.NET Core host, API, and composition root
  FitnessApp.Contracts       Shared HTTP request and response contracts
  FitnessApp.Application     Application service contracts
  FitnessApp.Domain          Business rules and domain entities
  FitnessApp.Infrastructure  Identity and EF Core SQLite persistence
tests/
  FitnessApp.IntegrationTests
```

## Local secret configuration

The server requires `Authentication:Jwt:SigningKey`. Administrator bootstrap additionally requires `BootstrapAdmin:Email` and `BootstrapAdmin:Password`; `BootstrapAdmin:DisplayName` is optional. From the repository root, use this `zsh` snippet. It uses masked password input, generates a 384-bit signing key, JSON-encodes every value, and sends the JSON directly to the supported User Secrets standard-input command:

```zsh
read -r "FITNESSAPP_ADMIN_EMAIL?Administrator email: "
read -r "FITNESSAPP_ADMIN_DISPLAY_NAME?Administrator display name: "
read -r -s "FITNESSAPP_ADMIN_PASSWORD?Administrator password: "
printf '\n'

FITNESSAPP_JWT_KEY="$(openssl rand -base64 48 | tr -d '\n')"
export FITNESSAPP_ADMIN_EMAIL FITNESSAPP_ADMIN_DISPLAY_NAME
export FITNESSAPP_ADMIN_PASSWORD FITNESSAPP_JWT_KEY

python3 -c 'import json, os, sys; json.dump({
    "BootstrapAdmin:Email": os.environ["FITNESSAPP_ADMIN_EMAIL"],
    "BootstrapAdmin:DisplayName": os.environ["FITNESSAPP_ADMIN_DISPLAY_NAME"],
    "BootstrapAdmin:Password": os.environ["FITNESSAPP_ADMIN_PASSWORD"],
    "Authentication:Jwt:SigningKey": os.environ["FITNESSAPP_JWT_KEY"]
}, sys.stdout)' | dotnet user-secrets set --project src/FitnessApp.Server

unset FITNESSAPP_ADMIN_EMAIL FITNESSAPP_ADMIN_DISPLAY_NAME
unset FITNESSAPP_ADMIN_PASSWORD FITNESSAPP_JWT_KEY
```

The secret values are not placed in command arguments, shell history, or temporary files. The JSON import updates these keys while preserving unrelated existing User Secrets entries. User Secrets are a development convenience and are not an encrypted production vault. Never add secret values to settings files, client assets, documentation, images, or source control.

## Restore, migrate, and bootstrap

Restore packages and the repository-local EF Core tool:

```bash
dotnet tool restore
dotnet restore FitnessApp.slnx
```

Development startup applies pending migrations to the configured local SQLite database automatically. For an explicit migration step in another environment, run:

```bash
dotnet tool run dotnet-ef database update \
  --project src/FitnessApp.Infrastructure \
  --startup-project src/FitnessApp.Server
```

Create the initial approved administrator once:

```bash
dotnet run --project src/FitnessApp.Server -- bootstrap-admin
```

Bootstrap has no HTTP endpoint and accepts no password argument. It refuses to elevate an existing account. Once an approved administrator exists, rerunning the command reports that initialization is complete and makes no changes.

## Run locally over HTTPS

Trust the development certificate once if needed:

```bash
dotnet dev-certs https --trust
```

Start the hosted application (the `https` launch profile uses Development, so pending migrations are applied on startup):

```bash
dotnet run --project src/FitnessApp.Server --launch-profile https
```

Open <https://localhost:7192>. Only approved users can log in or use protected APIs.

## Registration and administrator approval

Visitors can choose **Opret bruger** on the login page. A valid submission creates one `Pending` Identity account with only the ordinary `User` role. It creates neither an access token nor a server session. Duplicate email submissions receive the same neutral accepted response as a new request and never overwrite the existing account. The endpoint has its own IP-partitioned rate limit.

A genuinely new registration creates one generic inbox notification for each currently Approved administrator, in the same transaction as the pending account. Duplicate registrations remain neutral and create no additional notices. The notice opens **Brugeranmodninger**, which is also available in Settings after administrator login. The bounded list contains only eligible pending registrations and supports `Pending → Approved` or `Pending → Rejected`. Rejection requires explicit confirmation. Decisions are atomic, so an already processed or concurrently decided request cannot be overwritten. Registration time, decision time, and deciding administrator ID are stored in UTC; the browser shows the registration time in the user's local timezone.

Approval permits a later login but does **not** prove ownership of the submitted email address. Registration and approval do not send email; the password-reset flow below sends email only for Approved accounts. Ordinary users do not see administrator navigation, and every administrator endpoint independently requires the live `Admin` role.

## Strength programs

An Approved user opens **Styrketræning** from the protected home page to create, view, edit, reorder, and delete personal programs. A program holds up to 12 ordered workouts, and every workout holds 1–50 ordered exercises. The Figma-aligned mobile flow includes today’s workout, weekly planning, start training, editable actual measurements, completion, and the latest saved performance for each exercise in that workout. Exercises have a name, 1–10 planned sets, and an optional note of up to 250 characters. Weight-based exercises use 0–1000 kg and 1–30 planned repetitions. Warm-up is represented as an ordinary exercise when wanted; there is no separate warm-up flag.

The server derives ownership from the validated session. Lists, reads, updates, and deletes are scoped to that user, including for administrators. Program and exercise changes commit atomically. A version token rejects stale updates or deletions made from another tab and lets the user retain the local draft before choosing whether to reload.

In the workout editor, **Vælg øvelse** opens the catalog. **Find øvelse** expands or collapses the results. Search supports English names and Danish aliases, and **Kategori** filters the results. The complete catalog of 255 exercises is searchable and results display in batches of 24. A catalog selection keeps its stable ID across programs. **Øvelsen findes ikke? Opret selv** opens the manual exercise form. Weighted and bodyweight exercises use repetitions and a kilogram field. Timed exercises use minutes and seconds per set. A saved result keeps the duration that was logged, independently of later edits to the program. Existing exercises and results retain their original names and measurements.

Manual exercises can have one private photo. The editor accepts JPEG, PNG, and WebP files up to 8 MiB. It creates a static RGB PNG up to 512 pixels on the longest side and 1 MiB, strips metadata, and saves the image with the exercise as part of the workout update. Each save accepts up to 2 MiB of new photos. Preview the picture in the editor, and view it in the program preview and active workout. The owner can replace or remove it at any time. Photos belong to the current program and are removed when its exercise is deleted. Workout history stores the recorded performance separately. Photo bytes are served only through the approved owner's authenticated endpoint and have no cacheable public URL. The photo migration refuses to roll back while any private photos remain. Its column removal uses SQLite's native `DROP COLUMN`, supported by the SQLite bundle included with the app.

During a workout, enter weight directly with a decimal comma or dot (up to two decimal places), or use the plus and minus buttons. A positive planned weight is prefilled first. When the plan has 0 kg, the most recent finished measurement for that exercise is prefilled if it exists. The previous measurement appears separately. Catalog exercises share history across the signed-in user's programs, while manual exercises keep their own history within the workout. Unfinished or skipped exercises do not supply a value. Timed exercises continue to use the planned duration and show the previous time separately.

The [catalog expansion](src/FitnessApp.Infrastructure/Persistence/Migrations/20261128110000_ExpandStrengthExerciseCatalog.cs) appends 243 entries to the original twelve. Its source is [Workout Guide at revision `aac5992`](https://github.com/bryllim/workout-guide/tree/aac599224bb9780305239607ef98540b7e0ce389). Of 302 source entries, the expansion adds 128 weight-and-repetition, 103 bodyweight-and-repetition, and 12 timed exercises. It excludes 13 cardio-equipment entries, 14 stretches, three assisted-load entries, one distance-and-duration carry, 12 conditioning drills, and a neutral-grip pull-up variant whose source illustration does not show a distinguishable neutral grip. Dedicated power and strength movements such as jump squats and kettlebell swings remain. The expansion covers 16 equipment labels, including bodyweight, barbell, dumbbell, cable, machine, resistance band, kettlebell, and pull-up bar.

Stop the application before rolling back the catalog expansion through EF Core. The rollback removes only the expansion entries. When a saved program or completed workout refers to an added catalog ID, the database rejects the rollback before changing the records or catalog entries. Keep the pre-upgrade SQLite backup with the matching app release for recovery in that case. Restoring the backup excludes records written after it was taken. An older app release pointed at the expanded database would list exercises whose images it lacks.

Eight source entries match existing FitnessApp slugs directly. One-arm dumbbell row, bicep curl, dumbbell overhead triceps extension, and forward lunge correspond to the existing `dumbbell-row`, `biceps-curl`, `triceps-extension`, and `lunge` IDs. The expansion also consolidates leg curl under lying leg curl, side-lying leg raise under side-lying hip abduction, and bent-over rear delt raise under rear delt fly. Distinct positions, equipment, and weighted variants remain separate when the source represents them separately.

Use a new data migration to add permanent slugs, canonical English names, Danish aliases, categories, measurement types, and image descriptions. Keep published IDs stable. Bundle the matching `<slug>.webp` in `src/FitnessApp.Client/wwwroot/images/exercises/` and check the pose, equipment, and alternative text. All 255 catalog illustrations, including the original twelve exercise IDs, share a consistent 256 × 256 appearance. The [attribution page](src/FitnessApp.Client/wwwroot/images/exercises/attribution.html) records the source frames, credits Bryl Lim and the applicable Everkinetic sources, documents the SVG-to-WebP conversion, and links the adapted images’ CC BY-SA 4.0 license. Catalog images and metadata are served locally, and the app contacts no source website while loading them.

## Running

An Approved user opens **Løb** to see the active plan, this week's sessions, planned-session details, registered results, and the running calendar. **Resultathistorik** is the separate reopening route for all manual and archived-plan results; it is deliberately not a **Seneste løb** overview section, which is absent from the current design. Without a plan, the overview explains the empty state and opens the setup flow. The Figma Make version-47 source and published public preview were reviewed as visual/journey reference for the Danish multi-step setup, plan overview, session detail, active run, manual registration, result detail/correction, and calendar entry point. Figma review is not runtime or pixel-parity verification.

Setup records the runner's current level, the distance they can cover in 30 minutes, target distance and date, weekly frequency, and preferred weekdays. The server derives the owner from the approved session; administrators receive no private-data bypass. Scheduled dates are persisted as `DateOnly` and interpreted consistently in `Europe/Copenhagen`, using a server `TimeProvider` rather than the server's incidental local timezone; client date constraints and calendar display use the same Copenhagen-local day. Danish and invariant decimal input are accepted for kilometres. Server validation accepts a 0.5–15 km 30-minute ability, a 1–100 km target, a target date 7–365 days ahead, and exactly one to seven distinct weekdays matching the selected frequency.

Plan generation is local and deterministic. It schedules every selected weekday from the Copenhagen-local today through the target date, derives Easy, Tempo, Intervals, and Long Run sessions from the stated current ability, and checks the target against the capacity of the final scheduled session. Capacity grows by no more than 10% per completed week, so an infeasible target/date/frequency receives a clear validation response instead of a hard-coded prototype schedule. A new plan is refused while another is active; replacement requires explicit confirmation and the matching plan version, retires the former plan, and leaves its sessions and completed/manual history intact.

Planned sessions retain their type, target distance, pace range, and structure separately from actual results. A planned session can be completed with actual distance, duration, average heart rate, and an optional note, or marked completed without inventing measurements. Manual registration requires a date through Copenhagen-local today plus actual distance and duration; its average heart rate and note are optional. Corrections retain distance and duration for a manual result, while a planned completion may remain measurement-free. Pace is calculated only when a non-zero actual distance and duration exist. Completion uses a unique owner-scoped idempotency value, and saved results use a version value so a stale editor can retain its draft and reload deliberately.

Starting a non-future planned run records its server timestamp and is safe to repeat; a plan permits only one active, uncompleted run at a time, and a conflicting start takes the runner to that existing run. Cancellation clears only an active, uncompleted start. The active screen derives elapsed time from that recorded source and the current clock; it does not manufacture live distance, pace, heart rate, GPS, maps, background tracking, or sensor data. Recoverable load/save failures preserve entered values and offer Danish retry or cancel paths; a stale plan refreshes its version while preserving the setup draft, and destructive/replacement choices require confirmation. Future calendar days do not imply that a manual result can be registered early.

Running uses the shared EF migration history. Development startup applies pending migrations; other environments use the explicit procedure under [Restore, migrate, and bootstrap](#restore-migrate-and-bootstrap). Applied migration state belongs to each environment and is not recorded in this README.

## Password reset and email delivery

The public Danish flow starts at **Glemt adgangskode?** on the login page. Every valid request receives the same response, whether the account is unknown, Pending, Rejected, or Approved. Only Approved accounts are eligible for delivery and eligibility is checked again when a password is changed. Requests have an IP rate limit and an atomic five-minute per-account cooldown. Email work is placed on a bounded in-memory queue so SMTP latency does not disclose whether an account exists.

Reset links use ASP.NET Core Identity's dedicated password-reset token provider with a one-hour lifetime. The origin comes only from the validated `PublicApp:BaseUrl`; it is never derived from a request Host header. Tokens are Base64url-encoded. Reset pages and APIs use `no-store`, and the reset document applies `Referrer-Policy: no-referrer`; the client has no external assets or analytics. A successful reset changes the password and revokes all existing application sessions in one SQLite transaction, preserves approval and roles, and does not sign the user in.

The queue holds at most 32 messages. Delivery is tried twice with a two-second delay. Failures remain neutral to the visitor and produce structured events containing an internal message ID and error type, never the recipient, content, credentials, token, or URL. A full queue drops the message and releases its cooldown reservation so a later request can retry. Because the queue is intentionally in memory, pending mail is lost if the process stops; this slice does not add a broker or durable outbox.

The Infrastructure project pins the transitive `System.Security.Cryptography.Pkcs` dependency to 10.0.13, the patched version for Microsoft advisories [GHSA-846f-f764-76mx](https://github.com/dotnet/runtime/security/advisories/GHSA-846f-f764-76mx) and [GHSA-2fmv-rv2c-59x7](https://github.com/dotnet/runtime/security/advisories/GHSA-2fmv-rv2c-59x7).

Production SMTP uses MailKit, Brevo's relay on port 587, required STARTTLS, normal platform certificate validation, cancellable async calls, and a 15-second timeout. There is no certificate bypass, SMTP protocol log, or fallback transport. SMTP mode fails startup if its configuration is incomplete. `Smtp:FromEmail` and `Smtp:FromName` are configurable so an authenticated domain sender can replace them later without code changes. The owner confirmed successful local Brevo delivery before the strength-program work; automated verification does not send real email.

All previously shared Brevo keys must be revoked. Generate a fresh SMTP key and enter it locally without pasting it into chat. Development defaults to a private pickup directory and needs no SMTP credential. To opt into a separate real-email smoke test, this `zsh` snippet reads the fresh key without echo, keeps it out of command arguments and temporary files, and sends JSON through standard input:

```zsh
read -r -s "FITNESSAPP_SMTP_PASSWORD?Fresh Brevo SMTP key: "
printf '\n'
export FITNESSAPP_SMTP_PASSWORD

python3 -c 'import json, os, sys; json.dump({
    "Email:Transport": "Smtp",
    "Smtp:Password": os.environ["FITNESSAPP_SMTP_PASSWORD"]
}, sys.stdout)' | dotnet user-secrets set --project src/FitnessApp.Server

unset FITNESSAPP_SMTP_PASSWORD
```

User Secrets live outside the repository, but they are not encrypted and are only a development convenience. After the test, remove the transport override to return to pickup mode:

```bash
dotnet user-secrets remove "Email:Transport" --project src/FitnessApp.Server
dotnet user-secrets remove "Smtp:Password" --project src/FitnessApp.Server
```

Do not put SMTP passwords, JWT signing keys, or future credential-bearing connection strings in Git, client configuration, logs, screenshots, or documentation. Deployment must supply runtime secrets through its environment or restricted secret files. GitHub Actions Secrets are workflow inputs and do not automatically become application runtime configuration.

The equivalent environment-variable names use double underscores:

```text
Smtp__Host
Smtp__Port
Smtp__Username
Smtp__Password
Smtp__FromEmail
Smtp__FromName
PublicApp__BaseUrl
ConnectionStrings__DefaultConnection
DataProtection__KeyRingPath
Email__Transport
```

`PublicApp:BaseUrl` has no production default and must be set to the application's real public HTTPS origin. Development uses the actual launch-profile origin, `https://localhost:7192`. Only a loopback HTTP URL is permitted in Development; other environments require HTTPS.

Development and automated tests use the explicit `Pickup` transport. It writes private `.eml` files under `src/FitnessApp.Server/App_Data/email-pickup`, outside `wwwroot`, with a mode-0700 directory and mode-0600 files on Unix. The directory is ignored by Git and has no HTTP endpoint. These files contain live local reset links: inspect them only for local verification, do not attach or commit them, and delete them when finished.

## Local Development SMTP certificate revocation exception

Some macOS/.NET connections to Brevo fail with `SslHandshakeException` and `RevocationStatusUnknown` even when the certificate chain and hostname are otherwise valid. An explicit local-only opt-in is available:

```bash
dotnet user-secrets set "Smtp:AllowLocalDevelopmentRevocationBypass" "true" --project src/FitnessApp.Server
dotnet run --project src/FitnessApp.Server --launch-profile https
```

Stop the existing server before restarting it. This flag does not select SMTP or change credentials; configure `Email:Transport=Smtp` and a fresh SMTP key as described above. It defaults to false and is never enabled in tracked settings. The environment-variable equivalent is `Smtp__AllowLocalDevelopmentRevocationBypass`.

Startup rejects the opt-in unless the environment is `Development` and `PublicApp:BaseUrl` is loopback. At delivery time, the sender also requires a nonempty set of exclusively loopback server listener addresses. Production, Staging, Testing, public origins, wildcard/network listeners, and unknown listener addresses cannot use the exception. Do not expose this local instance through a reverse proxy or tunnel; loopback checks cannot detect those.

The exception only disables certificate revocation checking. Required STARTTLS, certificate expiry, hostname, and trust-chain validation remain enabled, but a subsequently revoked otherwise valid certificate could be accepted. Event 1312 explicitly reports each use without any credentials or email content. Remove the opt-in and restart to restore revocation checking:

```bash
dotnet user-secrets remove "Smtp:AllowLocalDevelopmentRevocationBypass" --project src/FitnessApp.Server
```

## Persistent security storage

The non-secret development connection string remains `ConnectionStrings:DefaultConnection=Data Source=App_Data/fitnessapp.db`. The resolved SQLite file is under the server content root, outside `wwwroot`; database files, journals, and backups are ignored. Restrict the directory to the application account and protect backups. Any future connection string containing credentials must be supplied as a secret.

Identity reset tokens and diary encryption depend on ASP.NET Core Data Protection. The application sets the explicit identity `FitnessApp` and persists its key ring at `DataProtection:KeyRingPath`. **Set `DataProtection__KeyRingPath` to a persistent private directory outside the checkout/application before starting this version.** The old `App_Data/data-protection-keys` location is rejected. With the server stopped, back up and move the complete existing ring; never start with an empty replacement. The directory is set to mode 0700 on Unix. Normal restarts retain valid links and decryptable diary entries only while the same application identity and complete key ring are preserved. See [diary operations](src/FitnessApp.Server/Diary/README.md) for migration, backup, retention and key rotation.

For every runtime, configure an absolute persistent path readable and writable only by the application account. Back it up with the database, do not place it in a publicly served or repository directory, and protect the filesystem or volume with encryption at rest. Explicit filesystem persistence disables Data Protection's automatic at-rest key encryption; this implementation relies on restricted filesystem access and the host's encrypted storage rather than inventing a deployment-specific certificate or vault.

## Manual email smoke test

Real delivery is deliberately separate from automated verification. After rotating the exposed keys and using the masked setup above:

1. Confirm `PublicApp:BaseUrl` is the exact HTTPS origin being tested.
2. Start the app, request a reset for an Approved test account, and confirm one message arrives from the configured verified sender.
3. Open the link, set a new policy-compliant password, and verify the old password and all prior sessions fail while the new password works.
4. Record the result without copying credentials, tokens, complete reset URLs, or personal email content.

The owner completed this delivery check successfully before the strength-program work. This repository records that as owner-confirmed operational evidence rather than an independently repeated automated test.

## Authentication behavior

The server issues signed HS256 JWT access tokens with a 15-minute lifetime and explicit 30-second clock skew. Access JWTs remain in WebAssembly memory. JwtBearer validates signature, algorithm, issuer, audience and expiry; every protected request also reloads the persisted device session, approval, security stamp and current roles. A revoked, rejected/disabled or inactive session cannot use an otherwise unexpired JWT.

An approved login creates one device session with a rolling **30-day inactivity deadline** and a cryptographically random 256-bit refresh credential. Only its SHA-256 hash is persisted. The credential is sent only in a persistent `__Secure-FitnessApp.Refresh` cookie: Secure, HttpOnly, SameSite=Strict, no Domain, Path=/api/auth, with Expires matching the server deadline. Browser/PWA reopening restores the short JWT before protected routing is rendered. Tabs in one browser profile share that device cookie; independent browser profiles/devices have separate sessions. Existing access-only sessions retain their previous expiry and require one normal login to obtain a refresh cookie after migration.

The client reports activity for an initially focused, visible foreground opening (automatic page reload is excluded), trusted pointer/key/touch/wheel input, and a transition back to a visible document. Hidden startup, ordinary API traffic, notification polling, service workers, push delivery and unattended JWT refresh never count. Browser activity signals approximate a human returning; the server cannot cryptographically prove physical user gestures. Activity messages are coalesced to one per minute in the document, and the server updates LastActivityAt/deadline at most once per minute per device. Consequently the saved last activity has up to one minute of granularity. Every successful refresh writes the cookie with that same persisted deadline, even when the refresh itself does not extend it. Continuously active users have no fixed monthly login requirement; a request at or after the deadline cannot revive the session.

`POST /api/auth/refresh` rotates the credential in a SQLite transaction and returns a new memory-only JWT. Successors are deterministically derived with HMAC-SHA256 using the existing stable JWT signing key and an explicit versioned refresh domain; only current/consumed hashes are persisted, never plaintext or encrypted credentials. Exactly one predecessor can remain unacknowledged: if its derived successor still matches the current live hash, retry returns that identical successor cookie without rotation or activity credit. This recovers a committed rotation whose reply/Set-Cookie was lost, even after a long temporary outage, while the original inactivity deadline still applies. Presenting the child acknowledges receipt by rotating it. Older predecessors then return 409 without JWT/Set-Cookie for 30 seconds from consumption, after which replay revokes that device and removes its push registrations. All recovery paths recheck expiry, approval, stamp, revocation, ownership/session binding and current roles. A browser Web Lock serializes login/refresh/logout cookie mutations across tabs, while a local semaphore coalesces in-tab refresh work. Concurrent uses of an unacknowledged predecessor return the same successor; a later conflicting rotation cannot be overwritten. A conflict may retry with the browser's winning cookie, without deleting it. This requires browsers with the Web Locks API; unsupported browsers show a recoverable session error instead of using an unsafe coordination fallback. Consumed-hash history grows with rotations and is deleted by the session foreign-key cascade when that session is deleted; do not remove history for live sessions, as that would weaken replay detection.

Login, refresh and logout require a non-simple `X-FitnessApp-Session: 1` header **and an exact Origin match against validated PublicApp:BaseUrl**. Missing/null/foreign origins and cross-site Fetch Metadata are rejected. The request Host never defines the trusted origin and CORS is not enabled. These cookie-changing endpoints and authentication responses use no-store. The narrowly scoped cookie does not authenticate ordinary API endpoints; those still require the live-validated bearer JWT. Configure PublicApp:BaseUrl to the exact HTTPS browser/PWA origin, including a non-default port. Origin aliases must redirect to it before loading the app.

Request-driven JWT refresh never extends activity unless the explicit activity path is used; idempotent predecessor recovery never extends it. Network errors, 409/429 and server failures enter a retryable unavailable state, hide protected routes and retain the refresh cookie plus the memory-only expected device-session identity; they do not claim session expiry or grant access. Explicit public login, registration and password-recovery routes remain available during pending/failed restoration. A definitive 401 clears memory, advances the request generation and permits login. Request generations are checked before dispatch/retry and on responses; session IDs reject old-tab refreshes after an account switch. Temporary failure alone cannot discard the expected session binding and adopt another account's cookie. Intentional login waits for pending in-tab restoration before capturing its response generation; a later logout or cross-tab account transition cancels that queued login. Successful login revokes the browser cookie's prior session and removes that session's push subscriptions before replacing the cookie; other devices stay signed in. Restoration preserves the existing device push subscription and recipient binding.

Manual logout clears memory and the local push recipient binding, attempts browser unsubscribe, revokes the cookie session even when its access JWT has expired, deletes its server subscriptions, and expires the cookie. A non-secret localStorage logout-intent flag suppresses automatic restoration after an unconfirmed/offline logout; the login page offers an explicit server-logout retry. No credential is stored with that flag. Successful server logout or explicit successful login clears it. Cross-tab account/logout broadcasts discard old memory sessions. Password reset still changes the security stamp and revokes all sessions transactionally; approval/role checks and ownership remain server-controlled.

Never put authentication credentials in localStorage, sessionStorage, IndexedDB, URLs or service-worker caches. The existing reset-link token is a dedicated single-use password-reset credential, not an access/refresh token; its established no-store/no-referrer flow is unchanged. Security rationale follows [OAuth refresh rotation and inactivity guidance](https://www.rfc-editor.org/rfc/rfc9700.html#section-4.14.2) and [OWASP CSRF custom-header/origin guidance](https://cheatsheetseries.owasp.org/cheatsheets/Cross-Site_Request_Forgery_Prevention_Cheat_Sheet.html).

Before serving this version outside Development, back up the existing SQLite database and apply `20261015103000_AddPersistentSessions` using the existing explicit EF migration command above. Preserve the database, signing key and Identity Data Protection key ring through restarts. This feature adds no new secret or service. Migration and rollback must happen while the application is stopped; rolling back discards refresh hashes/history and requires users to log in again. Do not extend pre-existing session expiries in a data migration.

Manual session verification with synthetic accounts (not performed as part of the implementation build):

1. Log in over the configured HTTPS origin. Inspect cookie flags/scope/expiry, refresh the page, reopen the browser, and reopen the installed PWA on a protected deep link. Verify restoration completes without a login flash and the same device notification subscription remains bound.
2. In a controlled test database/time fixture, return just before 30 days, interact, and confirm LastActivityAt, ExpiresAt and cookie Expires move together to the activity time plus 30 days. Repeat beyond the original monthly anniversary. At exactly 30 days without activity, both restoration and a still-valid JWT must fail.
3. Leave an unattended visible/hidden page polling, deliver push with the app closed, and request background refresh. Confirm the activity deadline never moves. Automatic reload must restore without extending activity. Foreground opening or returning to the visible PWA should extend it once, without a timer keeping it alive.
4. Open several tabs and trigger simultaneous refreshes. Verify a single rotation and identical successor cookies on concurrent predecessor recovery, with no overwrite of a later rotation. Drop the winning reply/Set-Cookie, wait minutes/hours within the inactivity deadline, then retry the old cookie: verify the identical child is recovered and LastActivityAt/deadline do not move, even when activity was requested. Present that child once, then replay the older predecessor after its 30-second concurrency window: only that device must be revoked. Use synthetic fixtures; never copy live credentials into logs or reports.
5. Submit cookie endpoint requests without the custom header, without Origin, with a foreign/lookalike Origin, and with cross-site Fetch Metadata. Expect 403 and no cookie mutation. Check all authentication responses are no-store.
6. Disconnect during restoration/refresh, reconnect and choose retry. Confirm there is no login redirect loop, no access while unavailable, and no credentials prompt when the cookie remains valid. While restoration fails, directly open login, registration, forgot-password and a valid password-reset link; each public flow must remain usable. Navigate back to a protected route and verify it is still gated. Log out offline, reload, confirm restoration stays suppressed, then retry server logout online.
7. Log into account A with phone push enabled, then switch to account B in another tab. Confirm old requests/responses cannot restore A or renew B from A's session, all tabs discard stale identity, A's device subscription is removed, and private previews/bindings are cleared. An independent second device remains signed in.
8. Log out with an expired JWT and verify cookie/session revocation. Reset the password with two devices signed in; reject/disable the account; revoke a session server-side; remove an Admin role. Confirm refresh and APIs respect each change immediately and notification delivery respects revocation/stamp/approval.

## Development workflow

New work uses `feature/<description>`, urgent fixes to main use `hotfix/<description>`, and other unexpected behavior uses `bugfix/<description>`. The single detailed policy is [Branch lifecycle](.agents/skills/fitness-pr/SKILL.md#branch-lifecycle), including maintenance naming and safe retirement of existing legacy names. After a task's PR merges into main, Codex deletes its completed branch locally and on origin when it observes the merge and verifies safety. No watcher is installed: if the task ended before merge, cleanup remains pending until the next task. Main, unfinished work, active PRs, and uncertain history are preserved and reported rather than force-deleted.

Use the [native AI workspace layout](#ai-workspace-layout) and shared local/CI verification entrypoint `./scripts/verify.sh`. The workflow is documented in the private vault note `30 Udvikling/Repository-workflow.md`. Project hooks require explicit review and trust through `/hooks`; the repository does not bypass that protection.

The [Project knowledge loop](AGENTS.md#project-knowledge-loop) governs relevant Obsidian updates during authorized change tasks, including the no-vault fallback and PR handoff. It is not a background synchronizer. A GitHub reviewer does not automatically receive a local vault; `.github/PULL_REQUEST_TEMPLATE.md` carries only the minimum non-sensitive review context and any pending knowledge reconciliation.

## Verification

```bash
./scripts/verify.sh verify
./scripts/verify.sh audit
./scripts/verify.sh publish
node --test tests/FitnessApp.IntegrationTests/session.test.cjs
```

The integration suite uses isolated real SQLite databases, not EF InMemory. The dependency-free Node test executes the actual browser session script in an isolated VM with controlled fetch, Web Locks and storage to verify logout/login races; it does not launch an app or browser. PR CI runs this check in addition to the unchanged Verify and Audit commands. Run the commands above for current verification evidence.

### Playwright browser verification

Use Node.js 24 with npm, OpenSSL 3, and the repository's .NET SDK on Linux or macOS. Install Chromium once and rerun the last command after changes:

```bash
cd tests/FitnessApp.BrowserTests
npm ci --ignore-scripts
npx playwright install --only-shell chromium
npm test
```

On Linux, use `npx playwright install --with-deps --only-shell chromium` to install missing system libraries through the OS package manager. Keep port 47192 free. Playwright starts a local Development build on HTTPS loopback with a disposable SQLite database, a synthetic administrator, local email pickup and a self-signed certificate. The host uses a fresh home directory and an explicit runtime environment. The test browser ignores certificate errors for this isolated origin and blocks outbound browser requests.

The suite covers registration, the pending account's rejected login, and main navigation at 390 × 844 and 1440 × 900. It checks that desktop uses a sticky top bar and phone uses the bottom menu. Navigation coverage includes switching tabs, the active tab after browser back and forward, direct access to a protected subpage, and keyboard focus and activation. A 360 px mobile check verifies that the navigation remains visible without horizontal overflow.

The strength scenario verifies the editor's set and repetition controls, reordering with a pointer or keyboard, and order after saving and reopening the workout. It also checks exercise notes, the sticky finish action, and retrying a failed save with the workout draft intact.

Open `tests/FitnessApp.BrowserTests/test-results/` locally or download **playwright-browser-evidence** from the PR verification run's **Artifacts** section in GitHub Actions. CI requests 14 days of retention. PNGs show checked milestones and the page at failure. `failure-trace.json` lists named steps, durations and outcomes. The upload includes only these files. Native traces, network captures, and saved browser storage are disabled to keep credentials and session data out of evidence.

Every application behavior change needs evidence in its handoff. For browser-visible changes, add or update a Playwright scenario for the changed flow and link its named screenshots on the relevant mobile and desktop sizes. Capture the screenshots after verifying the new behavior with assertions. Follow [the repository guidance](AGENTS.md#local-maps-and-procedures) for other verification evidence and reporting gaps.
The Publish check runs the Dockerfile's Release publish command, inspects the actual HTML/bootstrap/runtime resource graph, and requests its assets through the published Server using temporary synthetic SQLite, keys and configuration. It rejects unresolved HTML placeholders, missing resources, incorrect resource integrity, HTML fallback responses and wrong JS/Wasm content types. It uses no Docker or real staging data. CI runs this separately from Verify/Audit; backend readiness alone does not establish a working client, and a real-browser rendering check remains necessary before calling a deployment usable.

This classic hosted WebAssembly app keeps stable `blazor.webassembly.js` and `dotnet.js` entry points: the host's referenced publish copies the client HTML as Content rather than generating the standalone SDK import map. Runtime/Wasm/assembly content fingerprints remain enabled. Do not reintroduce standalone-only HTML placeholders without verifying the complete published boot graph. See [Microsoft's WebAssembly publishing guidance](https://learn.microsoft.com/en-us/aspnet/core/blazor/host-and-deploy/webassembly/?view=aspnetcore-10.0#publish-without-an-html-document).

## Future operations

Pull requests targeting `main` run `.github/workflows/pr-verification.yml`, which calls the same shared verification script with read-only repository permissions and no production secrets or deployment. When deployment work begins, CI/CD secrets belong in GitHub Actions Secrets and the Raspberry Pi requires separate runtime secret provisioning. Evaluate a genuinely no-license-cost vault together with its operational burden before adoption; do not assume Azure Key Vault or another hosted service remains permanently free. Optional local structured-log search is available through the provisioned [Grafana + Loki + Alloy setup](monitoring/README.md). It preserves `dotnet run` and defaults to console-only logging; hosted application deployment remains future work.

The Server project uses `Microsoft.AspNetCore.Components.WebAssembly.Server` 10.0.13, the patched version for Microsoft Blazor debugger advisories [GHSA-g27p-qf6j-c96c](https://github.com/dotnet/aspnetcore/security/advisories/GHSA-g27p-qf6j-c96c) and [GHSA-qjpx-jqm5-h2c4](https://github.com/dotnet/aspnetcore/security/advisories/GHSA-qjpx-jqm5-h2c4).

Dependency audit failures print only validated package IDs, resolved versions, severities and public GitHub advisory links. Raw audit JSON, source URLs and diagnostic output remain private; vulnerable or incomplete results still fail CI.

## Appearance

Open **Indstillinger → Indstillinger → Udseende** and choose **Lys** or **Mørk**. Native buttons support Tab/Shift+Tab and Enter/Space; the active option has a checkmark and pressed state. The theme applies immediately. A failed save restores the previous choice and displays a retryable error.

The authenticated user's `UserSettings.Theme` is the source of truth (`dark` by default). `PUT /api/settings/theme` accepts only `light` or `dark` and derives ownership from validated server claims. Theme writes do not update other settings. The `AddThemePreference` migration defaults existing rows to dark.

Only the theme string is cached in `fitnessapp.theme` local storage. The synchronous `wwwroot/js/theme.js` script applies it before CSS and Blazor load; storage denial falls back safely. Authentication changes reload the server preference, never upload the cache, and invalidate earlier reads/saves. Shared semantic tokens in `wwwroot/css/app.css` cover both palettes, including native controls via `color-scheme`. Theme metadata and the matching manifest use the same PWA identity and selected background. Installed launch-screen/manifest refresh timing depends on the browser/OS.

Manual verification remains required on desktop and phone: both themes across strength, running, nutrition, calendar, settings, login and recovery; dialogs, dropdowns, charts, notifications and loading/empty/error states; focus, hover, selected/disabled controls; reload before Blazor, failed saves, and logout/account switching. Also check installed PWA chrome and launch screens. No local app, browser QA or tests were run for this feature at the owner's request; CI remains enabled.

## PWA installation and scheduled notifications

The existing server hosts a standalone PWA, an authenticated notification inbox and Web Push. The header bell opens the shared centred modal, newest first, in pages of 25. Only the IDs returned by a successfully loaded page are marked read; later arrivals remain unread. Closing the modal preserves history. Category preferences apply to both new inbox entries and push; disabling a device only disables push on that device. Historical entries are retained, including legacy notification kinds; request-time training notices are no longer generated. Administrator registration notices are created transactionally only for genuinely new accounts and appear in the authenticated inbox; they do not send email or phone push.

The background worker runs every 30 seconds while the server is available. All times use the user's saved `TimeZoneId`, default `Europe/Copenhagen`, with the timezone database handling daylight saving:

| Local time | Decision |
| --- | --- |
| 07:00 | One overview of enabled, still-planned running/strength activities from the canonical calendar, including occurrence moves and completion. No activities means no message. A single activity opens its exact route; several open that date's calendar. |
| 10:00 / 14:00 / 19:30 | Breakfast / lunch / dinner respectively: an empty meal can produce a reminder. A filled meal can instead produce cumulative nutrition progress when enabled and newly added food exists since the last progress notification. Never both for a slot, and disabling reminders never makes an empty meal eligible for progress. |
| 20:00 | Separate opt-in diary reminder when today has no saved non-whitespace text; opens today’s editor through login and diary protection. |

Nutrition uses existing nullable calculations and canonical targets. Unknown nutrients display `ukendt`, and missing targets are omitted. A SQLite insertion trigger writes an append-only `NutritionLogAdditions` sequence atomically with new entries (including recipes); edits/deletes do not advance it, and receipt retries do not insert a second entry. The migration backfills existing saved entries. The full breakdown is in the protected inbox; optional phone previews are concise, with generic wording by default.

Occurrence decisions (including “nothing to send”), inbox entries and per-device delivery rows are persisted transactionally. `(UserId, Date, Slot)` and `(UserId, SourceKey)` prevent duplicate logical notifications. Recovery is limited to **15 minutes after the scheduled time**; there is no obsolete reminder backlog. Delivery rechecks preferences, meal/activity state, account approval, session revocation and security stamp. A queued reminder that becomes irrelevant is suppressed, not converted into a second kind. Each delivery has a 60-second database lease and at most three attempts; provider TTL is the remaining portion of the same 15-minute window. Expired subscriptions (404/410) are removed. Provider acceptance and actual display cannot be transacted together: a crash can retry a provider-accepted push, so stable push topics and visible notification tags replace duplicates; this is not an exactly-once device-delivery guarantee. Push failure never deletes the inbox row.

### HTTPS, VAPID and server operation

Use a publicly reachable **HTTPS** origin trusted by the phone; a laptop's localhost certificate/URL is not sufficient on another device. Keep the server running and its SQLite database persistent. Apply `AddScheduledNotificationsAndWebPush` using the normal EF migration procedure before serving the updated application; do not use a new or ephemeral database. No push worker runs in the integration-test host.

Push uses [Lib.Net.Http.WebPush 3.3.1](https://www.nuget.org/packages/Lib.Net.Http.WebPush), with [VAPID authentication](https://tpeczek.github.io/Lib.Net.Http.WebPush/articles/push-service-client.html). Configure a persistent P-256 VAPID key pair through **User Secrets** for development or deployment secret injection:

| Configuration key / environment variable | Value |
| --- | --- |
| `WebPush:PublicKey` / `WebPush__PublicKey` | Base64url uncompressed P-256 public key (65 bytes). Only this key is returned to the browser. |
| `WebPush:PrivateKey` / `WebPush__PrivateKey` | Base64url P-256 private scalar (32 bytes). Server-side only. |
| `WebPush:Subject` / `WebPush__Subject` | Operator contact `mailto:` URI or HTTPS contact URI. |

Generate the pair once using a trusted P-256/VAPID key-generation tool, inject it without printing or committing it, and retain it across restarts/deployments. Do not regenerate on startup; rotating the pair requires devices to resubscribe. Leaving all three values empty keeps the inbox/scheduler usable and clearly reports push as unconfigured. Partial/malformed configuration fails validation. Never place the private key in `wwwroot`, browser code, logs, screenshots or source control. Subscription endpoints/keys are also sensitive: restrict database access and backup access, and keep sensitive EF logging disabled.

Outbound push is restricted to HTTPS port 443 on `fcm.googleapis.com`, `updates.push.services.mozilla.com` and `*.push.apple.com`; requests have redirects and proxy use disabled. DNS resolves to a validated public address, and the connection uses that exact address. Other providers need an intentional reviewed allowlist change. The sender uses its own HTTP client without factory request-URL logging and never logs provider exception content. Protected notification/settings endpoints have per-owner rate limits; a persisted, account-wide five-minute cooldown also protects the test action. Up to ten active device subscriptions are allowed per account. A separate random installation ID survives browser logout/login so a new subscription replaces that installation's old subscription for the authenticated owner. Replacement never modifies another owner's rows. Disabling clears the local recipient binding immediately, then deletes only the authenticated owner's subscriptions for that installation. If server cleanup fails, settings reports the failure and keeps the disable action available; the stable installation ID and server status allow retry after a page reload without restoring private previews. Revoked-session and obsolete-security-stamp rows are reclaimed before checking the limit; ordinary token/session expiry does not reclaim a closed phone's subscription.

Subscriptions are bound to a server session for **revocation**, not to its short access-token expiry. Closing the app, locking the phone, or letting its access token expire does not stop delivery. Explicit server logout deletes that session's subscriptions; password/security-stamp changes and account suspension prevent delivery. On logout or a new login, the browser clears the opaque IndexedDB recipient binding and unsubscribes before another account can receive detailed previews. Re-enable phone push after login. The migration preserves the retired admin opt-in separately for rollback; running and strength initially inherit only the old training preference. Administrator registration notices, including historical rows, remain stored; list, unread counts, read acknowledgements and destinations require the current server-validated Admin role. Each push and each click checks the current binding; a stale-recipient push displays only generic wording and opens generic settings, never the prior account's destination. Every received push, including malformed or stale payloads, calls `showNotification`. No authentication tokens or private API responses are cached, no offline writes are added, and the service worker has no fetch/cache handler. Validated same-origin click destinations are resolved again by owner on the server and retained safely through login, including percent-encoded Danish route names; encoded separators, double encoding and external return paths are rejected; missing activities show a useful calendar fallback.

### Installation and manual phone verification

On iPhone/iPad (iOS/iPadOS 16.4+), open in Safari → Share → Add to Home Screen, then launch that Home Screen app. Open **Indstillinger → Notifikationer** and tap **Slå til på denne enhed** to request permission. Permission is never requested automatically. See [WebKit's Home Screen Web Push requirements](https://webkit.org/blog/13878/web-push-for-web-apps-on-ios-and-ipados/) and [Apple's visible-notification requirement](https://developer.apple.com/documentation/usernotifications/sending-web-push-notifications-in-web-apps-and-browsers). On other supported browsers, use the browser's install action. OS Focus, power restrictions, connectivity and provider availability may delay/block delivery; exact scheduled delivery is not promised.

Manual checklist (use synthetic test data):

1. Install on a real iPhone/Android, verify the standalone icon/launch and unsupported, uninstalled, denied and unconfigured states. Enable push via the explicit button; send a test, then verify the second test is rate-limited. Close the app and lock the phone before delivery; repeat after access-token expiry.
2. At the user's local 07:00, verify one activity opens the exact run/workout; several open today's calendar. Move, complete or remove one occurrence before dispatch and check suppression/fallback. Independently disable running/strength.
3. At 10:00, 14:00 and 19:30, check the matching empty meal produces only its reminder, while filled meals produce progress only after new saved food. Edits, deletes and duplicate submissions must not create new-food progress. Check unknown nutrients and absent targets.
4. Open the bell on mobile/desktop: loading, empty, failure/retry, pages, timestamps and unread count. Let a new notification arrive during loading; only the loaded IDs become read. Close/reopen and confirm history remains.
5. Verify generic lock-screen text by default and concise details after opt-in. Click through logged-out login to the correct date/meal. Log out, switch accounts, and verify previously queued/displayed notifications cannot reveal the former account's details or route. Test a second device and device-only opt-out.
6. Restart within and outside the 15-minute window; confirm no duplicate inbox rows or obsolete reminders. Simulate provider failures/expired subscriptions in CI fixtures; inbox history must remain. Real-device delivery and browser UI must be verified manually; a successful build or queued test is not delivery evidence.
