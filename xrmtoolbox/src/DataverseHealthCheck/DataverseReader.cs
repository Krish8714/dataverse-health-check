using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using Microsoft.Xrm.Sdk.Metadata.Query;
using Microsoft.Xrm.Sdk.Query;

namespace DataverseHealthCheck
{
    /// <summary>
    /// Reads everything the rules need, read-only. Nothing in this class writes to Dataverse.
    /// Each area is read separately so one failure (missing privilege, older org) doesn't stop the rest.
    /// </summary>
    public class DataverseReader
    {
        readonly IOrganizationService _service;
        readonly Action<string> _progress;

        public List<string> Warnings { get; } = new List<string>();

        public DataverseReader(IOrganizationService service, Action<string> progress)
        {
            _service = service;
            _progress = progress ?? (m => { });
        }

        public string OrganizationName()
        {
            try
            {
                var org = _service.RetrieveMultiple(new QueryExpression("organization") { ColumnSet = new ColumnSet("name"), TopCount = 1 }).Entities.FirstOrDefault();
                return org == null ? "" : org.GetAttributeValue<string>("name");
            }
            catch (Exception) { return ""; }
        }

        public const string MicrosoftKeyToken = "31bf3856ad364e35";

        /// <summary>How far back failed system jobs are read.</summary>
        public const int JobWindowDays = 7;
        /// <summary>Most system jobs read, so a large backlog can't make the scan slow.</summary>
        public const int MaxJobs = 5000;

        public EnvironmentSnapshot Read(bool steps, bool keys, bool unmanaged, bool isProduction, bool integration = false)
        {
            var s = new EnvironmentSnapshot { IsProduction = isProduction, ReadAtUtc = DateTime.UtcNow };
            Safe("publishers", () => s.Prefixes = ReadPrefixes());
            if (steps || unmanaged || integration) Safe("plugin steps", () => s.Steps = ReadSteps());
            if (integration)
            {
                Safe("service endpoints", () => s.Endpoints = ReadEndpointDetails());
                Safe("system jobs", () => { bool capped; s.Jobs = ReadJobs(s.Steps, out capped); s.JobsCapped = capped; });
            }
            if (steps) Safe("plugin assemblies", () => s.Assemblies = ScanAssemblies(s.Steps));
            List<EntityMetadata> metadata = null;
            if (keys || unmanaged) Safe("table metadata", () => metadata = ReadMetadata());
            if (keys && metadata != null) s.Tables = ToTables(metadata);
            if (unmanaged)
            {
                Safe("solutions", () => s.Solutions = ReadUnmanagedSolutions());
                Safe("unmanaged components", () => s.UnmanagedComponents = ReadUnmanagedComponents(metadata, s.Prefixes, s.Steps));
            }
            return s;
        }

        void Safe(string area, Action action)
        {
            try { action(); }
            catch (Exception ex) { Warnings.Add("Could not read " + area + ": " + ex.Message); }
        }

        // ------------------------------------------------------------------ scope
        /// <summary>Prefixes of publishers that aren't Microsoft's, so built-in components don't flood the report.</summary>
        List<string> ReadPrefixes()
        {
            var q = new QueryExpression("publisher") { ColumnSet = new ColumnSet("uniquename", "friendlyname", "customizationprefix") };
            return _service.RetrieveMultiple(q).Entities
                .Where(e => !string.IsNullOrEmpty(e.GetAttributeValue<string>("customizationprefix")))
                .Where(e =>
                {
                    var names = ((e.GetAttributeValue<string>("uniquename") ?? "") + " " + (e.GetAttributeValue<string>("friendlyname") ?? "")).ToLowerInvariant();
                    return !HealthRules.MicrosoftPublisherWords.Any(w => names.Contains(w));
                })
                .Select(e => e.GetAttributeValue<string>("customizationprefix").ToLowerInvariant())
                .Distinct().OrderBy(p => p).ToList();
        }

