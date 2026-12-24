# CutList agent instructions

> **IMPORTANT**: Keep these shared instructions updated when functionality changes, entities are added/modified, new pages or services are created, or architectural patterns evolve. Keep `CLAUDE.md` as the thin `@AGENTS.md` import.

This file provides shared guidance to coding agents working in this repository.

## Repository Workflow

- GitHub is the primary repository: `https://github.com/ajisaacs/CutList.git` (`master`). Push changes and open/merge pull requests on GitHub.
- Gitea `aj/CutList` is a read-only hourly pull mirror of GitHub, for code and tags only. Do not push to Gitea or treat it as the issue/PR/release tracker.
- The original Gitea repository is retained, archived, as `aj/CutList-before-github-primary`; do not delete it.
- GitHub Actions `.github/workflows/build-cutlist.yml` publishes public `ghcr.io/ajisaacs/cutlist` images (`latest` and full commit-SHA tags) for relevant `master` pushes or a manual run on `master`. Anyone can pull the images without credentials. Publishing does not redeploy the application.
- GitHub Actions `.github/workflows/test.yml` runs the Core, Web (Testcontainers SQL Server) and Python tests on every push and pull request; `build-cutlist.yml` calls it and publishes only after it passes.
- The legacy `.gitea/workflows/build-cutlist.yml` is retained as a historical reference and does not run on the backup mirror.
- See `docs/repository-workflow.md` for clone setup, backup boundaries, container publishing/pull requirements, and the explicit fresh-SQL migration/catalog import sequence. The app does not apply migrations or import O'Neal data at startup; idempotent SQL scripts require UTF-8 BOM removal when piped to `sqlcmd`.

## Project Overview

CutList is a 1D bin packing optimization application that helps users optimize material cutting. It calculates efficient bin packing solutions to minimize waste when cutting stock materials into required parts.

The solution contains four application projects plus test projects:

| Project | Framework | Purpose |
|---------|-----------|---------|
| **CutList** | .NET 10.0 Windows Forms | Original desktop UI (MVP pattern) |
| **CutList.Core** | .NET 10.0 Class Library | Domain models and packing algorithms (platform-agnostic) |
| **CutList.Web** | .NET 10.0 Blazor Server | Web-based UI + REST API, EF Core + SQL Server |
| **CutList.Mcp** | .NET 10.0 Console (stdio) | MCP server exposing CutList.Web's REST API as tools for Claude |
| **CutList.Core.Tests** | .NET 10.0 xUnit | Core formatting/packing tests |
| **CutList.Web.Tests** | .NET 10.0 xUnit + bUnit | Web/REST/MCP/Blazor integration tests against a disposable SQL Server container |

**Key Dependencies**: Math-Expression-Evaluator (input parsing), Newtonsoft.Json (serialization), Entity Framework Core (data access), Bootstrap 5 + Bootstrap Icons (UI), ModelContextProtocol SDK (CutList.Mcp)

## Build Commands

```bash
# Build entire solution
dotnet build CutList.sln

# Build specific projects
dotnet build CutList/CutList.csproj
dotnet build CutList.Core/CutList.Core.csproj
dotnet build CutList.Web/CutList.Web.csproj
dotnet build CutList.Mcp/CutList.Mcp.csproj

# Run applications
dotnet run --project CutList/CutList.csproj        # WinForms
dotnet run --project CutList.Web/CutList.Web.csproj # Blazor + REST API (default http://localhost:5270)

# EF Core migrations (always apply immediately after creating)
dotnet ef migrations add <Name> --project CutList.Web
dotnet ef database update --project CutList.Web

# Tests (Linux: build/test projects individually; the WinForms project is Windows-only)
dotnet test CutList.Core.Tests/CutList.Core.Tests.csproj
dotnet test CutList.Web.Tests/CutList.Web.Tests.csproj   # needs a Docker daemon
python3 -B -m unittest discover -s tests -p 'test_*.py'

# Clean build
dotnet clean CutList.sln
```

### Container deployment

