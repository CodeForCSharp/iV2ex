# iV2EX — Agent Guide

## Project
V2EX community client for Windows. WinUI 3 desktop app, single `.sln` project, target `net11.0-windows10.0.26100.0` (Windows SDK package `10.0.22621.38`), AOT-compiled (`PublishAot=true`).

## Build & Run
```bash
dotnet build iV2EX/iV2EX.csproj
dotnet run --project iV2EX/iV2EX.csproj
```
No test suite, no CI.

## Architecture
- **Entry**: `App.xaml.cs` — single-instance enforcement, creates `MainWindow`
- **Shell**: `MainWindow.xaml.cs` — title bar customization, cookie restore, initial navigation
- **Navigation**: Custom `PageStack` (`Util/PageStack.cs`). Use `PageStack.Next("Left","Right",typeof(X),param)` — never call `Frame.Navigate()` directly
- **Layout**: Two-panel responsive — `MainPage.LeftPaneContainer` (tabs: 首页/节点/我的) + `MainPage.RightFrame`. Switches between master-detail and single-page at `MainPage.WideBreakpoint` (860px)
- **Auth**: Cookie-based. Persisted via `ApplicationData.Current.LocalSettings["Cookies"]`, restored into `ApiClient.Handler.CookieContainer` on startup, and cleared via `ApiClient.ClearCookies()` on logout or invalidation

## Key directories
| Dir | Purpose |
|-----|---------|
| `Views/` | XAML pages loaded into RightFrame |
| `Fragments/` | Sub-views embedded in MainPage left pane (`CollectedTopicsFragment`, `NodesFragment`, `UserInfoFragment`) |
| `Controls/` | Reusable custom controls (`AvatarImage`, `HtmlRenderer`, `HtmlTextBlock`, `ToastTips`, `WrapPanel`) |
| `Model/` | Plain data objects (`TopicModel`, `ReplyModel`, `MemberModel`, `NodeModel`, `BrowseHistoryItem`, etc.) |
| `GetData/` | `ApiClient` (HTTP to v2ex.com) + `DomParse` (AngleSharp HTML scraping) |
| `TupleModel/` | Generic `PagesBaseModel<T>` for paginated results |
| `Util/` | `PageStack`, `IncrementalLoadingCollection`, `AsyncHelper`, `BrowseHistoryStore`, `GetBitmapFromUrl`, `Converter` |
| `Generated Files/CsWinRT/` | Auto-generated WinRT projections — do not edit |

## Key gotchas
- **PublishAot=true** — reflection/`dynamic` in new code will fail at runtime unless annotated with `DynamicallyAccessedMembers`; use `System.Text.Json` source generation (`JsonSerializerContext`) for JSON
- **Async helpers** — use standard `async`/`await` event handlers and `Util/AsyncHelper` (`RetryAsync` with backoff, `Debounce`) rather than Rx.NET
- **PageStack.Back()** uses static `MainPage.RightPart` and `MainPage.Instance?.SyncPaneVisibility()` — those are set in `MainPage` constructor, be aware when changing navigation
- **Cookies** are stored as a semicolon-separated string in LocalSettings; V2EX login flow requires scraping `once` tokens from signin page HTML
- The project was fully migrated to WinUI 3 — no UWP dependencies remain

## Dependencies
- **AngleSharp** — HTML parsing (V2EX has no REST API for most content, uses HTML scraping)
- **System.Text.Json (source-generated)** — AOT-safe JSON for `/api/nodes/all.json` and local browse history
- **Microsoft.WindowsAppSDK** — WinUI 3 runtime
- **Microsoft.Windows.CsWinRT** — WinRT interop codegen
- **Microsoft.Windows.Compatibility** — Windows compatibility APIs