        // ------------------------------------------------------------------ steps
        List<StepInfo> ReadSteps()
        {
            _progress("Reading plugin steps...");
            const string fetch = @"<fetch page='{0}' count='5000'>
  <entity name='sdkmessageprocessingstep'>
    <attribute name='sdkmessageprocessingstepid' /><attribute name='name' /><attribute name='mode' />
    <attribute name='stage' /><attribute name='filteringattributes' /><attribute name='eventhandler' /><attribute name='ismanaged' />
    <filter>
      <condition attribute='statecode' operator='eq' value='0' />
      <condition attribute='customizationlevel' operator='eq' value='1' />
    </filter>
    <link-entity name='sdkmessage' from='sdkmessageid' to='sdkmessageid' alias='msg'><attribute name='name' /></link-entity>
    <link-entity name='sdkmessagefilter' from='sdkmessagefilterid' to='sdkmessagefilterid' link-type='outer' alias='flt'><attribute name='primaryobjecttypecode' /></link-entity>
  </entity>
</fetch>";
            var steps = new List<StepInfo>();
            foreach (var e in FetchAll(fetch))
            {
                var handler = e.GetAttributeValue<EntityReference>("eventhandler");
                steps.Add(new StepInfo
                {
                    Id = e.Id,
                    Name = e.GetAttributeValue<string>("name"),
                    Mode = Option(e, "mode"),
                    Stage = Option(e, "stage"),
                    FilteringAttributes = e.GetAttributeValue<string>("filteringattributes"),
                    Message = Aliased(e, "msg.name") as string,
                    Table = Aliased(e, "flt.primaryobjecttypecode") as string ?? "(any)",
                    HandlerType = handler == null ? "" : handler.LogicalName,
                    HandlerId = handler == null ? Guid.Empty : handler.Id,
                    HandlerName = handler == null ? "" : handler.Name,
                    IsManaged = e.GetAttributeValue<bool>("ismanaged")
                });
            }

            var types = ReadPluginTypes();
            var signed = ReadMicrosoftSignedAssemblies();
            var endpoints = ReadEndpoints();
            foreach (var step in steps)
            {
                Tuple<string, Guid, string> t;
                if (step.HandlerType == "plugintype" && types.TryGetValue(step.HandlerId, out t))
                {
                    step.HandlerName = t.Item1; step.AssemblyId = t.Item2; step.AssemblyName = t.Item3;
                    step.IsMicrosoftSigned = signed.Contains(t.Item2);
                }
                Tuple<string, string> ep;
                if (step.HandlerType == "serviceendpoint" && endpoints.TryGetValue(step.HandlerId, out ep))
                {
                    step.HandlerName = ep.Item1; step.EndpointKind = ep.Item2;
                }
            }
            return steps;
        }

        Dictionary<Guid, Tuple<string, Guid, string>> ReadPluginTypes()
        {
            const string fetch = @"<fetch page='{0}' count='5000'>
  <entity name='plugintype'>
    <attribute name='plugintypeid' /><attribute name='typename' /><attribute name='pluginassemblyid' />
    <link-entity name='pluginassembly' from='pluginassemblyid' to='pluginassemblyid' alias='asm'><attribute name='name' /></link-entity>
  </entity>
</fetch>";
            var map = new Dictionary<Guid, Tuple<string, Guid, string>>();
            foreach (var e in FetchAll(fetch))
            {
                var asm = e.GetAttributeValue<EntityReference>("pluginassemblyid");
                map[e.Id] = Tuple.Create(e.GetAttributeValue<string>("typename"), asm == null ? Guid.Empty : asm.Id, Aliased(e, "asm.name") as string ?? "");
            }
            return map;
        }

        HashSet<Guid> ReadMicrosoftSignedAssemblies()
        {
            var q = new QueryExpression("pluginassembly") { ColumnSet = new ColumnSet("publickeytoken") };
            q.Criteria.AddCondition("publickeytoken", ConditionOperator.Equal, MicrosoftKeyToken);
            return new HashSet<Guid>(RetrieveAll(q).Select(e => e.Id));
        }

