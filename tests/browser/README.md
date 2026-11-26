# Commercial review assignment browser validation

Run the frontend on an isolated URL, install Playwright in a temporary directory,
and run `commercial-review-assignment.mjs` with Node. Set `PORTAL_TEST_FRONTEND_URL`
(default `http://127.0.0.1:5173`) and, if Playwright is installed outside this
directory, `PORTAL_PLAYWRIGHT_MODULE` to its absolute `index.mjs` path.

The script opens the real Vue order detail and intercepts every API call with
synthetic accounts and orders. It never logs in to an operational backend or
sends email. Seven scenarios check empty/error/one/multiple candidates, cancel,
busy controls, reload, resend, changed eligibility and version conflict. Backend
authorization, persistence and outbox delivery are covered by integration tests.

The relational concurrency test uses an isolated PostgreSQL database:

```sh
PORTAL_TEST_POSTGRES_CONNECTION='Host=localhost;Database=isolated_review_test;Username=test;Password=test' \
  dotnet test tests/Portal.IntegrationTests/Portal.IntegrationTests.csproj --filter 'Category=Postgres'
```

This database must be disposable; the test creates its schema and fictitious data.
Without that variable, the relational test is explicitly skipped. The ordinary
suite runs with `--filter 'Category!=Postgres'`.

# Commercial reports browser validation

Run `numeric-separators.mjs` against an isolated loopback frontend (default
`http://127.0.0.1:5188`) for Colombian numeric formatting in real business forms.
It checks typing and replacement/paste, decimal comma, negative/zero/empty values,
caret and deletion around grouping dots, required validation, numeric JSON values
and unchanged identifiers in prepared/legacy monthly reports, RMFC and commercial/
production order fields. API data is fictitious and every request is intercepted;
remote HTTP resources are blocked. Set `PORTAL_NUMERIC_ARTIFACT_DIR` for screenshots
and the request/payload evidence in `result.json` (system temporary directory by
default). It uses the installed Playwright/browser settings below.

Run `monthly-remissions.mjs` against an isolated loopback frontend (default
`http://127.0.0.1:5187`) to validate the numbered monthly list and manual remissions.
It reuses the installed Playwright/browser, intercepts all API calls with fictitious
reports and blocks remote HTTP resources. It checks the ten required table fields,
empty/whitespace validation, cancel/close/Escape, retained input after a conflict,
one request on a rapid double click, prepared/legacy results and totals, approval
invalidation, reload, read-only permissions, red row presentation and 320–1440 px
layout. Set `PORTAL_REMISSIONS_ARTIFACT_DIR` for screenshots and `result.json`;
the default is a system temporary directory. Use the Playwright settings below.
This validates real Vue interaction and API request shape with a synthetic server;
backend persistence, concurrency and XLSX output require the integration tests.

Run `scalability-report-contracts.mjs` against an isolated loopback frontend
(default `http://127.0.0.1:5186`) for the current paginated API and durable-job
contracts. It rejects unhandled API routes and blocks remote HTTP resources;
all accounts, historical OPs, reports and files are fictitious. It checks remote
saved-report/register pagination and search, preparation recovery after reload,
compact workspaces and saves, snapshot candidate paging, retention of edits
after an error, export jobs/downloads, explicit cancellation, and RMFC at
1440/390/320 px without adding a download. This is UI/contract validation, not a
real backend, persistence test or capacity measurement.

Set `PORTAL_PLAYWRIGHT_MODULE` to Playwright's `index.mjs` (use a `file:///` URL
on Windows), `PORTAL_BROWSER_CHANNEL=chrome` when using installed Chrome,
`PORTAL_TEST_FRONTEND_URL`, and optionally `PORTAL_SCALABILITY_ARTIFACT_DIR`.
Screenshots and a JSON request/check summary go to that directory; by default
they use the system temporary directory rather than the repository. Do not run
this script against DEV or PROD. The older scripts below retain broader legacy
fixtures; they do not constitute a certificate of the new paging/job contracts.

Run `commercial-reports.mjs` with the same Playwright settings and an isolated
frontend URL (default `http://127.0.0.1:5178`). It uses synthetic data and checks
preparation, all three details, manual FACTURA, amount reconciliation, saving,
download with CSRF and mobile layout. `PORTAL_SCREENSHOT_DIR` optionally saves
desktop/mobile screenshots.

Run `commercial-report-pagination.mjs` with the same settings to check both
review sections with 23 synthetic records: five rows per page, compact page buttons, a page selector,
search/status filters, drafts retained across pages and sections, and a save
payload containing all records rather than only the visible page. It also
checks desktop/mobile layout, first/middle/last pages with 103 records,
seven-page controls with 35 records at 320/381/390px, and
optionally saves screenshots.

Run `commercial-report-download.mjs` with the same settings to check the download
step using 23 synthetic pending entries in each source: five-row pagination,
search, links to the correct editor and review page, drafts retained after a save
error, saved validation before export, permissions, an empty blocked report, an
export error and successful download. It checks desktop and 320/390px layouts
and optionally saves screenshots. All API responses are intercepted locally.

Run `commercial-report-record-editor.mjs` to check the record review tasks and
the ten-column Excel preview with synthetic records: five-row/detail pagination,
local edits including zero/blank values, explicit OP selection and confirmation,
full-report saves, continuity after regrouping/splitting/merging/exclusion,
save errors, permissions and desktop/320/390px layouts. It uses the same isolated
frontend/Playwright settings and never contacts an operational API.

Report migration and concurrency checks use `Category=PostgresReports` and
require a disposable database named exactly `portal_plan003_tests`. Never point
these tests at an operational database. Ordinary backend tests exclude both
Postgres categories. `ReportSourceSamplesTests` is a local, optional read-only
check using `PORTAL_REPORT_FIXTURE_DIR`; source workbooks are not committed.

`external-production.mjs` verifies the external supplier modal with intercepted
synthetic API responses: required destination/pedido, document applicability,
load/send errors, stable idempotency key, busy lock, uncertain retry acknowledgement,
focus restoration and 320/390px layouts. It also simulates the HTTP DEV origin
without crypto.randomUUID. Use PORTAL_EXTERNAL_SCREENSHOTS for optional evidence.
Backend external delivery tests use a simulated sender; PostgreSQL tests only allow
the disposable portal_external_tests database (PORTAL_TEST_EXTERNAL_POSTGRES_CONNECTION).