CutList.Web images are built from `CutList.Web/Dockerfile` with the repository root as the Docker context and published publicly to `ghcr.io/ajisaacs/cutlist`, as explicitly requested by the owner. The workflow uses the built-in `GITHUB_TOKEN` (contents read, packages write), checks public visibility before uploading, reads back both tags to verify matching manifests, and logs out before verifying anonymous pulls. It does not restart services, change deployment configuration, or apply database migrations. See `docs/repository-workflow.md` for pull commands and rollout boundaries.

### Publishing CutList.Mcp

CutList.Mcp is an stdio MCP server, not a hosted service. It talks to CutList.Web's REST API at `http://localhost:5270` by default; set `CUTLIST_API_URL` to an absolute HTTP(S) URL (e.g. `http://barge.lan:5270`) when connecting to the LAN deployment. Keep that unauthenticated API LAN-only. CutList.Web must be running for API-backed MCP tools to work.

## Architecture

### CutList.Core — Domain & Algorithms

**Key Domain Models**:
- **BinItem**: Item to be packed (label, length)
- **MultiBin**: Stock bin type with length, quantity (-1 = unlimited), priority
- **Bin**: Packed bin containing items, tracks remaining length
- **Tool**: Cutting tool with kerf/blade width

**Packing Engine**:
- `IPackingEngine` packs one stock length (`PackingRequest` -> `PackResult`); `MultiBinPacker(IPackingEngine)` (not itself an engine) runs that engine across stock types in priority order (then shortest first), then a downsize pass: each bar, least-used first, moves unchanged onto the shortest configured stock type that is shorter, still fits its parts by `CutFit` and has quantity left, **regardless of that type's priority** (priority decides packing order; the pass only saves material). Parts and bar count never change, each bar moves at most once, and same-length rows prefer the better priority. `PackResult.DownsizedBars` counts moved bars (Core-only; not surfaced in the UI or saved JSON). Because the web in-stock/to-be-purchased partition is derived from bar lengths, a moved bar is classified by its new length
- Built-in engines (`BuiltInPackingEngines.All`, the single catalog): `boundedlastbar` (default) runs `BoundedSearchEngine` then a separate 10,000-step relaxed last-bar pass; it only promotes a fully validated plan that uses fewer bars. `bounded` (`BoundedSearchEngine`) groups parts by length and searches cut patterns for fewer bars (`CutDemand`, `CutPatterns`, `MinBarsSearch`, `MaxFillSearch`) from the First Fit plan, with 1,000,000 steps per stock length, at most 200 distinct lengths and 1,000 bars. It is not guaranteed optimal; when the budget or structural limits stop it before improvement, it reports `Bounded Search (First Fit fallback)` while retaining the `bounded` id. The last-bar variant preserves fallback provenance. `firstfit` fills and improves each bar before opening another, and `bestfit` places each part in the tightest fitting bar. Both old ids `exhaustive` and `lastbar` are retired without aliases; saved plans retain their stored display names and reoptimization uses the current default.
- `PackingEngineCatalog` (`IPackingEngineCatalog`) resolves ids case-insensitively, treats null/blank as the default, creates a fresh engine per run, and rejects unknown ids with `UnknownPackingEngineException` (message lists valid ids). Callers never reference concrete engine classes
- **Adding an engine**: implement `IPackingEngine` and add one `PackingEngineRegistration` to `BuiltInPackingEngines.All`. `CutList.Core.Tests/Nesting/EngineContractTests` then runs it through the shared contract (every part placed or reported as not placed, including same-named copies of a part, compared by reference; no overfilled bar, finite stock respected, `-1` = unlimited)
- **Fit rule** (`CutFit`): parts fit a bar when their cut length (lengths plus a kerf between consecutive parts; the last kerf may run off the end) exceeds the stock by at most `Tolerance.Epsilon` (0.00001", the same value as OpenNest), compared in whole billionths of an inch so every caller gets the same exact answer. `Bin` (full-bar clamp), First Fit (`FirstFitDecreasingStep`), Best Fit, the pattern search (`CutDemand` sizes/capacity in units; the L2 bound is exact integer arithmetic), the oracle tests and `EngineContractTests` all use it
- `PackingRequest.MaxBinCount`: negative values (e.g. `MultiBin` quantity `-1`) are normalized to unlimited (`int.MaxValue`)
- **Search benchmark**: `CutList.Core.Tests/Benchmarks/SearchBaselineBenchmark.cs` is opt-in (skipped unless `CUTLIST_SEARCH_BENCHMARK_DIR` is set). `docs/search-benchmark.md` has the command and the recorded baseline; rerun it in Release on the same seeds and budget before and after any search change

**Unit Handling**:
- `ArchUnits` — Converts feet/inches/fractions to decimal inches (accepts "12'", "6\"", "12 1/2\"", etc.)
- `FormatHelper` — Rounds ordinary length displays to the nearest 1/16 inch (or supplied positive denominator), midpoint away from zero, then reduces fractions; signs and whole-inch/feet carries are preserved.
- `ArchUnits.FormatFromInches` rounds before splitting feet/inches and includes `0-` for fractional remainders below one inch after feet.
- Internal calculations use inches; formatting is presentation-only. Parsing, stored lengths, kerf, and packing inputs are not quantized. `LengthInput` blur formats its last parsed value without reparsing display text or emitting another value callback.
- Tube-wall identity: Round Tube, Square Tube, and Rectangular Tube wall names and their opt-in `LengthInput` displays share an exact-decimal-or-fraction formatter. Exact multiples of 1/16 inch retain simplified fractions; other walls retain the full decimal with insignificant trailing zeros trimmed. Never infer gauge numbers, cast through double, or quantize the measurement. Overall dimensions and ordinary inputs keep ordinary length formatting; pipe/schedule naming is unchanged.

**Patterns**:
- `Result<T>` for standardized error handling (Success/Failure instead of exceptions)
- `IPackingEngineCatalog` for swappable algorithm implementations (see Packing Engine)
- Lower priority number = used first in bin selection

### CutList (WinForms) — Desktop UI

- MVP pattern: `MainForm` implements `IMainView`, `MainFormPresenter` orchestrates logic
- `Document` holds application state
- `CutListService` bridges UI models to core packing algorithms
- `DocumentService` handles JSON file persistence

### CutList.Web (Blazor Server) — Web UI + REST API

**Database**: SQL Server via Entity Framework Core (connection string: `DefaultConnection`)

**Service Registration** (Program.cs): All services registered as Scoped — MaterialService, StockItemService, JobService, CutListPackingService, ReportService, CatalogService. `IDbContextFactory<ApplicationDbContext>` is used (not a scoped `DbContext` directly) for Blazor Server circuit safety. `IPackingEngineCatalog` is a singleton built from `BuiltInPackingEngines.All` with the default from `Packing:DefaultEngine` (appsettings, `boundedlastbar`); an unknown configured id fails startup.

**REST API** (`Controllers/`): `JobsController`, `MaterialsController`, `StockItemsController`, `CuttingToolsController`, `PackingController`, `CatalogController` — Swagger/OpenAPI enabled in Development. This API is the integration surface `CutList.Mcp` calls into; the Blazor UI talks to the services directly and does not go through it. Packing engines: `GET /api/packing/engines` lists `{id, name, description, isDefault}`; `POST /api/jobs/{id}/pack` accepts an optional `Engine`; `POST /api/packing/optimize` accepts `Engine` (legacy alias `Strategy`). Both responses report the engine used, and an unknown id returns 400 listing the valid ids.

**Error handling**: `UseExceptionHandler("/Error", ...)` in non-Development environments routes to `Components/Pages/Error.razor`. `Controllers/JobMutationExceptionFilter` (registered globally in `AddControllers`) maps only the two job-domain conflicts to 409 `application/problem+json` (see Job locking below); all other exceptions are untouched.

**Table actions**: Every row-level action cell uses the shared `table-actions` class from `wwwroot/css/app.css`. It is an `inline-flex` non-wrapping control group, so Edit/Delete/Copy buttons remain side by side and do not increase table-row height.

**Job title**: The job-editor page uses the `job-title` class to keep long job names at a compact, readable heading size without changing the larger dashboard hero typography.

**Overview**: The root page uses `OverviewService` to show recently created jobs, headline planning counts, and the five stock configurations most frequently specified across job stock. The stock ranking is a planning-demand signal (distinct jobs configured for a material/length), not a count of on-hand inventory.

**Material list semantics**: The Results **Material List** contains all and only stock bars actually used in the saved/displayed cutting plan, catalog and custom alike. Derive rows only from each material result's `PackResult.Bins`, grouped by material identity and numeric length, ordered by material display and descending length; never add the legacy source partitions again or infer use from configured stock quantities. `Total Bars Used` is the sum of those rows. This is neither on-hand inventory nor a purchasing recommendation. Unplaced parts retain their warning even when no bars were used. Screen and print share these rows.

### CutList.Mcp — MCP Server

Stdio-transport MCP server (`ModelContextProtocol` SDK) exposing CutList.Web's REST API as tools for Claude Code. Registers tools via `WithToolsFromAssembly`; logging is disabled entirely so it doesn't interfere with the stdio transport.

- `ApiClient.cs` — typed `HttpClient` wrapper for CutList.Web's REST API (`BaseAddress` set by `CUTLIST_API_URL`, default `http://localhost:5270`). Job mutations use `EnsureJobSuccessAsync`: a `job_locked`/`job_changed` problem response becomes an `HttpRequestException` with the server's detail and 409 status; other failures keep the generic status error. Duplicate material/stock 409s still raise `ApiConflictException`.
- `JobTools.cs` — job CRUD, parts/stock, optimization (`OptimizeJob`), cutting tools. `list_jobs`/`get_job` expose `IsLocked`/`LockedAt`; mutation tools return `Success = false` with the lock explanation; `add_job_parts` stops at the first job conflict and reports how many parts were really added. `optimize_job` is a non-persisting preview (works on locked jobs). There is deliberately no lock/unlock tool and no automatic retry. `optimize_job` accepts an optional `engine` id and reports `EngineId`/`EngineName`; `list_packing_engines` returns the server's engine list (`GET /api/packing/engines`).
- `InventoryTools.cs` — materials, stock items (`add_stock`, etc.)
- `CutListTools.cs` — `create_cutlist` / `create_cutlist_report`: pack in-process with CutList.Core's built-in engine catalog (optional `strategy` = engine id; default is the built-in default, not CutList.Web's `Packing:DefaultEngine`; unknown ids return an error listing valid ids; results report `EngineId` and `EngineName`, which notes a fallback), plus shared conversion helpers
- `Models.cs` — shared DTOs distinct from CutList.Web's own DTOs (kept intentionally thin for MCP tool responses)