        Dictionary<Guid, Tuple<string, string>> ReadEndpoints()
        {
            var map = new Dictionary<Guid, Tuple<string, string>>();
            var q = new QueryExpression("serviceendpoint") { ColumnSet = new ColumnSet("name", "contract") };
            foreach (var e in _service.RetrieveMultiple(q).Entities)
                map[e.Id] = Tuple.Create(e.GetAttributeValue<string>("name"), EndpointKind(Option(e, "contract")));
            return map;
        }

        static string EndpointKind(int contract)
        {
            switch (contract)
            {
                case 7: return "Event Hub endpoint";
                case 8: return "webhook";
                case 9: return "Event Grid endpoint";
                default: return contract >= 1 && contract <= 6 ? "Service Bus endpoint" : "service endpoint";
            }
        }

        // ------------------------------------------------------------------ integration
        /// <summary>Endpoint registrations without their secret: authvalue is never requested (Dataverse doesn't return it anyway).</summary>
        List<EndpointInfo> ReadEndpointDetails()
        {
            _progress("Reading service endpoints...");
            var q = new QueryExpression("serviceendpoint") { ColumnSet = new ColumnSet("name", "contract", "url", "namespaceaddress", "ismanaged") };
            return RetrieveAll(q).Select(e =>
            {
                var url = e.GetAttributeValue<string>("url");
                var address = string.IsNullOrEmpty(url) ? e.GetAttributeValue<string>("namespaceaddress") : url;
                var contract = Option(e, "contract");
                return new EndpointInfo
                {
                    Id = e.Id,
                    Name = e.GetAttributeValue<string>("name"),
                    Contract = contract,
                    Kind = EndpointKind(contract),
                    Host = HealthRules.HostOf(address),
                    SecretInUrl = HealthRules.UrlCarriesSecret(url),
                    IsManaged = e.GetAttributeValue<bool>("ismanaged")
                };
            }).ToList();
        }

        /// <summary>
        /// Open and recently failed system jobs raised by the customer's own steps. Read in batches of step IDs so
        /// Microsoft's jobs never count against the cap; message text is cut short because only a sample is shown.
        /// </summary>
        List<JobRecord> ReadJobs(List<StepInfo> steps, out bool capped)
        {
            _progress("Reading failed and waiting system jobs...");
            capped = false;
            var jobs = new List<JobRecord>();
            var ids = (steps ?? new List<StepInfo>()).Where(st => !HealthRules.IsMicrosoft(st)).Select(st => st.Id).Distinct().ToList();
            for (var i = 0; i < ids.Count && !capped; i += 200)
            {
                var batch = ids.Skip(i).Take(200).Cast<object>().ToArray();
                var q = new QueryExpression("asyncoperation") { ColumnSet = new ColumnSet("owningextensionid", "statuscode", "createdon", "retrycount", "postponeuntil", "message", "friendlymessage") };
                q.Criteria.AddCondition("operationtype", ConditionOperator.Equal, 1); // system event: async plugin or endpoint call
                q.Criteria.AddCondition("owningextensionid", ConditionOperator.In, batch);
                var status = new FilterExpression(LogicalOperator.Or);
                status.AddCondition("statuscode", ConditionOperator.In, JobStatus.WaitingForResources, JobStatus.Waiting, JobStatus.InProgress);
                var failed = status.AddFilter(LogicalOperator.And);
                failed.AddCondition("statuscode", ConditionOperator.Equal, JobStatus.Failed);
                failed.AddCondition("createdon", ConditionOperator.LastXDays, JobWindowDays);
                q.Criteria.AddFilter(status);
                q.AddOrder("createdon", OrderType.Descending);

                foreach (var e in RetrieveAll(q))
                {
                    if (jobs.Count >= MaxJobs) { capped = true; break; }
                    var owner = e.GetAttributeValue<EntityReference>("owningextensionid");
                    var message = e.GetAttributeValue<string>("friendlymessage");
                    if (string.IsNullOrEmpty(message)) message = e.GetAttributeValue<string>("message");
                    jobs.Add(new JobRecord
                    {
                        StepId = owner == null ? Guid.Empty : owner.Id,
                        Status = Option(e, "statuscode"),
                        CreatedOn = e.GetAttributeValue<DateTime>("createdon"),
                        RetryCount = e.GetAttributeValue<int?>("retrycount") ?? 0,
                        PostponeUntil = e.GetAttributeValue<DateTime?>("postponeuntil"),
                        Message = message == null ? null : (message.Length > 400 ? message.Substring(0, 400) : message)
                    });
                }
            }
            return jobs;
        }

