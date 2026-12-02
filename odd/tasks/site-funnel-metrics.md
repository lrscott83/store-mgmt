# Site funnel metrics — SuperAdmin dashboard

Objective: add five funnel metrics to the SuperAdmin dashboard inside its existing 7/30-day filter.
Branch: `feature/site-funnel-metrics`. Delivery strategy: ask-on-risk. Test runners: `dotnet test` (xUnit), `pnpm vitest` + `pnpm typecheck` (frontend-react).

## Specs

S1. The SuperAdmin dashboard (`frontend-react/apps/web-store-pos/app/admin/dashboard/routes/dashboard.tsx`) MUST show five additional metrics, governed by the SAME existing date filter (`7 days` / `30 days`):

- visitors reaching the landing page (`/`)
- visitors reaching the register page (`/register`)
- completed registrations
- visitors reaching the login page (`/login`)
- successful authentications

S2. "Cantidad de usuarios" for the three page metrics MUST be counted as UNIQUE DAILY VISITORS: `COUNT(DISTINCT VisitorHash)` per day, not raw page views.

S3. Completed registrations and successful authentications MUST be recorded as new anonymous events in the existing `SiteEvent` table, through new `SiteEventKind` members. `Kind` is stored as `integer` with no check constraint, so no database migration is required for the new members.