## CutList.Web Entities

### Material
- `Shape` (MaterialShape enum): Round Bar, Round Tube, Flat Bar, Square Bar, Square Tube, Rectangular Tube, Angle, Channel, I-Beam, Pipe
- `Type` (MaterialType enum): Steel, Aluminum, Stainless, Brass, Copper
- `Grade` (string?), `Size` (string), `Description` (string?), `IsActive` (bool), `SortOrder` (int)
- **DisplayName**: "{Shape} - {Size}", with the metal added unless it is steel: "Angle - 2\" x 2\" x 1/8\" (Aluminum)". `SizeLabel` is the size part, used by the job pickers.
- **Identity**: imports and duplicate checks match shape + type + size, so one size in two metals is two materials. Structural channels are named by depth and weight ("C6 x 8.2 lb/ft") while their dimensions hold the real flange and web.
- **Relationships**: `Dimensions` (1:1 MaterialDimensions), `StockItems` (1:many), `JobParts` (1:many)

### MaterialDimensions (TPC Inheritance)
Abstract base with TPC (Table Per Concrete type) mapping — each shape gets its own standalone table (`DimAngle`, `DimChannel`, `DimFlatBar`, `DimIBeam`, `DimPipe`, `DimRectangularTube`, `DimRoundBar`, `DimRoundTube`, `DimSquareBar`, `DimSquareTube`) with no base table. Each table has its own `Id` (shared sequence) and `MaterialId` FK. Each generates its own `SizeString` and `SortOrder`.