        // ------------------------------------------------------------------ assemblies
        List<AssemblyScanResult> ScanAssemblies(List<StepInfo> steps)
        {
            var results = new List<AssemblyScanResult>();
            var ids = steps.Where(s => s.IsSync && s.HandlerType == "plugintype" && s.AssemblyId != Guid.Empty && !HealthRules.IsMicrosoft(s))
                           .GroupBy(s => s.AssemblyId).Select(g => g.First()).ToList();
            var i = 0;
            foreach (var step in ids)
            {
                _progress("Inspecting assembly " + (++i) + " of " + ids.Count + ": " + step.AssemblyName);
                var result = new AssemblyScanResult { AssemblyId = step.AssemblyId, AssemblyName = step.AssemblyName };
                try
                {
                    var content = ReadAssemblyContent(step.AssemblyId);
                    if (content != null)
                    {
                        result.Scanned = true;
                        result.Evidence = AssemblyScanner.Scan(content);
                    }
                }
                catch (Exception ex)
                {
                    Warnings.Add("Could not read assembly " + step.AssemblyName + ": " + ex.Message);
                }
                results.Add(result);
            }
            return results;
        }

        byte[] ReadAssemblyContent(Guid assemblyId)
        {
            var asm = _service.Retrieve("pluginassembly", assemblyId, new ColumnSet("content"));
            var content = asm.GetAttributeValue<string>("content");
            if (!string.IsNullOrEmpty(content)) return Convert.FromBase64String(content);

            // Assemblies that came from a plugin package keep their bytes on the package.
            try
            {
                var withPackage = _service.Retrieve("pluginassembly", assemblyId, new ColumnSet("packageid"));
                var package = withPackage.GetAttributeValue<EntityReference>("packageid");
                if (package == null) return null;
                var p = _service.Retrieve("pluginpackage", package.Id, new ColumnSet("content"));
                var packageContent = p.GetAttributeValue<string>("content");
                return string.IsNullOrEmpty(packageContent) ? null : Convert.FromBase64String(packageContent);
            }
            catch (Exception)
            {
                return null; // org without plugin packages
            }
        }

        // ------------------------------------------------------------------ metadata
        List<EntityMetadata> ReadMetadata()
        {
            _progress("Reading tables, columns and alternate keys...");
            var query = new EntityQueryExpression
            {
                Properties = new MetadataPropertiesExpression("LogicalName", "DisplayName", "IsCustomEntity", "IsManaged", "Keys", "Attributes"),
                AttributeQuery = new AttributeQueryExpression
                {
                    Properties = new MetadataPropertiesExpression("LogicalName", "AttributeType", "IsCustomAttribute", "IsManaged", "AttributeOf"),
                    Criteria = new MetadataFilterExpression(LogicalOperator.And)
                },
                KeyQuery = new EntityKeyQueryExpression
                {
                    Properties = new MetadataPropertiesExpression("LogicalName", "SchemaName", "KeyAttributes", "EntityKeyIndexStatus")
                }
            };
            query.AttributeQuery.Criteria.Conditions.Add(new MetadataConditionExpression("IsCustomAttribute", MetadataConditionOperator.Equals, true));

            var response = (RetrieveMetadataChangesResponse)_service.Execute(new RetrieveMetadataChangesRequest { Query = query, ClientVersionStamp = null });
            return response.EntityMetadata.ToList();
        }

