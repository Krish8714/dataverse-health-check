# Dataverse Health Check for XrmToolBox

*The XrmToolBox version of [Dataverse Health Check](../README.md). The Python script and the in-browser web resource cover other checks; this tool adds a desktop UI, assembly scanning and alternate-key checks.*

A free, **read-only** XrmToolBox tool that scans a Dataverse / Dynamics 365 environment for five problems that quietly slow down saves, break integrations and make releases risky. One click gives you a health score, every finding with the reason it matters, how to fix it, and a CSV you can hand to the team.

![Dataverse Health Check in XrmToolBox](assets/screenshot.png)

## What it checks

| Check | What it finds | Why it matters |
|---|---|---|
| **Filtering attributes** | Update steps with no filtering attributes (High if synchronous, Medium if asynchronous), and steps filtering on more than 25 columns (Low). | A step with no filter runs on every save of the table, even when nothing it cares about changed. Synchronous ones make every user wait; asynchronous ones flood the system job queue. |
| **Synchronous external calls** | Synchronous webhooks / Service Bus / Event Hub steps (High). Synchronous plugin steps whose assembly uses `HttpClient`, `WebClient`, `WebRequest`, `HttpWebRequest`, `RestClient`, `SmtpClient`, `TcpClient` or `SqlConnection` (Medium). Plugin packages are unzipped and scanned too. | A synchronous call to another system holds the user's save and the database transaction open. When that system is slow or down, saves time out or fail. |
| **Alternate keys** | Keys whose index failed to build (High) or is still building (Info). Custom text or number columns that look like IDs from another system (`new_erpcustomerid`, `cr123_legacyid`, `new_sapcustomernumber`, `new_extid`…) with no alternate key (Medium). | A failed key silently breaks every upsert that uses it. An external ID without a key forces integrations to read before every write and lets duplicates in. |
| **Unmanaged customizations** | Unmanaged solutions with their component counts, and *your* unmanaged tables, columns, web resources, plugin assemblies and steps, plus forms, views, model-driven apps, security roles and processes. | In test or production, unmanaged changes sit on top of every managed layer, hide what is really deployed, and get in the way of upgrades. In dev they are normal, so tick **Production environment** only when you scan test or production: then they count as Medium, otherwise they are listed as Info. |
| **Integration health** | For *your* asynchronous plugins and endpoint steps: system jobs that failed in the last 7 days (High for webhooks / Service Bus / Event Hub / Event Grid, Medium for plugins), jobs waiting to retry after an error (Medium) and jobs queued or running for over an hour (Medium). Webhook URLs with a key in the query string, such as `?code=` (Medium). Endpoints that no enabled step uses (Low). | A failed asynchronous call doesn't show the user an error: the change simply never reaches the other system. Failed jobs can't be resumed, so each one needs a replay. A key inside a URL can be copied by anyone who can read endpoint registrations. |

**Health score** = 100 − 15 per High − 7 per Medium − 2 per Low (never below 0), the same scoring as the Python and in-browser versions. Info rows don't count; tick *Show info rows* to see them.

**Only your components are reported.** The tool works out your publisher prefixes (every publisher that isn't Microsoft's, e.g. `lh`, `new`, `cr09d`) and skips assemblies signed with Microsoft's key, so the thousands of built-in steps, tables and web resources Microsoft ships don't flood the report. The prefixes it found are shown next to the score.

## Is it safe to run in production?

Yes. The tool only reads: it never creates, updates or deletes anything. It's tested against a fake Dataverse service that throws on any write call. Run it as a **System Customizer** or **System Administrator**; with fewer privileges some areas are skipped and shown as "Not checked" instead of failing the whole scan.

## Install

1. In XrmToolBox, open **Tool Library**, search for **Dataverse Health Check** and install.
2. Connect to an environment, open the tool, click **Run health check**.

**Manual install:** download `DataverseHealthCheck.dll` from the latest [release](https://github.com/Krish8714/Dataverse-Health-Check/releases), close XrmToolBox, copy the file to `%AppData%\MscrmTools\XrmToolBox\Plugins`, unblock it (right-click → Properties → Unblock) and start XrmToolBox again.

## Limitations, honestly

- **"Synchronous external calls" for plugins is a signal, not proof.** It shows that the assembly *can* make network calls, not that a particular step does. Review the code of each flagged step.
- Assemblies stored on disk (on-premises) can't be read and are listed as "not inspected".
- The external-ID check goes by column names, so it can miss IDs with unusual names.
- "Unmanaged customizations" reports components created directly in the environment and unmanaged solutions. It doesn't yet detect unmanaged edits layered on top of *managed* components (the Active layer); use **Solution layers** in the maker portal for that.
- **Integration health reads system jobs, not your other system.** It sees asynchronous failures only. A synchronous webhook that fails returns the error to the user instead and leaves no system job, and messages that reached Service Bus but failed later are in the queue's dead-letter queue, not in Dataverse. At most 5,000 open or recently failed jobs are read; the report says when there were more. Endpoint secrets are never read, and only the host name of an endpoint is shown.
- The tool can't tell whether an environment is production. Run it where you want the answer.

## Building

- **Windows** (from this `xrmtoolbox` folder): `dotnet build src/DataverseHealthCheck -c Release` compiles against the real `XrmToolBoxPackage` from NuGet. `dotnet run --project tests/HealthCheck.Tests` runs the tests.
- **Linux, offline:** `./build-linux.sh` builds against Mono's .NET Framework 4.8 reference assemblies, the Dataverse SDK DLLs in `lib/`, and `stub/`, a compile-time copy of the XrmToolBox API signatures the tool uses. The stub is never shipped.
- CI (GitHub Actions, Windows) builds against the real package, runs the tests, and produces the DLL and the NuGet package on every push.

Tests cover every rule, the CSV export, and the assembly scanner on real compiled DLLs (`tests/fixtures`, built from the `.cs` files next to them). `tests/ReaderHarness` runs the full reader against a fake Dataverse under Mono.

## Feedback

Found a false positive, or want another check? [Open an issue](https://github.com/Krish8714/Dataverse-Health-Check/issues).

Built by [Karthik Ithakota](https://www.linkedin.com/in/karthik-ithakota-5a1188149/), Dynamics 365 and Power Platform Solution Architect, author of the [Dataverse Plugins and Azure Functions series](https://krish8714.github.io/series/) · [DATRIS Labs](https://datris.tech).

MIT licensed (see [LICENSE](../LICENSE)).
