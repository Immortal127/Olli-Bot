# OlliBot contributor guide

OlliBot is a C# Discord bot hosted as a .NET worker or Windows service. It handles general and moderation commands, saves a guild-specific message library, ranks custom emotes from message history and sends Humble Bundle alerts to users and channels.

## Repository structure and dependency rules

All five projects in `OlliBot.sln` target `net9.0` with nullable reference types and implicit usings enabled. Keep project references in the following directions.

| Project | Direct project dependencies | Responsibility |
| --- | --- | --- |
| `OlliBot.Domain` | None | Mutable entities in `Entities` and persisted enum values in `Enums`. Keep this layer independent of frameworks. |
| `OlliBot.Application` | Domain | Use cases, business rules, request and result records, repository and scanner interfaces. Organised by `Messages`, `EmoteRanking` and `HumbleBundle`. |
| `OlliBot.Infrastructure` | Application, Domain | EF Core SQLite persistence, migrations and Playwright storefront scraping. |
| `OlliBot.Bot` | Application, Domain, Infrastructure | Host and DI composition, Discord interactions, gateway events, Discord adapters, Quartz jobs and presentation. |
| `OlliBot.Tests` | Bot | Unit tests with access to the other projects through transitive references. |

Application MUST stay independent of Discord.Net, EF Core, Playwright and Quartz. Put the interface needed by a use case in Application. Implement Discord-specific operations in Bot and database or storefront operations in Infrastructure. Compose them in Bot. Keep reusable decisions in handlers and Discord payloads, permissions and responses at the interaction boundary.

## Development environment and commands

Run these PowerShell commands from the repository root. CI uses Windows and the .NET 9 SDK (`9.0.x`). There is no `global.json`. A newer SDK can build the solution with the .NET 9 targeting packs and runtime available. Check the project files before changing versions. Key dependencies are Discord.Net 3.20.1, MediatR 13.1.0, EF Core SQLite 9.0.18, Quartz 3.19.1, Microsoft.Playwright 1.56.0 and Serilog 4.3.0.

```powershell
dotnet restore OlliBot.sln
dotnet build OlliBot.sln -c Release --no-restore
dotnet test OlliBot.sln -c Release --no-build
```

Verified with SDK 11.0.101 and runtime 9.0.23 using the local NuGet cache. The restore used `--source "$env:USERPROFILE\.nuget\packages" -p:NuGetAudit=false` and the build used `-p:UseSharedCompilation=false`. The Release build and all 12 active tests passed. CI uses an implicit restore during build. No repository formatter, style configuration or separate lint step is configured. Review compiler warnings and match nearby code.

### Local execution and configuration

The Generic Host reads `OlliBot.Bot/appsettings.json`, environment-specific overrides, Development user secrets, environment variables and command-line arguments. The profile in `OlliBot.Bot/Properties/launchSettings.json` sets `DOTNET_ENVIRONMENT=Development`. Development uses relative paths for `TestDatabase.db` and `Logs`. Base settings point to the installed Windows service directory. Check the effective database path before startup because the host applies migrations automatically.

- Supply `Discord:BotToken` through Development user secrets or `Discord__BotToken` in the process environment. The Bot project has a user secrets ID. The optional MediatR key uses the exact spelling `MediatR:LicenceKey`. Keep credentials out of tracked files, logs, test fixtures and published artifacts.
- Check `OwnerID` for alerts and `MainServer` for server-specific behaviour. The socket requests guilds, guild messages, DMs and privileged guild members. Enable the corresponding privileged intent in the Discord developer portal. The current configuration omits `MessageContent`. Verify content availability when changing message reactions, library imports or emote scans.
- Humble Bundle scans require the matching Playwright Chromium browser accessible to the account running the process. A developer's browser cache is separate from the Windows service account's cache.

The local run command follows the launch profile and was not executed during the review. Use a test bot and isolated database. Startup connects to Discord, registers commands globally and starts scheduled jobs.

```powershell
dotnet run --project OlliBot.Bot --launch-profile OlliBot.Bot
```