S4. The day axis MUST follow the CLIENT's timezone, never a fixed zone and never the server's `UtcNow`. The request MUST carry `today` (`yyyy-MM-dd`, the viewer's own calendar day, built from local parts) and `timeZone` (the IANA zone from `Intl.DateTimeFormat().resolvedOptions().timeZone`). The server MUST resolve the zone with `TimeZoneInfo`, compute each day's UTC boundaries, and handle DST (23/25-hour days) correctly. A missing `timeZone` falls back to UTC; a present but invalid zone MUST fail validation with 400 through the FluentValidation pipeline.

S5. The response MUST contain exactly N dense per-day buckets (N = 7 or 30), including explicit `0` for days without events, so the frontend maps bucket index to day label 1:1 with no shift (same contract as `GetStoreLastUsagesQuery.cs:47-51`).

S6. The read endpoint MUST be SuperAdmin-only: `[HasPermission(StoreRoleFeatures.SuperAdmin)]` on the action and an `IsSuperAdmin` check inside the handler, mirroring `UsagesController` / `GetStoreLastUsagesQuery.cs:44-45`.

S7. Hard constraints: `frontend/` (Angular) is legacy and MUST NOT be read or modified; existing E2E tests (`backend/src/SMCA.WebApi.E2ETests/**`, `frontend-react/e2e/**` including `e2e/support/**`) MUST NOT be modified — new coverage goes in NEW files.

S8. Every work-unit commit carries its own RDD review: assess `--committed-only --base-ref <parent of that commit>` with no untracked files and no dirty tracked changes.

## Tasks

| ID | Specs | Route | Status | Commit |
| --- | --- | --- | --- | --- |
| T1 — Backend write path: new kinds, catalog paths, event factories, `IHttpContextService.UserAgent`, `ISiteEventRecorder` + implementation, hooks in Login/Register, unit tests | S3, S7 | delegated (writer) | done | `fbbf507b`, fix `d5246433` |
| T2 — Backend read path: repository window read, `GetSiteFunnelQuery` + DTO + validator + timezone math, `SiteTelemetryController` endpoint, unit tests | S1, S2, S4, S5, S6 | delegated (writer) | in progress | — |
| T3 — Frontend: funnel service (today + IANA timeZone), five KPI cards in the same 7/30 filter, i18n, unit tests | S1, S4, S5 | delegated (writer) | done | `13b9ff48`, correction `79cde2db` |
| T4 — Hardening from the reviews (all findings NOT fixed yet), delivered LAST | S2, S4, S6 | delegated (writer) | pending | — |
| T5 — Funnel correctness (L7): all five stages count DISTINCT daily visitors and are nested, so no stage can exceed the previous one (covers both login and registration) | S2, D7 | delegated (worker) | done | — |

### T4 backlog

**Closed in `a081069f` (backend, reviewed):** items 1-9 — handler-side `Days` guard sharing `FunnelWindow` with the validator, projected range read (`SiteEventFunnelRow`), read-path log (window, rows, elapsed), cancellation catch narrowed with `when (cancellationToken.IsCancellationRequested)`, recorder test renamed, Register ordering/short-circuit/never-throws pinned, handler zone-rejection test, a first bucketing test (later found non-discriminating: it supplied UTC, whose result is identical to the fallback, so it proved nothing — superseded by `6584d0c1`), and a NEW E2E file for route + permission + real EF projection.

**Closed in the follow-up commit (backend, reviewed):** the DST proof no longer depends on host tzdata — the boundary math moved to `LocalDayBoundary.StartUtc(DateOnly, TimeZoneInfo)` and is pinned at HELPER level with a `CreateCustomTimeZone` rule whose DST starts at midnight (23-hour day) and no IANA id, so the same input gives the same result everywhere. That replaces the host-dependent IANA handler test, which was deleted: it pinned the same rule end to end through `Handle`, and that route is no longer covered. The bucketing test now supplies `Etc/GMT+5` and asserts a shift the UTC fallback cannot produce, so "the zone is honored" is actually proved at handler level; that test still needs the host's tzdata/ICU to RESOLVE the id, a dependency kept on purpose because it is the only handler-level proof of that property — the boundary math is where the host independence lives.

**Still open (frontend, T4b) — CLOSED in `82707d22`:** items 10-15. The funnel failure is now explicit (comment states why it degrades silently, and `succeeded === false` is handled in its own branch), the service tests assert a fixed URL contract with an injected `today` instead of rebuilding the service's construction, the dashboard mock carries the full response envelope, the local-day assertion is host-independent, and the render treats a partial payload as unusable so a missing series cannot blank the dashboard (pinned by a test that failed against the unguarded render). Item 16 (the race) was already closed in `79cde2db`.

**Accepted, needs an owner decision (not a mechanical fix):**

17. The funnel window read still has no row cap (resilience lens, pre-existing). Projection cut the columns, not the cardinality. A cap silently undercounts a 30-day window, so this is a product tradeoff — cap + undercount vs. an unbounded read — not something to decide inside a hardening task.

**Accepted, inherent:**

18. `GetSiteFunnelQueryValidatorTests` still resolves one real non-UTC id (`Europe/Madrid`); accepting IANA ids at runtime inherently needs tzdata. The duplicate `[InlineData("UTC")]` row xUnit collapses is cosmetic dead weight.



D7. ~~Per-day magnitude: the three page metrics count DISTINCT `VisitorHash` (S2); `Registration` and `LoginSuccess` count EVENTS in the bucket. Two registrations or two logins by the same person on the same day are two actions, not one.~~ **Superseded by L8**: all five series count DISTINCT `VisitorHash` per day; each series measures only its own fact, so an action never feeds a page series and vice versa.

### Decisions

D1. Authentication and registration events are NOT bot-filtered. A successful login or a completed registration is an authenticated action that really happened; the bot filter protects page-view traffic only. Page views keep their existing write-time filter untouched.

D2. Telemetry is best-effort. It is written AFTER the authentication/registration commit, in its own unit-of-work save, inside a try/catch that logs and never throws: telemetry must never break login or registration (same philosophy already documented in `RecordSitePageViewsCommand`).

D3. The recorder reuses the existing invariants rather than re-implementing them: `SiteTelemetryHash.Visitor`/`Session` for the hashes, `CatalogDeviceClassifier.Resolve` for the device type, `CatalogSourceClassifier.Resolve` for the source. `IHttpContextService` gains a `UserAgent` property because the hashes are (day + IP + UA) and the abstraction does not expose the UA today; both implementations (`SMCA.WebApi/Services/HttpContextService.cs`, `WebApiTest/Services/HttpContextService.cs`) must implement it.

D4. Server-authored paths live in `SiteEventCatalog` as constants (like `ManualHtmlPath` already does), not as literals at the call site: `RegistrationPath = "/register"`, `LoginSuccessPath = "/login"`.

D5. Read endpoint is a new `SiteTelemetryController` at `GET ~/api/v1/site-telemetry/funnel?today=&days=&timeZone=`, SuperAdmin-only at class level plus an `IsSuperAdmin` check in the handler. The 7/30 window is `days`, so the frontend makes ONE call instead of one per window.

D6. Aggregation is done in memory over the window rows (the same choice `GetStoreLastUsagesQuery` and the per-store catalog aggregate already document), because `OccurredAt.Date` does not translate in Npgsql. Per-day UTC boundaries come from `TimeZoneInfo`; DST is handled with `TimeZoneInfoOptions.NoThrowOnInvalidTime` because `America/Havana` starts DST AT midnight, which makes 00:00 an invalid local time on that day.

## Log

L1 (2026-11-29, user request, verbatim):

> necesito entonces que en dashboard del SuperAdmin adicionar en el mismo filtro por fecha la cantidad de usuario que llegan al landing, los que llegan al register, los que se registran, los que llegan al login y los que se autentican. Recuerda usar los subagentes para el explorer, para el worker y las tareas que debes usar los subagentes. Usa codegraph para las cosas que debes usarlo y no usar grep o otro comando para esos casos. Ademas tienes que hacer RDD cada vez que toque. Cualquier duda me preguntas para que no asumas nada de nada.

L2 (2026-11-29, decisions confirmed by the user): unique daily visitors for the three page metrics; new `SiteEvent` events for registrations and authentications; metrics live inside the existing 7/30 filter; day axis follows the client's timezone.

L3 (2026-11-29, evidence): `SiteEventKind` values are `PageView=1`, `ManualView=2`; `Kind` column is `integer` with no check constraint, so new members need no migration. `SiteEvent` is append-only with no aggregate read today (`ISiteEventRepository.cs:6-15`). `LoginCommandHandler` writes only a `RefreshToken`; no login audit exists anywhere in `backend/src`.

L4 (2026-11-29, T1 done in two commits): `fbbf507b` added the kinds, catalog path constants, entity factories, `IHttpContextService.UserAgent` (default member, so the design-time factory and the E2E stub keep compiling untouched), `ISiteEventRecorder`/`SiteEventRecorder`, the DI registration and the two handler hooks. RED observed 7 failing of 13 in the new suites, GREEN 13/13; full `Application.Tests` 1966/1966; `dotnet build backend/src/SMCA.sln` succeeded. Reviewed (lenses risk, resilience, reliability; approved, lineage `review-59c1b35dfa142c5d`, acknowledged).

L5 (2026-11-29, T1 review findings): the resilience lens found that `RegisterCommand` recorded the event BEFORE the welcome-message and notification services, which commit on the same scoped unit of work — a failed telemetry insert would stay `Added` and be retried by those commits outside the recorder's guard, turning a good registration into a 500. Fixed in `d5246433`: the event is now the last write of the request, the interface remarks state the real shared-scope coupling, a cancelled request logs at Information, and two tests pin the empty-User-Agent path and the cancellation path. Reviewed (lenses reliability, resilience; approved, lineage `review-4e8e5acf33de19c9`, acknowledged).

L6 (2026-11-29, accepted follow-ups from the second review, not blocking): (a) the cancellation catch demotes every `OperationCanceledException` to Information, so a server-side timeout would not reach the error channel — refine to `when (cancellationToken.IsCancellationRequested)` if error-channel fidelity ever matters; (b) `SiteEventRecorderTests.RecordRegistrationAsync_CommitsItsOwnUnitOfWork` keeps a name that contradicts the shared-scope contract — rename on the next touch of that file; (c) the login comment's safety claim was verified against code (`TryBuildLoginDekWrapsAsync` performs reads and DTO building only, no `SaveChangesAsync`), so the claim holds.

L8 (2026-12-02, review correction): the RDD review rejected the nesting part of L7. Making the three page series absorb the action visitors redefined three pre-existing metrics (`LandingVisitors` went from 0 to 1 for a registrant with no `/` view). Final rule: all five series count DISTINCT `VisitorHash` per day, each measures only its own fact, and actions never feed the page series. The "funnel can never rise" guarantee is dropped: it cannot be enforced without redefining the page metrics.

L9 (2026-12-02, review warnings closed): (a) `R3-NULL-VISITOR-HASH-DEDUPE` — an action row with a blank `VisitorHash` no longer collapses into one "visitor": `ActionIdentity` gives each such row its own key, pinned by a unit test (RED observed: 1 instead of 2). (b) `R3-CONSUMER-CONTRACT-UNPROVED` — new E2E `SiteFunnelContractE2ETests` (new file, existing E2E untouched) seeds a page viewer per page, one registrant with no `/register` view and one visitor authenticating twice, and asserts over real HTTP that each series is exactly 1: distinct visitors for the actions, and no action feeding a page series.

L7 (2026-12-02, user request, verbatim):

> anja y lo mismo revisalo y si hay que arreglarlo lo haces para el registro. Recuerda usar los subagentes para el explorer, para el worker y las tareas que debes usar los subagentes. Usa codegraph para las cosas que debes usarlo y no usar grep o otro comando para esos casos. Ademas tienes que hacer RDD cada vez que toque y cuando termines paras para revisar el resultado. Cualquier duda me preguntas para que no asumas nada de nada.

Context: the SuperAdmin funnel showed 3 "Autenticaciones exitosas" against 2 "Visitantes del login". Root cause confirmed in code: the three page series deduplicate by `VisitorHash` while `Registration` and `LoginSuccess` were plain event counters (`GetSiteFunnelQuery.cs:126-133` before this change), so a repeat visitor made a later stage outgrow the previous one. The registration branch has the identical defect.

Change: all five stages are DISTINCT daily visitor sets, and the stages are nested — a `Registration` feeds landing + `/register` + registrations, a `LoginSuccess` feeds landing + `/login` + authentications. Each day's sets are therefore nested and the funnel can never rise. The DTO shape, the dense-bucket contract, the window math and every E2E test are untouched; the frontend needs no change because it already sums the series.
