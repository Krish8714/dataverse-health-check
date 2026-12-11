New check: **Integration health**.

- Failed system jobs in the last 7 days for your webhooks, Service Bus, Event Hub and Event Grid steps (High) and asynchronous plugins (Medium), with the count, the time of the latest failure and its error.
- Jobs waiting to retry after an error, and jobs queued or running for more than an hour.
- Webhook URLs with a key inside them (for example `?code=`). Only the host is shown in the report; the key never is.
- Endpoints that no enabled step uses.
- Read-only like every other check: endpoint secrets are never requested, and at most 5,000 jobs are read.

First release on NuGet, so the tool can be listed in the XrmToolBox Tool Library.

- When nothing needs fixing, the tool now says so and tells you how many info rows are hidden, instead of showing an empty grid.

Fixes from the first real-environment test (LoanHub Lab).

- Only your components are reported: the tool now reads your publisher prefixes and skips Microsoft-signed assemblies, the same way the Python version does. Before, Microsoft's built-in plugin steps (30,000+ in a real environment), web resources and tables such as `agentmemory` were counted.
- New **Production environment** option: unmanaged customizations count against the score only when you scan test or production. In dev they are listed as Info.
- Your prefixes are shown next to the score.

Install manually: copy `DataverseHealthCheck.dll` to `%AppData%\MscrmTools\XrmToolBox\Plugins` (replace the old one), unblock it, restart XrmToolBox.