        static List<TableInfo> ToTables(IEnumerable<EntityMetadata> metadata)
        {
            var tables = new List<TableInfo>();
            foreach (var m in metadata)
            {
                var t = new TableInfo
                {
                    LogicalName = m.LogicalName,
                    DisplayName = Label(m.DisplayName) ?? m.LogicalName,
                    IsCustom = m.IsCustomEntity == true
                };
                foreach (var k in m.Keys ?? new EntityKeyMetadata[0])
                {
                    t.Keys.Add(new KeyInfo
                    {
                        Name = k.SchemaName ?? k.LogicalName,
                        Columns = k.KeyAttributes ?? new string[0],
                        Status = k.EntityKeyIndexStatus.ToString()
                    });
                }
                foreach (var a in m.Attributes ?? new AttributeMetadata[0])
                {
                    if (a.IsCustomAttribute != true || !string.IsNullOrEmpty(a.AttributeOf)) continue;
                    t.CustomColumns.Add(new ColumnInfo { Name = a.LogicalName, Type = a.AttributeType.HasValue ? a.AttributeType.Value.ToString() : "" });
                }
                tables.Add(t);
            }
            return tables;
        }

        // ------------------------------------------------------------------ solutions and unmanaged components
        List<SolutionInfo> ReadUnmanagedSolutions()
        {
            _progress("Reading solutions...");
            var q = new QueryExpression("solution") { ColumnSet = new ColumnSet("uniquename", "friendlyname", "ismanaged") };
            q.Criteria.AddCondition("ismanaged", ConditionOperator.Equal, false);
            q.Criteria.AddCondition("isvisible", ConditionOperator.Equal, true);
            var solutions = _service.RetrieveMultiple(q).Entities
                .Select(e => new { e.Id, Info = new SolutionInfo { UniqueName = e.GetAttributeValue<string>("uniquename"), FriendlyName = e.GetAttributeValue<string>("friendlyname"), IsManaged = false } })
                .Where(x => !HealthRules.IsSystemSolution(x.Info.UniqueName))
                .ToList();

            foreach (var s in solutions)
            {
                var count = @"<fetch aggregate='true'><entity name='solutioncomponent'><attribute name='solutioncomponentid' aggregate='count' alias='n' />
<filter><condition attribute='solutionid' operator='eq' value='" + s.Id + "' /></filter></entity></fetch>";
                var row = _service.RetrieveMultiple(new FetchExpression(count)).Entities.FirstOrDefault();
                s.Info.ComponentCount = row == null ? 0 : Convert.ToInt32(Aliased(row, "n") ?? 0);
            }
            return solutions.Select(s => s.Info).ToList();
        }

        List<UnmanagedComponent> ReadUnmanagedComponents(List<EntityMetadata> metadata, List<string> prefixes, List<StepInfo> steps)
        {
            _progress("Looking for unmanaged components...");
            var list = new List<UnmanagedComponent>();

            // Only the customer's own tables, columns and web resources (by publisher prefix):
            // Microsoft ships many of its own as unmanaged, and they are not the customer's to fix.
            if (metadata != null)
            {
                foreach (var m in metadata.Where(m => m.IsCustomEntity == true && m.IsManaged == false && HealthRules.IsMine(m.LogicalName, prefixes)))
                    list.Add(new UnmanagedComponent { ComponentType = "Table", Name = m.LogicalName, Table = m.LogicalName });
                foreach (var m in metadata.Where(m => !(m.IsCustomEntity == true && m.IsManaged == false)))
                    foreach (var a in (m.Attributes ?? new AttributeMetadata[0]).Where(a => a.IsCustomAttribute == true && a.IsManaged == false && string.IsNullOrEmpty(a.AttributeOf) && HealthRules.IsMine(a.LogicalName, prefixes)))
                        list.Add(new UnmanagedComponent { ComponentType = "Column", Name = a.LogicalName, Table = m.LogicalName });
            }

            AddUnmanaged(list, "Form", "systemform", "name", "objecttypecode");
            AddUnmanaged(list, "View", "savedquery", "name", "returnedtypecode");
            AddUnmanaged(list, "Web resource", "webresource", "name", null, null, name => HealthRules.IsMine(name, prefixes));
            AddUnmanaged(list, "Plugin assembly", "pluginassembly", "name", null, q => q.Criteria.AddCondition("publickeytoken", ConditionOperator.NotEqual, MicrosoftKeyToken));
            AddUnmanaged(list, "Model-driven app", "appmodule", "name", null);
            AddUnmanaged(list, "Security role", "role", "name", null, q => q.Criteria.AddCondition("parentroleid", ConditionOperator.Null));

            // Plugin steps come from the step list already read, so Microsoft-signed and first-party steps are excluded.
            foreach (var step in (steps ?? new List<StepInfo>()).Where(st => !st.IsManaged && !HealthRules.IsMicrosoft(st)))
                list.Add(new UnmanagedComponent { ComponentType = "Plugin step", Name = step.Name, Table = step.Table });

            Safe("processes", () =>
            {
                var q = new QueryExpression("workflow") { ColumnSet = new ColumnSet("name", "primaryentity", "category") };
                q.Criteria.AddCondition("ismanaged", ConditionOperator.Equal, false);
                q.Criteria.AddCondition("type", ConditionOperator.Equal, 1);
                foreach (var e in RetrieveAll(q))
                    list.Add(new UnmanagedComponent { ComponentType = ProcessKind(Option(e, "category")), Name = e.GetAttributeValue<string>("name"), Table = e.GetAttributeValue<string>("primaryentity") });
            });
            return list;
        }