## Startup, dependency injection and lifecycle

- `OlliBot.Bot/Program.cs` bootstraps Serilog, scans the Application and Bot marker assemblies for MediatR handlers, registers services and builds the host. It awaits `DatabaseInitializer` in a disposable async scope before `RunAsync`. It handles EF tooling's `HostAbortedException` separately and flushes logs on exit. The obsolete `AddApplication` extension registers nothing. Use assembly discovery for new handlers.
- `OlliBot.Bot/DependencyInjection.cs` registers the socket client, its `IDiscordClient` alias, interaction service, event listener, Discord logging and keyed semaphore as singletons. The message mapper, emote scanner and subscriber validator are transient. `OlliBot.Infrastructure/DependencyInjection.cs` registers the context, repositories and initializer as scoped and the Humble scanner as transient. MediatR handlers are transient.
- `OlliBot.Bot/BotHostedService.cs` subscribes before login, starts the socket and waits for cancellation. Shutdown stops and logs out the client, detaches callbacks and stops the background service. Pair each subscription with removal from the same event. The current command callback uses `InteractionExecuted` on subscription and `SlashCommandExecuted` on removal.
- `OlliBot.Bot/DiscordEventListener.cs` publishes MediatR notifications for gateway events. `OlliBot.Bot/Notifications/Handlers/ClientReadyHandler.cs` discovers entry-assembly modules and registers globally on Ready. `OlliBot.Bot/Notifications/Handlers/ExecuteCommandHandler.cs` creates the socket context and dispatches interactions with `RunMode.Async`. Consider repeat Ready events when changing registration.
- Singletons MUST NOT capture scoped services. Own and dispose scopes after all work using them completes. The listener's current publisher getter creates a scope without disposing it. Account for asynchronous command execution when changing scope ownership. Keep the shared Discord client host-owned.

## Coding conventions and feature workflow

Use file-scoped namespaces matching the project and feature folders, PascalCase types and members, `I`-prefixed interfaces and camelCase parameters and locals. Prefer primary constructor injection for handlers and services. Use positional records for requests and results, mutable classes for entities and explicit nullability for optional values. Use `Async` for new async service methods and retain framework entry points such as `Handle` and `Execute`.

1. For a new use case, follow `OlliBot.Application/Messages/AddMessage`. Create a feature folder containing a `Command` for a write or a `Query` for a read, a typed `Result` and an `IRequestHandler<TRequest, TResult>`. The request implements `IRequest<TResult>`. Inject the required interfaces and return an explicit outcome for expected failures.
2. Add a Discord entry point under `OlliBot.Bot/Modules` using `InteractionModuleBase<SocketInteractionContext>` and the appropriate command, modal or component attributes. Use `ISender.Send` for application use cases. Simple presentation and Discord-only actions can stay in the module. For a gateway event, add a notification and handler under `OlliBot.Bot/Notifications` and wire the listener and hosted service.
3. Check context and permissions before accessing guild data. `RequireDmOrGuildPermissionAttribute` allows DMs and checks the specified guild permission in servers. Preserve command groups, component IDs and matching wildcard handlers. Acknowledge slow interactions early with a response or defer, then use the appropriate follow-up, edit or channel message. Preserve intended visibility and mention behaviour.
4. Register new adapters in the owning project's DI extension. Extend the relevant repository interface and implementation together. For a scheduled entry point, reuse the application request and register the job and trigger as described below. Add focused tests for the changed behaviour.

### Feature-specific constraints

