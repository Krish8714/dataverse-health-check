using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace DataverseHealthCheck
{
    /// <summary>
    /// Pure rules: they take what was read from Dataverse and return findings.
    /// No SDK types here, so every rule is unit-tested without an environment.
    /// </summary>
    public static class HealthRules
    {
        public const int ManyFilteringColumns = 25;

        public static List<Finding> RunAll(EnvironmentSnapshot s)
        {
            var all = new List<Finding>();
            all.AddRange(FilteringAttributes(s.Steps));
            all.AddRange(SyncExternalCalls(s.Steps, s.Assemblies));
            all.AddRange(AlternateKeys(s.Tables, s.Prefixes));
            all.AddRange(UnmanagedCustomizations(s.Solutions, s.UnmanagedComponents, s.IsProduction));
            all.AddRange(IntegrationHealth(s.Steps, s.Endpoints, s.Jobs, s.ReadAtUtc, s.JobsCapped));
            return Sort(all);
        }

        public static List<Finding> Sort(IEnumerable<Finding> findings)
        {
            return findings.OrderBy(f => f.Severity).ThenBy(f => f.Check).ThenBy(f => f.Table).ThenBy(f => f.Component).ToList();
        }

        /// <summary>Microsoft first-party code is out of the customer's control, so it is not reported.</summary>
        public static bool IsMicrosoft(StepInfo step)
        {
            return step.IsMicrosoftSigned
                || StartsWithAny(step.AssemblyName, "Microsoft.", "Msdyn", "msdyn", "Microsoft.Dynamics")
                || StartsWithAny(step.HandlerName, "Microsoft.", "Microsoft.Dynamics");
        }

        // ---------------------------------------------------------------- 1. Filtering attributes
        public static List<Finding> FilteringAttributes(IEnumerable<StepInfo> steps)
        {
            var result = new List<Finding>();
            foreach (var step in steps.Where(s => !IsMicrosoft(s)))
            {
                if (!string.Equals(step.Message, "Update", StringComparison.OrdinalIgnoreCase)) continue;

                var columns = SplitColumns(step.FilteringAttributes);
                if (columns.Length == 0)
                {
                    result.Add(new Finding
                    {
                        Severity = step.IsSync ? Severity.High : Severity.Medium,
                        Check = CheckNames.FilteringAttributes,
                        Table = step.Table,
                        Component = step.Name,
                        Detail = step.IsSync
                            ? "Synchronous Update step with no filtering attributes: it runs on every save of this table, even when nothing it cares about changed, and the user waits for it."
                            : "Asynchronous Update step with no filtering attributes: it queues a system job on every save of this table.",
                        Fix = "Set filtering attributes to only the columns this code reads or reacts to."
                    });
                }
                else if (columns.Length > ManyFilteringColumns)
                {
                    result.Add(new Finding
                    {
                        Severity = Severity.Low,
                        Check = CheckNames.FilteringAttributes,
                        Table = step.Table,
                        Component = step.Name,
                        Detail = "Filters on " + columns.Length + " columns, which is close to no filter at all.",
                        Fix = "Check whether every column is really needed; remove the ones the code never reads."
                    });
                }
            }
            return result;
        }

        // ---------------------------------------------------------------- 2. Synchronous external calls
        public static List<Finding> SyncExternalCalls(IEnumerable<StepInfo> steps, IEnumerable<AssemblyScanResult> assemblies)
        {
            var result = new List<Finding>();
            var scans = assemblies.GroupBy(a => a.AssemblyId).ToDictionary(g => g.Key, g => g.First());
            var notScannedReported = new HashSet<Guid>();

            foreach (var step in steps.Where(s => s.IsSync && !IsMicrosoft(s)))
            {
                if (step.HandlerType == "serviceendpoint")
                {
                    result.Add(new Finding
                    {
                        Severity = Severity.High,
                        Check = CheckNames.SyncExternalCalls,
                        Table = step.Table,
                        Component = step.Name,
                        Detail = "Synchronous " + (string.IsNullOrEmpty(step.EndpointKind) ? "service endpoint" : step.EndpointKind)
                                 + " '" + step.HandlerName + "': every " + step.Message + " waits for an external system, and the save fails if it is slow or down.",
                        Fix = "Make the step asynchronous, or send the message to Service Bus and process it in an Azure Function."
                    });
                    continue;
                }

                AssemblyScanResult scan;
                if (!scans.TryGetValue(step.AssemblyId, out scan)) continue;

                if (scan.CallsExternal)
                {
                    result.Add(new Finding
                    {
                        Severity = Severity.Medium,
                        Check = CheckNames.SyncExternalCalls,
                        Table = step.Table,
                        Component = step.Name,
                        Detail = "Synchronous step in assembly " + scan.AssemblyName + ", which uses " + string.Join(", ", scan.Evidence)
                                 + ". If this step calls out, the user's save and the database transaction wait on the network.",
                        Fix = "Move the call to an asynchronous step or Service Bus. If it must stay synchronous, set a short timeout (10 seconds or less) and handle failure."
                    });
                }
                else if (!scan.Scanned && notScannedReported.Add(scan.AssemblyId))
                {
                    result.Add(new Finding
                    {
                        Severity = Severity.Info,
                        Check = CheckNames.SyncExternalCalls,
                        Table = "",
                        Component = scan.AssemblyName,
                        Detail = "Assembly content could not be read (for example stored on disk), so its synchronous steps were not inspected.",
                        Fix = "Review this assembly's synchronous steps manually."
                    });
                }
            }
            return result;
        }

        // ---------------------------------------------------------------- 3. Alternate keys
        // Suffix after the publisher prefix, e.g. new_erpcustomerid -> erpcustomerid.
        static readonly Regex ExternalIdPattern = new Regex(
            @"^((external|legacy|source|sourcesystem|erp|sap|integration|partner|import)_?[a-z]*_?(id|key|ref|reference|number|code)|ext_?(id|key|ref))$",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        static readonly string[] KeyableTypes = { "String", "Integer", "BigInt", "Decimal" };

        /// <summary>Publishers whose names say they are Microsoft's (same list as dvhealth.py).</summary>
        public static readonly string[] MicrosoftPublisherWords = { "microsoft", "dynamics 365", "dynamics365", "adxstudio", "firstparty" };

        /// <summary>True when a schema name starts with one of the customer's prefixes, e.g. lh_loan.</summary>
        public static bool IsMine(string name, IEnumerable<string> prefixes)
        {
            if (string.IsNullOrEmpty(name)) return false;
            var lower = name.ToLowerInvariant();
            return prefixes.Any(p => !string.IsNullOrEmpty(p) && lower.StartsWith(p.ToLowerInvariant() + "_", StringComparison.Ordinal));
        }

        public static bool LooksLikeExternalId(string logicalName)
        {
            if (string.IsNullOrEmpty(logicalName)) return false;
            var i = logicalName.IndexOf('_');
            var suffix = i >= 0 ? logicalName.Substring(i + 1) : logicalName;
            return ExternalIdPattern.IsMatch(suffix);
        }

        public static List<Finding> AlternateKeys(IEnumerable<TableInfo> tables, IEnumerable<string> prefixes)
        {
            var result = new List<Finding>();
            var mine = prefixes.ToList();
            foreach (var t in tables)
            {
                var tableIsMine = IsMine(t.LogicalName, mine);
                foreach (var key in t.Keys.Where(k => tableIsMine || IsMine(k.Name, mine)))
                {
                    if (string.Equals(key.Status, "Failed", StringComparison.OrdinalIgnoreCase))
                    {
                        result.Add(new Finding
                        {
                            Severity = Severity.High,
                            Check = CheckNames.AlternateKeys,
                            Table = t.LogicalName,
                            Component = key.Name,
                            Detail = "The index for this key failed to build, so the key does not work: upserts and lookups by it fail.",
                            Fix = "Find and clean duplicate values in " + string.Join(", ", key.Columns) + ", then reactivate the key."
                        });
                    }
                    else if (string.Equals(key.Status, "Pending", StringComparison.OrdinalIgnoreCase)
                          || string.Equals(key.Status, "InProgress", StringComparison.OrdinalIgnoreCase))
                    {
                        result.Add(new Finding
                        {
                            Severity = Severity.Info,
                            Check = CheckNames.AlternateKeys,
                            Table = t.LogicalName,
                            Component = key.Name,
                            Detail = "The key's index is still being built (" + key.Status + "). It can't be used until it is Active.",
                            Fix = "Wait for it to become Active before running integrations or migrations that rely on it."
                        });
                    }
                }

                var keyed = new HashSet<string>(t.Keys.SelectMany(k => k.Columns), StringComparer.OrdinalIgnoreCase);
                foreach (var col in t.CustomColumns.Where(c => IsMine(c.Name, mine)))
                {
                    if (!KeyableTypes.Contains(col.Type)) continue;
                    if (!LooksLikeExternalId(col.Name)) continue;
                    if (keyed.Contains(col.Name)) continue;
                    result.Add(new Finding
                    {
                        Severity = Severity.Medium,
                        Check = CheckNames.AlternateKeys,
                        Table = t.LogicalName,
                        Component = col.Name,
                        Detail = "Column looks like an ID from another system but has no alternate key. Integrations that match on it must read before they write, and can create duplicates.",
                        Fix = "Create an alternate key on " + col.Name + " and sync with Upsert by key."
                    });
                }
            }
            return result;
        }

        // ---------------------------------------------------------------- 4. Unmanaged customizations
        static readonly string[] SystemSolutions = { "Default", "Active", "Basic", "System", "Crc", "fieldservicecommon" };

        public static bool IsSystemSolution(string uniqueName)
        {
            return SystemSolutions.Any(s => string.Equals(s, uniqueName, StringComparison.OrdinalIgnoreCase))
                || (uniqueName ?? "").StartsWith("Cr", StringComparison.Ordinal) && (uniqueName ?? "").Length == 7 && (uniqueName ?? "").Substring(2).All(char.IsLetterOrDigit) && (uniqueName ?? "").Substring(2).Any(char.IsDigit);
        }

        public static List<Finding> UnmanagedCustomizations(IEnumerable<SolutionInfo> solutions, IEnumerable<UnmanagedComponent> components, bool isProduction)
        {
            // Unmanaged work is normal in a dev or lab environment; it only costs points in production.
            var level = isProduction ? Severity.Medium : Severity.Info;
            var where = isProduction ? "In production, unmanaged changes sit on top of every managed layer and are overwritten or block future upgrades."
                                     : "Fine in a dev environment; in test or production it means changes were made outside ALM.";
            var result = new List<Finding>();
            foreach (var s in solutions.Where(s => !s.IsManaged && !IsSystemSolution(s.UniqueName)))
            {
                result.Add(new Finding
                {
                    Severity = level,
                    Check = CheckNames.UnmanagedLayers,
                    Table = "",
                    Component = s.FriendlyName + " (" + s.UniqueName + ")",
                    Detail = "Unmanaged solution with " + s.ComponentCount + " component" + (s.ComponentCount == 1 ? "" : "s") + ". " + where,
                    Fix = "Make the change in Dev, ship it in a managed solution, then remove the unmanaged copy here."
                });
            }

            foreach (var group in components.GroupBy(c => c.ComponentType).OrderBy(g => g.Key))
            {
                var isFlows = string.Equals(group.Key, "Cloud flow", StringComparison.OrdinalIgnoreCase);
                result.Add(new Finding
                {
                    Severity = isFlows ? Severity.Info : level,
                    Check = CheckNames.UnmanagedLayers,
                    Table = "",
                    Component = group.Key + " × " + group.Count(),
                    Detail = group.Count() + " unmanaged " + group.Key.ToLowerInvariant() + (group.Count() == 1 ? "" : "s")
                             + " created directly in this environment" + (isFlows ? " (makers often build flows here on purpose)." : "."),
                    Fix = isFlows
                        ? "Move business-critical flows into a managed solution with connection references."
                        : "Recreate these in Dev and deploy them in a managed solution."
                });
                foreach (var c in group.OrderBy(c => c.Table).ThenBy(c => c.Name))
                {
                    result.Add(new Finding
                    {
                        Severity = Severity.Info,
                        Check = CheckNames.UnmanagedLayers,
                        Table = c.Table ?? "",
                        Component = c.Name,
                        Detail = "Unmanaged " + group.Key.ToLowerInvariant() + ".",
                        Fix = ""
                    });
                }
            }
            return result;
        }

        // ---------------------------------------------------------------- 5. Integration health
        /// <summary>A job still waiting to start after this long means the async queue is backed up or stuck.</summary>
        public static readonly TimeSpan StuckAfter = TimeSpan.FromHours(1);
        public const int WindowDays = 7;

        static readonly Regex SecretInQuery = new Regex(@"[?&](code|sig|key|apikey|api-key|api_key|token|access_token|sas|signature)=",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        /// <summary>True when a URL carries a credential in its query string, e.g. an Azure Functions ?code= key.</summary>
        public static bool UrlCarriesSecret(string url)
        {
            return !string.IsNullOrEmpty(url) && SecretInQuery.IsMatch(url);
        }

        /// <summary>Host only, so no path, key or query string ever reaches the report or the CSV.</summary>
        public static string HostOf(string address)
        {
            if (string.IsNullOrWhiteSpace(address)) return "";
            Uri uri;
            var text = address.Trim();
            if (!text.Contains("://")) text = "https://" + text;
            return Uri.TryCreate(text, UriKind.Absolute, out uri) ? uri.Host : "";
        }

        static bool IsMicrosoftEndpoint(EndpointInfo e)
        {
            // 10 and 11 are Microsoft's own data export targets (Managed Data Lake, Container Storage).
            return e.Contract == 10 || e.Contract == 11 || StartsWithAny(e.Name, "Microsoft", "msdyn", "Msdyn", "MSDYN");
        }

        static string Article(string word)
        {
            if (string.IsNullOrEmpty(word)) return "a change";
            return ("AEIOUaeiou".IndexOf(word[0]) >= 0 ? "an " : "a ") + word;
        }

        static string When(DateTime utc)
        {
            return utc.ToUniversalTime().ToString("yyyy-MM-dd HH:mm") + " UTC";
        }

        static string Short(string message)
        {
            if (string.IsNullOrWhiteSpace(message)) return "";
            var oneLine = Regex.Replace(message.Trim(), @"\s+", " ");
            return oneLine.Length > 200 ? oneLine.Substring(0, 200) + "..." : oneLine;
        }

        public static List<Finding> IntegrationHealth(IEnumerable<StepInfo> steps, IEnumerable<EndpointInfo> endpoints, IEnumerable<JobRecord> jobs, DateTime nowUtc, bool capped)
        {
            var result = new List<Finding>();
            var mySteps = (steps ?? new StepInfo[0]).Where(st => !IsMicrosoft(st)).ToList();
            var byId = mySteps.GroupBy(st => st.Id).ToDictionary(g => g.Key, g => g.First());
            var jobList = (jobs ?? new JobRecord[0]).Where(j => byId.ContainsKey(j.StepId)).ToList();

            foreach (var group in jobList.GroupBy(j => j.StepId))
            {
                var step = byId[group.Key];
                var isEndpoint = step.HandlerType == "serviceendpoint";
                var target = isEndpoint
                    ? (string.IsNullOrEmpty(step.EndpointKind) ? "service endpoint" : step.EndpointKind) + " '" + step.HandlerName + "'"
                    : "asynchronous plugin " + step.HandlerName;

                var failed = group.Where(j => j.Status == JobStatus.Failed).OrderByDescending(j => j.CreatedOn).ToList();
                if (failed.Count > 0)
                {
                    result.Add(new Finding
                    {
                        Severity = isEndpoint ? Severity.High : Severity.Medium,
                        Check = CheckNames.Integration,
                        Table = step.Table,
                        Component = step.Name,
                        Detail = failed.Count + " failed system job" + (failed.Count == 1 ? "" : "s") + " for " + target + " in the last " + WindowDays + " days, the latest at " + When(failed[0].CreatedOn) + "."
                                 + (isEndpoint ? " Each one is " + Article(step.Message) + " that never reached the other system." : "")
                                 + (string.IsNullOrEmpty(Short(failed[0].Message)) ? "" : " Latest error: " + Short(failed[0].Message)),
                        Fix = "Open the failed jobs in System Jobs to see the full error, fix the cause (endpoint down, expired key, rejected payload), then replay the affected records. Failed jobs can't be resumed."
                              + (isEndpoint ? " Add alerting so the next failure is noticed the same day, not in a health check." : "")
                    });
                }

                var retrying = group.Where(j => j.Status == JobStatus.Waiting).OrderBy(j => j.CreatedOn).ToList();
                if (retrying.Count > 0)
                {
                    var withRetries = retrying.Count(j => j.RetryCount > 0 || j.PostponeUntil.HasValue);
                    result.Add(new Finding
                    {
                        Severity = Severity.Medium,
                        Check = CheckNames.Integration,
                        Table = step.Table,
                        Component = step.Name,
                        Detail = retrying.Count + " system job" + (retrying.Count == 1 ? " is" : "s are") + " waiting for " + target
                                 + (withRetries > 0 ? ", " + withRetries + " of them after an error and set to retry" : "")
                                 + ". The oldest has waited since " + When(retrying[0].CreatedOn) + "."
                                 + (string.IsNullOrEmpty(Short(retrying[0].Message)) ? "" : " Last error: " + Short(retrying[0].Message)),
                        Fix = "Check that the target is up and the credentials are valid. Waiting jobs can be resumed or canceled from System Jobs; if retries run out, they fail and the change is lost."
                    });
                }

                var stuck = group.Where(j => (j.Status == JobStatus.WaitingForResources || j.Status == JobStatus.InProgress) && nowUtc - j.CreatedOn.ToUniversalTime() > StuckAfter)
                                 .OrderBy(j => j.CreatedOn).ToList();
                if (stuck.Count > 0)
                {
                    result.Add(new Finding
                    {
                        Severity = Severity.Medium,
                        Check = CheckNames.Integration,
                        Table = step.Table,
                        Component = step.Name,
                        Detail = stuck.Count + " system job" + (stuck.Count == 1 ? " has" : "s have") + " been queued or running for more than an hour for " + target
                                 + ", the oldest since " + When(stuck[0].CreatedOn) + ". The asynchronous queue is backed up, or this step is very slow.",
                        Fix = "Look for a bulk import or a runaway loop flooding the queue, and check how long this step takes. Long-running work belongs in an Azure Function behind Service Bus."
                    });
                }
            }

            var usedEndpoints = new HashSet<Guid>(mySteps.Where(st => st.HandlerType == "serviceendpoint").Select(st => st.HandlerId));
            foreach (var e in (endpoints ?? new EndpointInfo[0]).Where(e => !IsMicrosoftEndpoint(e)).OrderBy(e => e.Name))
            {
                var label = (string.IsNullOrEmpty(e.Kind) ? "Service endpoint" : char.ToUpperInvariant(e.Kind[0]) + e.Kind.Substring(1));
                if (e.SecretInUrl)
                {
                    result.Add(new Finding
                    {
                        Severity = Severity.Medium,
                        Check = CheckNames.Integration,
                        Table = "",
                        Component = e.Name,
                        Detail = label + " to " + (string.IsNullOrEmpty(e.Host) ? "an external host" : e.Host) + " has a key inside its registered URL (for example ?code=). Anyone who can read endpoint registrations can copy the key and call the endpoint.",
                        Fix = "Remove the key from the URL and set it in the endpoint's authentication (Webhook key or HTTP header) so it is stored as a secret, then rotate the old key."
                    });
                }
                if (!usedEndpoints.Contains(e.Id))
                {
                    result.Add(new Finding
                    {
                        Severity = Severity.Low,
                        Check = CheckNames.Integration,
                        Table = "",
                        Component = e.Name,
                        Detail = label + (string.IsNullOrEmpty(e.Host) ? "" : " to " + e.Host) + " is registered but no enabled step uses it. It still holds its credentials.",
                        Fix = "If it's no longer used, delete the endpoint and revoke its key. If a step was disabled on purpose, note why."
                    });
                }
            }

            if (capped)
            {
                result.Add(new Finding
                {
                    Severity = Severity.Info,
                    Check = CheckNames.Integration,
                    Table = "",
                    Component = "System jobs",
                    Detail = "More than " + 5000 + " open or recently failed system jobs were found; only the newest were read, so the counts above are a minimum.",
                    Fix = "Use Settings > System Jobs or a bulk delete job to look at the full backlog."
                });
            }
            return result;
        }

        // ---------------------------------------------------------------- score
        // Same weights as dvhealth.py and the in-browser version, so all three agree.
        public static int Score(IEnumerable<Finding> findings)
        {
            var list = findings.ToList();
            var penalty = list.Count(f => f.Severity == Severity.High) * 15
                        + list.Count(f => f.Severity == Severity.Medium) * 7
                        + list.Count(f => f.Severity == Severity.Low) * 2;
            return Math.Max(0, 100 - penalty);
        }

        static string[] SplitColumns(string value)
        {
            return (value ?? "").Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(c => c.Trim()).Where(c => c.Length > 0).ToArray();
        }

        static bool StartsWithAny(string value, params string[] prefixes)
        {
            if (string.IsNullOrEmpty(value)) return false;
            return prefixes.Any(p => value.StartsWith(p, StringComparison.Ordinal));
        }
    }
}