        void AddUnmanaged(List<UnmanagedComponent> list, string kind, string entity, string nameColumn, string tableColumn, Action<QueryExpression> extra = null, Func<string, bool> include = null)
        {
            Safe(kind.ToLowerInvariant() + "s", () =>
            {
                var columns = tableColumn == null ? new ColumnSet(nameColumn) : new ColumnSet(nameColumn, tableColumn);
                var q = new QueryExpression(entity) { ColumnSet = columns };
                q.Criteria.AddCondition("ismanaged", ConditionOperator.Equal, false);
                if (extra != null) extra(q);
                foreach (var e in RetrieveAll(q).Where(x => include == null || include(x.GetAttributeValue<string>(nameColumn))))
                    list.Add(new UnmanagedComponent
                    {
                        ComponentType = kind,
                        Name = e.GetAttributeValue<string>(nameColumn),
                        Table = tableColumn == null ? "" : Convert.ToString(e.Contains(tableColumn) ? e[tableColumn] : "")
                    });
            });
        }

        static string ProcessKind(int category)
        {
            switch (category)
            {
                case 0: return "Classic workflow";
                case 2: return "Business rule";
                case 3: return "Custom action";
                case 4: return "Business process flow";
                case 5: return "Cloud flow";
                case 6: return "Desktop flow";
                default: return "Process";
            }
        }

        // ------------------------------------------------------------------ helpers
        IEnumerable<Entity> FetchAll(string fetchTemplate)
        {
            var page = 1;
            while (true)
            {
                var result = _service.RetrieveMultiple(new FetchExpression(string.Format(fetchTemplate, page)));
                foreach (var e in result.Entities) yield return e;
                if (!result.MoreRecords) yield break;
                page++;
            }
        }

        IEnumerable<Entity> RetrieveAll(QueryExpression q)
        {
            q.PageInfo = new PagingInfo { Count = 5000, PageNumber = 1 };
            while (true)
            {
                var result = _service.RetrieveMultiple(q);
                foreach (var e in result.Entities) yield return e;
                if (!result.MoreRecords) yield break;
                q.PageInfo.PageNumber++;
                q.PageInfo.PagingCookie = result.PagingCookie;
            }
        }

        static int Option(Entity e, string attribute)
        {
            var o = e.GetAttributeValue<OptionSetValue>(attribute);
            return o == null ? -1 : o.Value;
        }

        static object Aliased(Entity e, string alias)
        {
            var a = e.GetAttributeValue<AliasedValue>(alias);
            return a == null ? null : a.Value;
        }

        static string Label(Label label)
        {
            return label == null || label.UserLocalizedLabel == null ? null : label.UserLocalizedLabel.Label;
        }
    }
}