- **Message library** — Both slash and context-menu inputs use `OlliBot.Bot/Mappers/AddMessageCommandMapper.cs` to extract URLs, collect attachments and infer the type unless specified. The saving user is `AuthorId`, the quoted user is `MessageOriginId` and a manual quote has no `DiscordMessageId`. Scope reads and writes by guild. Update and delete require the saving user or an administrator. Calling a message uses an integer database ID or a title substring.
- **Moderation** — `OlliBot.Bot/Modules/ModerationSlashCommands.cs` separates messages at least 14 days old from bulk deletion. DMs allow deletion of the bot's own messages only.
- **Emote rankings** — `OlliBot.Bot/Services/EmoteCountScanner.cs` pages through text channels after each saved message ID in batches of 100. It skips the bot's messages and counts each active emote once per message across content and reactions. `OlliBot.Application/EmoteRanking/UpdateEmoteRanking/UpdateEmoteRankingHandler.cs` merges increments with stored totals and replaces the guild state. Reset requires administrator authorisation and removes checkpoints, so the next scan reads history again.
- **Humble Bundle** — `OlliBot.Infrastructure/HumbleBundle/HumbleBundleScanner.cs` opens headless Chromium per scan, limits concurrent detail pages using `HumbleBundleScannerMaxConcurrency` (default 4) and deduplicates items across tiers. Check selectors, countdowns and pound-denominated prices against representative pages. `OlliBot.Application/HumbleBundle/CheckForHumbleBundleUpdates/CheckForHumbleBundleUpdatesHandler.cs` compares URLs case-insensitively per type, removes missing bundles and saves new ones before delivery. Empty or partial scans affect that comparison. The latest query selects the greatest stored expiry date and fetches details again.
- **Subscriptions** — `OlliBot.Bot/Modules/HumbleBundle/HumbleBundleSlashCommands.cs` uses the user ID in DMs and channel ID in guilds. Preserve the guild ID and optional channel role, reject administrator roles and check category selection changes. `OlliBot.Bot/Modules/HumbleBundle/HumbleBundleUpdateJob.cs` sends alerts using Components V2. Check the matching component handlers when changing notification buttons. For stale-channel cleanup, verify that a missing channel and a valid channel with multiple subscriptions produce the expected deletions and recipients.

## Data access and migrations

The required `ConnectionStrings:DefaultConnection` selects SQLite. Add entity sets in `OlliBot.Infrastructure/Data/OlliBotDbContext.cs` and fluent mappings under `OlliBot.Infrastructure/Data/Configurations`. The context discovers `IEntityTypeConfiguration<T>` implementations automatically. Preserve numeric enum values and existing keys. `OlliBot.Infrastructure/Data/Configurations/MessageConfig.cs` maps attachment URLs to JSON text with a list value comparer and indexes guild and origin user. Follow the active mapping over outdated entity comments.

Repositories in `OlliBot.Infrastructure/Repositories` generally use `AsNoTracking` for read-only entities and save changes inside write methods. Set-based updates and deletes execute immediately. A sequence of repository calls can commit separately. `EmoteCountRepository.cs` saves counts and checkpoints together and clears both in an explicit transaction. The keys are guild plus emote and guild plus channel respectively. Never run parallel operations on one scoped context.

For schema changes, use `dotnet ef` with Infrastructure as the target and Bot as the startup project. Prefer tooling matching EF Core 9. The following read-only checks were verified with `dotnet-ef` 10.0.9 after the Release build. The list showed `InitialCreate` and `CreateHumbleBundleTables` and the model matched the snapshot.

```powershell
$env:DOTNET_ENVIRONMENT = 'Development'
dotnet ef migrations list --project OlliBot.Infrastructure --startup-project OlliBot.Bot --context OlliBotDbContext --configuration Release --no-build --no-connect
dotnet ef migrations has-pending-model-changes --project OlliBot.Infrastructure --startup-project OlliBot.Bot --context OlliBotDbContext --configuration Release --no-build
```

To scaffold a migration, replace `DescribeChange` with a descriptive name. This command follows the existing layout and was not executed during the review.

```powershell
dotnet ef migrations add DescribeChange --project OlliBot.Infrastructure --startup-project OlliBot.Bot --context OlliBotDbContext --output-dir Data/Migrations
```

Review `Up`, `Down`, the designer and model snapshot in `OlliBot.Infrastructure/Data/Migrations`. Check fresh creation and upgrade on disposable SQLite data. `OlliBot.Infrastructure/Data/DatabaseInitializer.cs` calls `MigrateAsync` during normal startup.

