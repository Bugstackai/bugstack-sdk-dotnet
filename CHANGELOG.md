# Changelog

## 1.0.0

First release.

- `Bugstack`: `BugstackSdk.Init`, `CaptureException` (with an optional request:
  route template, method, status), `Flush`, `Close`; exceptions nothing caught;
  `BeforeSend`; dedup of the same error for a minute; a bounded queue; retries
  on 5xx, 429 and network errors. No dependencies; .NET Standard 2.0 and .NET 8.
- `Bugstack.AspNetCore`: `AddBugstack()` (configured from the `Bugstack`
  section) and `UseBugstack()`; reports a request that ends in a 5xx with the
  matched route template, and never one the application answered with a 4xx.

Replaces the unreleased 0.1.0 work (`BugStack`), which is kept in this
repository's history.