### StockItem
- `MaterialId`, `LengthInches` (decimal), `IsActive`
- **Unique constraint**: (MaterialId, LengthInches)
- **Relationships**: `Material`
- No quantity tracking — a StockItem represents a length of material you can cut from, not a counted inventory record

### CuttingTool
- `Name`, `KerfInches` (decimal), `IsDefault` (bool), `IsActive`
- **Seeded**: Bandsaw (0.0625"), Chop Saw (0.125"), Cold Cut Saw (0.0625"), Hacksaw (0.0625")

### Job
- `JobNumber` (auto-generated "JOB-#####", unique), `Name`, `Customer`, `CuttingToolId`, `Notes`
- `LockedAt` (DateTime?, UTC) — set when materials ordered; `IsLocked` computed property. Configured as an EF **concurrency token** (metadata-only migration `JobLockedAtConcurrencyToken`), so job UPDATE/DELETE statements carry `WHERE LockedAt = <value read>`
- `OptimizationResultJson` (string?, nvarchar(max)) — serialized optimization results
- `OptimizedAt` (DateTime?) — when optimization was last run
- **Relationships**: `Parts` (1:many JobPart), `Stock` (1:many JobStock), `CuttingTool`

### JobPart
- `JobId`, `MaterialId`, `Name`, `LengthInches` (decimal), `Quantity` (int), `SortOrder`