## Scheduling, concurrency and error handling

- Register scoped Quartz `IJob` implementations in `OlliBot.Bot/DependencyInjection.cs` with distinct job and trigger identities. Add `Scheduling:<name>:Cron` and `TimeZone` to both settings files. The scheduler validates cron expressions, uses an in-memory store, fires once on a misfire and waits for jobs on shutdown.
- Base schedules use Europe/London time. Bundles run at 06:00 and 18:00, ranking updates on Mondays at 03:30 and clears on the first Monday at 03:00. Development schedules all three at 23:00 daily. Quartz starts independently of Discord Ready.
- `[DisallowConcurrentExecution]` serialises executions of the same job key. The disposable keyed lease in `OlliBot.Bot/Modules/EmoteRanking/EmoteRankingSlashCommands.cs` protects manual scans per guild only. Separate jobs and manual clears can overlap. Refer to `risk-register.md` for conditional risks and revisit criteria.
- Await asynchronous work and propagate available cancellation tokens through MediatR, EF and Discord `RequestOptions.CancelToken`. Use `IJobExecutionContext.CancellationToken` in jobs. Preserve cancellation when handling failures. The current Playwright scanner accepts a token but does not observe it during navigation or semaphore waits.
- Use typed `ILogger<T>` with structured placeholders, useful IDs and the exception object. Serilog writes to console and daily files. Error and critical events also reach the owner's DM through `OlliBot.Bot/DiscordAlertSink.cs`. Keep sensitive input out of logs. Check failure results explicitly. The bundle job logs individual delivery failures and continues, but propagates cancellation and wraps scan exceptions in `JobExecutionException`.

## Testing and validation

Use xUnit v3 3.2.2 and NSubstitute 5.3.0. Follow `OlliBot.Tests/HelperTests.cs` for parameterised `[Theory]` cases and `OlliBot.Tests/HumbleBundle/AddHumbleBundleSubscriberHandlerTests.cs` for a handler `[Fact]` with substituted dependencies. Name tests for the operation, condition and expected outcome. Pass `TestContext.Current.CancellationToken` to async handlers.

The active suite covers URL detection and duplicate subscriber rejection. There is no integration suite. `OlliBot.Tests/MessageFactoryTests.cs` and `OlliBot.Bot/Modules/ConfigCommands.cs` are excluded from compilation. Use the current mapper and Discord.Net modules for new work. For changes beyond unit coverage, verify the affected path with isolated data or a test bot where available. Exercise guild isolation, permission failures, repeated scans, subscription changes or shutdown as relevant.

## CI and Windows deployment

`.github/workflows/ci.yml` builds and tests Release on pull requests targeting `main` or `dev`. After tests pass, main PRs build the installer automatically. For dev, adding the `run-ci` label triggers the installer on that event. `.github/workflows/cleanup-installers.yml` retains the five newest unexpired `OlliBot-win-x64` artifacts after installer runs or manual dispatch.

The workflow publishes a self-contained `win-x64` bot to `artifacts/publish` and compiles `installer/OlliBot.iss` with Inno Setup 6. Setup preserves the existing base settings and excludes environment settings, databases and browsers. `installer/Service.ps1` registers a new automatic service or restarts an existing service only if setup stopped it. Check the 60-second stop window when changing job shutdown. Keep installer and workflow paths aligned.

## Agent working principles

- Understand the existing implementation first. Inspect callers, dependencies and tests before changing shared code.
- Preserve architectural boundaries and existing behaviour unless the task explicitly changes it. Keep edits focused and avoid unrelated refactoring.
- Prefer simple, maintainable solutions proportionate to the task. Avoid unnecessary abstractions, premature optimisation and speculative defensive programming.
- Justify new dependencies and check framework and package compatibility before using new APIs. Use WinGet for Windows package management.
- Build and run relevant tests where possible. Report assumptions, limitations and actual validation results. Claim success only for checks you performed.
- Do not commit, push or merge unless explicitly requested.
