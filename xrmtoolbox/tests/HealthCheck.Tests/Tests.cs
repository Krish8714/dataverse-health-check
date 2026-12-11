using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using DataverseHealthCheck;

static class Tests
{
    static int passed, failed;
    static void Is(bool ok, string name) { if (ok) passed++; else { failed++; Console.WriteLine("FAIL: " + name); } }

    static StepInfo Step(string msg, int mode, string filter = null, string asm = "Contoso.Plugins", string handler = "plugintype", Guid? asmId = null)
        => new StepInfo { Id = Guid.NewGuid(), Name = "Step " + msg, Message = msg, Table = "cr505_loan", Mode = mode, FilteringAttributes = filter, AssemblyName = asm, HandlerType = handler, HandlerName = asm + ".Handler", AssemblyId = asmId ?? Guid.Empty, EndpointKind = handler == "serviceendpoint" ? "webhook" : null };

    static int Main()
    {
        // 1. Filtering attributes
        var f = HealthRules.FilteringAttributes(new[] {
            Step("Update", 0), Step("Update", 1), Step("Create", 0), Step("Update", 0, "cr505_stage"),
            Step("Update", 0, null, "Microsoft.Dynamics.Sales"), Step("Update", 1, string.Join(",", Enumerable.Range(1, 30).Select(i => "c" + i)))
        });
        Is(f.Count == 3, "filtering: three findings");
        Is(f.Count(x => x.Severity == Severity.High) == 1, "filtering: sync without filter is High");
        Is(f.Count(x => x.Severity == Severity.Medium) == 1, "filtering: async without filter is Medium");
        Is(f.Count(x => x.Severity == Severity.Low) == 1, "filtering: 30 columns is Low");

        // 2. Synchronous external calls
        var calls = Guid.NewGuid(); var local = Guid.NewGuid(); var unread = Guid.NewGuid();
        var steps = new[] {
            Step("Update", 0, "x", "Hook", "serviceendpoint"), Step("Create", 1, null, "Hook2", "serviceendpoint"),
            Step("Create", 0, null, "Calls", "plugintype", calls), Step("Update", 0, "x", "Local", "plugintype", local),
            Step("Create", 0, null, "Unread", "plugintype", unread), Step("Delete", 0, null, "Unread", "plugintype", unread)
        };
        var scans = new[] {
            new AssemblyScanResult { AssemblyId = calls, AssemblyName = "Calls", Scanned = true, Evidence = new List<string> { "HttpClient" } },
            new AssemblyScanResult { AssemblyId = local, AssemblyName = "Local", Scanned = true },
            new AssemblyScanResult { AssemblyId = unread, AssemblyName = "Unread", Scanned = false }
        };
        var s = HealthRules.SyncExternalCalls(steps, scans);
        Is(s.Count(x => x.Severity == Severity.High) == 1, "sync: synchronous webhook is High, async one ignored");
        Is(s.Count(x => x.Severity == Severity.Medium && x.Detail.Contains("HttpClient")) == 1, "sync: plugin assembly using HttpClient is Medium");
        Is(s.Count(x => x.Severity == Severity.Info) == 1, "sync: unreadable assembly reported once");
        Is(!s.Any(x => x.Detail.Contains("Local")), "sync: local-only assembly not reported");

        // 3. Alternate keys
        Is(HealthRules.LooksLikeExternalId("new_externalid"), "id: new_externalid");
        Is(HealthRules.LooksLikeExternalId("cr505_legacyid"), "id: cr505_legacyid");
        Is(HealthRules.LooksLikeExternalId("new_sourcesystemid"), "id: new_sourcesystemid");
        Is(HealthRules.LooksLikeExternalId("new_sapcustomernumber"), "id: new_sapcustomernumber");
        Is(HealthRules.LooksLikeExternalId("new_erp_customer_id"), "id: new_erp_customer_id");
        Is(HealthRules.LooksLikeExternalId("new_extid"), "id: new_extid");
        Is(!HealthRules.LooksLikeExternalId("new_extensionid"), "id: new_extensionid is not");
        Is(!HealthRules.LooksLikeExternalId("new_name"), "id: new_name is not");
        Is(!HealthRules.LooksLikeExternalId("new_importbatch"), "id: new_importbatch is not");
        var tables = new[] {
            new TableInfo { LogicalName = "account", CustomColumns = { new ColumnInfo { Name = "new_erpcustomerid", Type = "String" }, new ColumnInfo { Name = "new_partnerid", Type = "Lookup" } } },
            new TableInfo { LogicalName = "cr505_loan", Keys = { new KeyInfo { Name = "cr505_loannumber_key", Columns = new[] { "cr505_externalid" }, Status = "Active" } },
                            CustomColumns = { new ColumnInfo { Name = "cr505_externalid", Type = "String" } } },
            new TableInfo { LogicalName = "contact", Keys = { new KeyInfo { Name = "new_k1", Columns = new[] { "new_a" }, Status = "Failed" }, new KeyInfo { Name = "new_k2", Columns = new[] { "new_b" }, Status = "Pending" }, new KeyInfo { Name = "msdyn_k3", Columns = new[] { "msdyn_c" }, Status = "Failed" } } },
            // Real false positive from the LoanHub lab: Microsoft's Copilot table, column with no prefix.
            new TableInfo { LogicalName = "agentmemory", CustomColumns = { new ColumnInfo { Name = "sourceid", Type = "String" } } },
            new TableInfo { LogicalName = "msdyn_ocsession", CustomColumns = { new ColumnInfo { Name = "msdyn_externalid", Type = "String" } } }
        };
        var prefixes = new[] { "new", "cr505" };
        var k = HealthRules.AlternateKeys(tables, prefixes);
        Is(k.Count(x => x.Severity == Severity.Medium && x.Component == "new_erpcustomerid") == 1, "keys: ERP id without key is Medium");
        Is(!k.Any(x => x.Component == "new_partnerid"), "keys: lookup column ignored");
        Is(!k.Any(x => x.Table == "cr505_loan"), "keys: keyed external id not reported");
        Is(k.Count(x => x.Severity == Severity.High && x.Component == "new_k1") == 1, "keys: failed index is High");
        Is(k.Count(x => x.Severity == Severity.Info && x.Component == "new_k2") == 1, "keys: pending index is Info");
        Is(!k.Any(x => x.Component == "msdyn_k3"), "keys: Microsoft key on a system table ignored");
        Is(!k.Any(x => x.Table == "agentmemory" || x.Table == "msdyn_ocsession"), "keys: Microsoft tables and unprefixed columns ignored (lab false positive)");
        Is(HealthRules.IsMine("lh_loan", new[] { "lh" }) && HealthRules.IsMine("LH_Loan", new[] { "lh" }) && !HealthRules.IsMine("lhx_loan", new[] { "lh" }) && !HealthRules.IsMine("sourceid", new[] { "lh" }), "scope: prefix match needs the underscore");

        // 4. Unmanaged customizations
        Is(HealthRules.IsSystemSolution("Default") && HealthRules.IsSystemSolution("Active") && HealthRules.IsSystemSolution("Cr8a1f3"), "unmanaged: system solutions recognised");
        Is(!HealthRules.IsSystemSolution("LoanHubHotfix"), "unmanaged: real solution not treated as system");
        var u = HealthRules.UnmanagedCustomizations(
            new[] { new SolutionInfo { UniqueName = "LoanHubHotfix", FriendlyName = "Hotfix", ComponentCount = 4 }, new SolutionInfo { UniqueName = "Default", FriendlyName = "Default" } },
            new[] { new UnmanagedComponent { ComponentType = "Form", Name = "Main", Table = "account" }, new UnmanagedComponent { ComponentType = "Form", Name = "Quick", Table = "contact" },
                    new UnmanagedComponent { ComponentType = "Cloud flow", Name = "Notify" } }, true);
        Is(u.Count(x => x.Severity == Severity.Medium && x.Component.Contains("LoanHubHotfix") && x.Detail.Contains("4 components")) == 1, "unmanaged: solution is Medium with count");
        Is(u.Count(x => x.Severity == Severity.Medium && x.Component == "Form × 2") == 1, "unmanaged: forms summarised");
        Is(u.Count(x => x.Severity == Severity.Info && x.Component == "Cloud flow × 1") == 1, "unmanaged: cloud flows are Info");
        Is(u.Count(x => x.Severity == Severity.Info && x.Detail == "Unmanaged form.") == 2, "unmanaged: each form listed as Info");
        var dev = HealthRules.UnmanagedCustomizations(new[] { new SolutionInfo { UniqueName = "LoanHub", FriendlyName = "LoanHub", ComponentCount = 21 } },
            new[] { new UnmanagedComponent { ComponentType = "Form", Name = "Main", Table = "lh_loan" } }, false);
        Is(dev.All(x => x.Severity == Severity.Info), "unmanaged: in a dev environment everything is Info");
        Is(HealthRules.Score(dev) == 100, "unmanaged: dev environment keeps a full score");

        // Microsoft-signed assemblies are never reported, whatever their name.
        var signed = Step("Update", 0, null, "SomeFirstParty.Plugins"); signed.IsMicrosoftSigned = true;
        Is(HealthRules.FilteringAttributes(new[] { signed }).Count == 0, "scope: Microsoft-signed step ignored");

        // 5. Assembly scanner on real compiled assemblies
        var dir = Path.Combine(AppContext.BaseDirectory, "fixtures");
        var callsOut = File.ReadAllBytes(Path.Combine(dir, "CallsOut.dll"));
        var localOnly = File.ReadAllBytes(Path.Combine(dir, "LocalOnly.dll"));
        Is(AssemblyScanner.Scan(callsOut).SequenceEqual(new[] { "HttpClient" }), "scanner: finds HttpClient in a real DLL");
        Is(AssemblyScanner.Scan(localOnly).Count == 0, "scanner: nothing in a local-only DLL");
        Is(AssemblyScanner.Scan(Encoding.UTF8.GetBytes("x\0HttpClientHandler\0y")).Count == 0, "scanner: exact type names only");
        Is(AssemblyScanner.Scan(null).Count == 0, "scanner: null content");
        using (var ms = new MemoryStream())
        {
            using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, true))
            {
                Add(zip, "lib/net462/Contoso.Plugins.dll", callsOut);
                Add(zip, "lib/net462/Microsoft.Xrm.Sdk.dll", Encoding.UTF8.GetBytes("\0WebClient\0"));
            }
            Is(AssemblyScanner.Scan(ms.ToArray()).SequenceEqual(new[] { "HttpClient" }), "scanner: plugin package scanned, Microsoft DLLs skipped");
        }

        // 8. Integration health
        var now = new DateTime(2026, 12, 11, 12, 0, 0, DateTimeKind.Utc);
        var hookId = Guid.NewGuid(); var unusedId = Guid.NewGuid(); var leakyId = Guid.NewGuid(); var msId = Guid.NewGuid();
        var hookStep = Step("Create", 1, null, "Bureau hook", "serviceendpoint"); hookStep.Name = "Loan: credit check"; hookStep.HandlerId = hookId; hookStep.HandlerName = "Credit bureau";
        var asyncPlugin = Step("Update", 1, "x", "Contoso.Plugins"); asyncPlugin.Name = "Loan: sync to ERP";
        var quiet = Step("Update", 1, "x", "Quiet.Plugins"); quiet.Name = "Loan: quiet step";
        var msStep = Step("Update", 1, null, "Microsoft.Dynamics.Sales"); msStep.Name = "Sales: first-party";
        var ihSteps = new[] { hookStep, asyncPlugin, quiet, msStep };
        var ihEndpoints = new[] {
            new EndpointInfo { Id = hookId, Name = "Credit bureau", Contract = 8, Kind = "webhook", Host = "bureau.example.com" },
            new EndpointInfo { Id = unusedId, Name = "Old ERP queue", Contract = 2, Kind = "Service Bus endpoint", Host = "erp.servicebus.windows.net" },
            new EndpointInfo { Id = leakyId, Name = "Scoring function", Contract = 8, Kind = "webhook", Host = "fn.azurewebsites.net", SecretInUrl = true },
            new EndpointInfo { Id = msId, Name = "Microsoft Dataverse export", Contract = 10, Kind = "service endpoint" }
        };
        // leaky endpoint is also used, so only the secret finding appears for it
        var leakyStep = Step("Update", 1, "x", "Scoring hook", "serviceendpoint"); leakyStep.Name = "Loan: score"; leakyStep.HandlerId = leakyId;
        ihSteps = ihSteps.Concat(new[] { leakyStep }).ToArray();
        var ihJobs = new List<JobRecord> {
            new JobRecord { StepId = hookStep.Id, Status = JobStatus.Failed, CreatedOn = now.AddHours(-3), Message = "The remote server returned an error: (401) Unauthorized." },
            new JobRecord { StepId = hookStep.Id, Status = JobStatus.Failed, CreatedOn = now.AddDays(-2), Message = "timeout" },
            new JobRecord { StepId = asyncPlugin.Id, Status = JobStatus.Failed, CreatedOn = now.AddDays(-1), Message = "NullReferenceException" },
            new JobRecord { StepId = asyncPlugin.Id, Status = JobStatus.Waiting, CreatedOn = now.AddHours(-5), RetryCount = 2, PostponeUntil = now.AddMinutes(10) },
            new JobRecord { StepId = asyncPlugin.Id, Status = JobStatus.WaitingForResources, CreatedOn = now.AddHours(-2) },
            new JobRecord { StepId = asyncPlugin.Id, Status = JobStatus.WaitingForResources, CreatedOn = now.AddMinutes(-10) },
            new JobRecord { StepId = msStep.Id, Status = JobStatus.Failed, CreatedOn = now.AddHours(-1) },
            new JobRecord { StepId = Guid.NewGuid(), Status = JobStatus.Failed, CreatedOn = now.AddHours(-1) }
        };
        var ih = HealthRules.IntegrationHealth(ihSteps, ihEndpoints, ihJobs, now, false);
        Is(ih.Count(x => x.Severity == Severity.High && x.Component == hookStep.Name && x.Detail.StartsWith("2 failed") && x.Detail.Contains("401")) == 1, "integration: failed webhook jobs are High with count and latest error");
        Is(ih.Count(x => x.Severity == Severity.Medium && x.Component == asyncPlugin.Name && x.Detail.StartsWith("1 failed")) == 1, "integration: failed async plugin job is Medium");
        Is(ih.Count(x => x.Component == asyncPlugin.Name && x.Detail.Contains("set to retry")) == 1, "integration: retrying job reported");
        Is(ih.Count(x => x.Component == asyncPlugin.Name && x.Detail.StartsWith("1 system job has been queued")) == 1, "integration: only the job queued over an hour counts as stuck");
        Is(!ih.Any(x => x.Component == msStep.Name), "integration: Microsoft steps ignored");
        Is(!ih.Any(x => x.Component == quiet.Name), "integration: step without jobs not reported");
        Is(ih.Count(x => x.Severity == Severity.Low && x.Component == "Old ERP queue") == 1, "integration: unused endpoint is Low");
        Is(ih.Count(x => x.Severity == Severity.Medium && x.Component == "Scoring function" && x.Detail.Contains("fn.azurewebsites.net")) == 1, "integration: key in URL is Medium and shows the host only");
        Is(!ih.Any(x => x.Component == "Microsoft Dataverse export"), "integration: Microsoft data export endpoint ignored");
        Is(!ih.Any(x => x.Component == "Credit bureau" && x.Severity == Severity.Low), "integration: used endpoint not reported as unused");
        Is(HealthRules.IntegrationHealth(ihSteps, ihEndpoints, new List<JobRecord>(), now, true).Count(x => x.Severity == Severity.Info && x.Component == "System jobs") == 1, "integration: capped read is flagged");
        Is(HealthRules.UrlCarriesSecret("https://fn.azurewebsites.net/api/score?code=abc") && HealthRules.UrlCarriesSecret("https://x.net/a?b=1&sig=zz"), "integration: key in query string detected");
        Is(!HealthRules.UrlCarriesSecret("https://fn.azurewebsites.net/api/score") && !HealthRules.UrlCarriesSecret("https://x.net/a?barcode=1") && !HealthRules.UrlCarriesSecret(null), "integration: clean URLs not flagged");
        Is(HealthRules.HostOf("https://fn.azurewebsites.net/api/score?code=abc") == "fn.azurewebsites.net" && HealthRules.HostOf("sb://erp.servicebus.windows.net/") == "erp.servicebus.windows.net" && HealthRules.HostOf("") == "", "integration: host only, never the key");

        // 6. Score and CSV
        var scored = new[] { new Finding { Severity = Severity.High }, new Finding { Severity = Severity.High }, new Finding { Severity = Severity.Medium }, new Finding { Severity = Severity.Low }, new Finding { Severity = Severity.Info } };
        Is(HealthRules.Score(scored) == 61, "score: 100 - 30 - 7 - 2");
        Is(HealthRules.Score(Enumerable.Repeat(new Finding { Severity = Severity.High }, 20)) == 0, "score: floor at 0");
        var csv = Report.ToCsv(new[] { new Finding { Severity = Severity.High, Check = "A", Table = "t", Component = "=cmd", Detail = "says \"hi\", ok", Fix = "" } });
        Is(csv.Contains("'=cmd"), "csv: formula injection blocked");
        Is(csv.Contains("\"says \"\"hi\"\", ok\""), "csv: quotes and commas escaped");

        // 7. Whole run is sorted by severity
        var all = HealthRules.RunAll(new EnvironmentSnapshot { Steps = steps.ToList(), Assemblies = scans.ToList(), Tables = tables.ToList(), Prefixes = prefixes.ToList() });
        Is(all.Select(x => (int)x.Severity).SequenceEqual(all.Select(x => (int)x.Severity).OrderBy(x => x)), "run: sorted by severity");

        Console.WriteLine($"{passed} passed, {failed} failed");
        return failed == 0 ? 0 : 1;
    }

    static void Add(ZipArchive zip, string name, byte[] bytes)
    {
        using (var s = zip.CreateEntry(name).Open()) s.Write(bytes, 0, bytes.Length);
    }
}