### JobStock
- `JobId`, `MaterialId`, `StockItemId?`, `LengthInches`, `Quantity` (-1 = unlimited), `IsCustomLength`, `Priority` (lower = used first), `SortOrder`

## CutList.Web Services

### MaterialService
- CRUD with soft delete, dimension management (`CreateWithDimensionsAsync`, `UpdateWithDimensionsAsync`)
- Search by dimension (e.g., `SearchRoundBarByDiameterAsync`, `SearchAngleByLegAsync`) with tolerance
- `CreateDimensionsForShape(shape)` factory method

### StockItemService
- CRUD with soft delete

### JobService
- Job CRUD: `CreateAsync` (auto-generates JobNumber), `DuplicateAsync` (deep copy into a new unlocked job without saved results), `QuickCreateAsync`
- `UpdateAsync(job)` reloads the persisted job and copies only `Name`, `Customer`, `CuttingToolId`, `Notes` (never lock state, ids, timestamps, results, or child/navigation collections from the caller's object); clears optimization results
- Lock/Unlock: `LockAsync(id)` (idempotent; keeps the original lock time), `UnlockAsync(id)` (keeps the saved result) — the only lock transitions; neither invalidates results
- Parts: `AddPartAsync`, `UpdatePartAsync`, `DeletePartAsync`; Stock: `AddStockAsync`, `UpdateStockAsync`, `DeleteStockAsync` — load the stored child and its persisted owner, refuse to move a child to another job (`ArgumentException`), copy only editable scalars, and save the child together with the parent timestamp + result invalidation in one `SaveChanges`. Add methods copy the generated `Id`/`SortOrder` back to the caller's object
- Optimization: `SaveOptimizationResultAsync`, `ClearOptimizationResultAsync` (do not change `UpdatedAt`)
- Missing resources: add/update with a missing job or child throws `KeyNotFoundException`; delete/lock/unlock/save/clear of a missing row is a no-op (controllers return 404 before calling)
- Cutting tools: full CRUD with single-default enforcement

### CutListPackingService
- `PackAsync(parts, kerfInches, jobStock?, engineId?)` — runs optimization per material group with the requested engine (null = configured default); an unknown id throws `UnknownPackingEngineException` before any database work
- `Engines` / `DefaultEngine` expose the engine catalog for selection UIs
- Results record `EngineId`/`EngineName` (the name notes an engine fallback in any material group; `PackingEngineServiceTests` checks this with a fake engine that always falls back); `SavedOptimizationResult` persists them inside `OptimizationResultJson` (no schema change). Results saved before engine selection have no engine fields and load as First Fit, the only engine the job path used then. Plans saved under the retired id `advanced` (the same algorithm) keep their stored engine name; the Results-tab picker then starts on the configured default
- Retains legacy source partitions `InStockBins` (catalog-sourced job stock) and `ToBePurchasedBins` (custom-source stock) for saved/API compatibility. These are not true inventory/purchasing decisions. Both are already represented in canonical `PackResult.Bins`; the UI must not double-count them.
- `GetSummary(result)` — calculates total bins, pieces, waste, efficiency %
- `SerializeResult(result)` / `LoadSavedResult(json)` — JSON round-trip via DTO layer (`SavedOptimizationResult` etc.)

### ReportService
- `FormatLength(inches)`, `GroupItems(items)` for print report formatting

### CatalogService
- `ExportAsync()` — dumps cutting tools and materials (with dimensions + stock items) into a shape-grouped `CatalogData` DTO for bulk export/import tooling
- Backs `GET /api/catalog/export` and `POST /api/catalog/import`. Import identity is material shape plus stored `Size`, not stable ID or dimensions. Corrected seed labels are for fresh/disposable imports; re-importing renamed labels over an existing catalog can create duplicates and is not a repair. Inspect response `Errors` and read back exact IDs/values, even on HTTP 200. See `docs/material-size-repair.md`.

### MaterialSizeRepair (explicit operator invocation only)

- `tools/CutList.MaterialRepair` is a separate Linux-only CLI, not startup maintenance or an HTTP endpoint. Default dry-run requires an explicit environment-supplied connection and expected actual server/database identity; it never falls back to appsettings or runs migrations.
- It proposes only proven historical-generated labels for the three tube shapes and Channel, preserving custom/ambiguous/missing-dimension rows. Explicit reviewed-manifest apply and compare-and-swap rollback revalidate identity, dimensions, timestamps and SQL-collation name collisions under `SERIALIZABLE` transactions. Only material `Size` and documented `UpdatedAt` may change; job JSON, locks, references and measurements are untouched.
- Durable before-images precede writes. Follow `docs/material-size-repair.md` for exact commands, Linux artifact-path protections, reviewed manifests, named-production-target authorization, verified backup and post-write readback. Building/testing the tool does not authorize production application. Locked reports resolve live material labels by ID, so their displayed labels can change without saved-plan JSON changes.

## CutList.Web Pages

| Route | Page | Purpose |
|-------|------|---------|
| `/` | Home | Welcome page with feature cards and workflow guide |
| `/jobs` | Jobs/Index | Job list with pagination, lock icons, Quick Create, Duplicate, Delete |
| `/jobs/new` | Jobs/Edit | New job form (details only) |
| `/jobs/{Id}` | Jobs/Edit | Tabbed editor (Details, Parts, Stock, Results); locked jobs show banner + disable editing; Results tab has an engine picker (defaults to the saved plan's engine, else the configured default) and shows which engine produced the plan |
| `/materials` | Materials/Index | Material list with MaterialFilter, pagination |
| `/materials/new`, `/materials/{Id}` | Materials/Edit | Material + dimension form (varies by shape) |
| `/stock` | Stock/Index | Stock items with MaterialFilter, pagination |
| `/stock/new`, `/stock/{Id}` | Stock/Edit | Stock item form |
| `/tools` | Tools/Index | Cutting tools CRUD |
| `/Error` | Error | Unhandled exception page (registered via `UseExceptionHandler`) |

## Shared Components

| Component | Purpose |
|-----------|---------|
| `ConfirmDialog` | Modal confirmation for destructive actions (Show/Hide methods, OnConfirm callback) |
| `LengthInput` | Architectural unit input — parses "12'", "6\"", "12 1/2\""; reformats on blur; two-way binding via `Value` or `NullableValue` |
| `Pager` | Pagination with "Showing X-Y of Z", prev/next, smart page window with ellipsis |
| `MaterialFilter` | Reusable filter: Shape, Type, Grade dropdowns + search text; used on Materials, Stock pages |

## Key Patterns & Conventions

- **Nullable reference types enabled** — handle nulls explicitly
- **Soft deletes** — Materials, StockItems, CuttingTools use `IsActive` flag
- **Job locking** — `LockedAt` timestamp set via a manual Lock Job action (always available, regardless of whether the job needs purchases). **Enforcement lives in `JobService`**, not the UI: `UpdateAsync`, `DeleteAsync`, the six part/stock methods, `SaveOptimizationResultAsync` and `ClearOptimizationResultAsync` throw `JobLockedException` (`JobId`, persisted `LockedAt`) for a locked job, even for no-op requests and stale/forged caller objects. Allowed while locked: reads, printing, `DuplicateAsync`, `LockAsync`/`UnlockAsync`, `/api/jobs/{id}/pack` and `/api/packing/optimize` previews (they never persist), and global catalog/tool maintenance. Every guarded mutation reads the parent in its own context and forces the parent UPDATE (or DELETE) into the same save, so a lock committed between read and save fails the `LockedAt` concurrency check and rolls the whole save back; the service then re-reads and throws `JobLockedException`, or `JobMutationConflictException` if the job is not locked (e.g. deleted). Nothing is retried. Concurrent same-direction lock/unlock is idempotent; an unlock never overwrites a newer lock. This guards lock state only — it is not general optimistic versioning of unlocked edits, and separate sequential requests (e.g. batch adds) are not atomic as a group
- **Lock conflicts over HTTP** — 409 `application/problem+json` with `title`, `detail`, `code` (`job_locked` or `job_changed`), `jobId`, and for `job_locked` the persisted UTC `lockedAt`. 404/400 behavior is unchanged. `JobDto`/`JobDetailDto` responses include read-only `IsLocked` and `LockedAt`; request DTOs cannot set lock state
- **Lock conflicts in Blazor** — the Edit page disables/hides controls for locked jobs (presentation only) and routes every persisted change through `TryJobChangeAsync`: on a conflict it closes stale modals, reloads the persisted job and saved result, and shows `#job-conflict-alert`; row/import loops stop and report rows actually saved. `RunOptimization` publishes a new plan only after it is saved. The Jobs index disables Delete for locked rows (Copy stays available) and reports a delete rejected after the confirmation opened
- **Pagination** — All list pages use `Pager` with `pageSize = 25`
- **ConfirmDialog** — All destructive actions use the shared `ConfirmDialog` component
- **Material selection flow** — Shape dropdown -> Size dropdown -> Length input -> Quantity (conditional dropdowns)
- **Stock priority** — Lower number = used first; `-1` quantity = unlimited
- **Job stock** — Jobs must have stock explicitly configured (catalog-sourced `StockItem` rows or custom-length rows); there is no fallback to auto-discovered inventory. The job Stock workflow says `Catalog`/`From Catalog`, not `Inventory`; public API/MCP field names are unchanged.
- **Optimization persistence** — Results saved as JSON in `Job.OptimizationResultJson`, including the engine used; DTO layer (`SavedOptimizationResult` etc.) handles serialization since Core types use encapsulated collections; results auto-cleared when parts, stock, or cutting tool change
- **Job lock flow** — Optimize job -> review/print results -> Lock Job (manual action beside Print Report on the Results tab, available whether or not purchases are needed) -> job becomes read-only until Unlock
- **Printed reports** — The active renderer is the job Results markup plus `report.css`, not the unused `CutListReport.razor`. Reuse the job title; print optional nonblank customer, saved engine/fallback, Last optimized, full used-bar Material List, tool/kerf and safely encoded multiline notes. One browser `beforeprint` listener refreshes `<time data-print-timestamp>` on every attempt with local date/time and timezone plus ISO `dateTime`; `printWithTitle` restores the title after print/cancel. Printing a different tab is not automatically routed to Results.
- **Printed cut badges and pagination** — Print styles reserve a physical half-inch margin on every page with `@page` (without forcing a paper size) and cancel summary-row negative gutters so rules stay within the printable area. They force black cut text/dividers and preserve mixed-case material names and lowercase dimension `x`. Material lists and notes may span pages; individual material-summary and cut rows remain intact, with repeating table headers. Verify the actual PDF's text and drawing bounds as well as content; inner table padding is not a page margin. See `docs/qa/screenshot-readiness.md` for actual browser/PDF acceptance rather than relying on source tests alone.
- **Timestamps** — `CreatedAt` defaults to `GETUTCDATE()`; `UpdatedAt` set on modifications
- **Collections** — Encapsulated in Core; use `AsReadOnly()`, access via `Add*` methods
- **Priority system** — Lower priority bins used first in packing algorithm; the downsize pass may afterwards move a bar onto shorter, lower-priority stock
- **UI ↔ MCP split** — The Blazor UI calls services directly (in-process); CutList.Mcp and any other external integration go through the REST API in `Controllers/`. Keep both paths in sync when changing service method signatures used by controllers.

## Catalog and screenshot QA workflows

- Use the catalog REST endpoints for fresh disposable imports/exports of `CutList.Web/Data/SeedData/oneals-catalog.json`; the previously documented `scripts/ExportData` project does not exist in this checkout.
- `docs/qa/screenshot-readiness.md` defines synthetic-data screen/PDF checks, explicit loopback-only disposable SQL/app setup, real print/cancel checks, evidence and targeted cleanup. Python print-lifecycle regressions execute the actual App script with Node. Never redirect failing test fixtures to a development or production database.
- Serialize shared-checkout .NET builds/tests with `flock --close -w 180 <scratch-lock> dotnet ...` so persistent MSBuild nodes cannot inherit the lock descriptor. Production repair, deployment and README image publication remain separately authorized follow-on work.

## Key Files

| File | Purpose |
|------|---------|
| `CutList.Core/Nesting/FirstFitEngine.cs` | Default 1D bin packing algorithm (first-fit decreasing) |
| `CutList.Core/Nesting/MultiBinPacker.cs` | Multi-bin type orchestration |
| `CutList.Core/Nesting/BuiltInPackingEngines.cs` | The list of selectable packing engines |
| `CutList.Core/Nesting/PackingEngineCatalog.cs` | Engine id resolution and creation |
| `CutList.Core/Formatting/ArchUnits.cs` | Architectural unit parsing/conversion |
| `CutList.Core/Formatting/FormatHelper.cs` | Display formatting |
| `CutList.Web/Data/ApplicationDbContext.cs` | EF Core context with all DbSets and configuration |
| `CutList.Web/Services/JobService.cs` | Job orchestration (CRUD, parts, stock, tools, lock/unlock) and lock enforcement |
| `CutList.Web/Controllers/JobMutationExceptionFilter.cs` | Maps `JobLockedException`/`JobMutationConflictException` to 409 problem responses |
| `CutList.Web.Tests/Infrastructure/` | Testcontainers SQL Server fixture (real migrations, never the production DB), `WebApplicationFactory` host, whole-DB `JobSnapshot`, `MutationSaveGate` (deterministic lock-before-save races), `SqlCommandRecorder` (SQL capture / rollback fault injection) |
| `CutList.Web/Services/CutListPackingService.cs` | Bridges web entities to Core packing engine |
| `CutList.Web/Components/Pages/Jobs/Edit.razor` | Job editor (tabbed: Details, Parts, Stock, Results) |
| `CutList.Mcp/ApiClient.cs` | HTTP client the MCP server uses to call CutList.Web's REST API |
| `CutList.Mcp/Program.cs` | MCP server entrypoint (stdio transport, tool registration) |
| `CutList/Presenters/MainFormPresenter.cs` | WinForms business logic orchestrator |
