using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using DataverseHealthCheck;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using Microsoft.Xrm.Sdk.Query;

class FakeDataverse : IOrganizationService
{
    public static readonly Guid AsmMicrosoft = Guid.NewGuid(), TypeMicrosoft = Guid.NewGuid();
    public static readonly Guid AsmCalls = Guid.NewGuid(), AsmLocal = Guid.NewGuid(), TypeCalls = Guid.NewGuid(), TypeLocal = Guid.NewGuid(), Hook = Guid.NewGuid(), Sol = Guid.NewGuid(), OldQueue = Guid.NewGuid(), HookStep = Guid.NewGuid();
    public bool JobQueryShapeOk;
    readonly byte[] callsDll, localDll;
    public FakeDataverse(string fixtures) { callsDll = File.ReadAllBytes(Path.Combine(fixtures, "CallsOut.dll")); localDll = File.ReadAllBytes(Path.Combine(fixtures, "LocalOnly.dll")); }

    static Entity E(string name, Guid id, params object[] kv)
    {
        var e = new Entity(name) { Id = id };
        for (int i = 0; i < kv.Length; i += 2) e[(string)kv[i]] = kv[i + 1];
        return e;
    }
    static AliasedValue A(string entity, string attr, object v) => new AliasedValue(entity, attr, v);

    public EntityCollection RetrieveMultiple(QueryBase query)
    {
        var fetch = query as FetchExpression;
        var qe = query as QueryExpression;
        var list = new List<Entity>();
        if (fetch != null && fetch.Query.Contains("'sdkmessageprocessingstep'"))
        {
            if (!fetch.Query.Contains("page='1'")) return new EntityCollection(list);
            list.Add(E("sdkmessageprocessingstep", Guid.NewGuid(), "name", "Loan: recalc on update", "mode", new OptionSetValue(0), "stage", new OptionSetValue(40),
                "eventhandler", new EntityReference("plugintype", TypeLocal), "msg.name", A("sdkmessage", "name", "Update"), "flt.primaryobjecttypecode", A("sdkmessagefilter", "primaryobjecttypecode", "cr505_loan")));
            list.Add(E("sdkmessageprocessingstep", Guid.NewGuid(), "name", "Loan: score on create", "mode", new OptionSetValue(0), "stage", new OptionSetValue(40),
                "eventhandler", new EntityReference("plugintype", TypeCalls), "msg.name", A("sdkmessage", "name", "Create"), "flt.primaryobjecttypecode", A("sdkmessagefilter", "primaryobjecttypecode", "cr505_loan")));
            // Thousands of these exist in a real org: Microsoft-signed, customizationlevel 1, unmanaged.
            for (int i = 0; i < 500; i++)
                list.Add(E("sdkmessageprocessingstep", Guid.NewGuid(), "name", "First-party step " + i, "mode", new OptionSetValue(0), "stage", new OptionSetValue(40), "ismanaged", false,
                    "eventhandler", new EntityReference("plugintype", TypeMicrosoft), "msg.name", A("sdkmessage", "name", "Update"), "flt.primaryobjecttypecode", A("sdkmessagefilter", "primaryobjecttypecode", "account")));
            list.Add(E("sdkmessageprocessingstep", HookStep, "name", "Loan: webhook", "mode", new OptionSetValue(0), "stage", new OptionSetValue(40), "filteringattributes", "cr505_stage",
                "eventhandler", new EntityReference("serviceendpoint", Hook), "msg.name", A("sdkmessage", "name", "Update"), "flt.primaryobjecttypecode", A("sdkmessagefilter", "primaryobjecttypecode", "cr505_loan")));
        }
        else if (fetch != null && fetch.Query.Contains("'plugintype'"))
        {
            if (!fetch.Query.Contains("page='1'")) return new EntityCollection(list);
            list.Add(E("plugintype", TypeCalls, "typename", "Contoso.Plugins.Score", "pluginassemblyid", new EntityReference("pluginassembly", AsmCalls), "asm.name", A("pluginassembly", "name", "Contoso.Plugins")));
            list.Add(E("plugintype", TypeMicrosoft, "typename", "Contoso.FirstParty.Thing", "pluginassemblyid", new EntityReference("pluginassembly", AsmMicrosoft), "asm.name", A("pluginassembly", "name", "FirstParty.Plugins")));
            list.Add(E("plugintype", TypeLocal, "typename", "Contoso.Rules.Recalc", "pluginassemblyid", new EntityReference("pluginassembly", AsmLocal), "asm.name", A("pluginassembly", "name", "Contoso.Rules")));
        }
        else if (fetch != null && fetch.Query.Contains("aggregate='true'"))
            list.Add(E("solutioncomponent", Guid.Empty, "n", A("solutioncomponent", "solutioncomponentid", 7)));
        else if (qe != null)
        {
            switch (qe.EntityName)
            {
                case "organization": list.Add(E("organization", Guid.NewGuid(), "name", "LoanHub PROD")); break;
                case "publisher":
                    list.Add(E("publisher", Guid.NewGuid(), "uniquename", "loanhub", "friendlyname", "LoanHub", "customizationprefix", "cr505"));
                    list.Add(E("publisher", Guid.NewGuid(), "uniquename", "MicrosoftCorporation", "friendlyname", "Microsoft Corporation", "customizationprefix", "msdyn")); break;
                case "pluginassembly":
                    if (qe.Criteria.Conditions.Any(c => c.AttributeName == "publickeytoken" && c.Operator == ConditionOperator.Equal)) list.Add(E("pluginassembly", AsmMicrosoft)); break;
                case "webresource":
                    list.Add(E("webresource", Guid.NewGuid(), "name", "cr505_/scripts/loan.js"));
                    list.Add(E("webresource", Guid.NewGuid(), "name", "msdyn_/Images/icon.svg")); break;
                case "serviceendpoint":
                    list.Add(E("serviceendpoint", Hook, "name", "Bureau webhook", "contract", new OptionSetValue(8), "url", "https://bureau-fn.azurewebsites.net/api/check?code=SECRET123"));
                    list.Add(E("serviceendpoint", OldQueue, "name", "Old ERP queue", "contract", new OptionSetValue(2), "namespaceaddress", "sb://erp-old.servicebus.windows.net/")); break;
                case "asyncoperation":
                    var inIds = qe.Criteria.Conditions.FirstOrDefault(c => c.AttributeName == "owningextensionid" && c.Operator == ConditionOperator.In);
                    JobQueryShapeOk = inIds != null && inIds.Values.Contains(HookStep) && inIds.Values.Count == 3
                        && qe.Criteria.Conditions.Any(c => c.AttributeName == "operationtype")
                        && qe.Criteria.Filters.Any(f => f.FilterOperator == LogicalOperator.Or)
                        && !qe.ColumnSet.Columns.Contains("data");
                    list.Add(E("asyncoperation", Guid.NewGuid(), "owningextensionid", new EntityReference("sdkmessageprocessingstep", HookStep), "statuscode", new OptionSetValue(31),
                        "createdon", DateTime.UtcNow.AddHours(-2), "friendlymessage", "The remote server returned an error: (401) Unauthorized."));
                    list.Add(E("asyncoperation", Guid.NewGuid(), "owningextensionid", new EntityReference("sdkmessageprocessingstep", HookStep), "statuscode", new OptionSetValue(10),
                        "createdon", DateTime.UtcNow.AddHours(-1), "retrycount", 3, "postponeuntil", DateTime.UtcNow.AddMinutes(5))); break;
                case "solution":
                    list.Add(E("solution", Sol, "uniquename", "LoanHubHotfix", "friendlyname", "LoanHub Hotfix", "ismanaged", false));
                    list.Add(E("solution", Guid.NewGuid(), "uniquename", "Default", "friendlyname", "Default Solution", "ismanaged", false)); break;
                case "systemform": list.Add(E("systemform", Guid.NewGuid(), "name", "Loan - Quick fix", "objecttypecode", "cr505_loan")); break;
                case "workflow": list.Add(E("workflow", Guid.NewGuid(), "name", "Notify underwriter", "primaryentity", "cr505_loan", "category", new OptionSetValue(5))); break;
                case "role": if (qe.Criteria.Conditions.Any(c => c.AttributeName == "parentroleid")) list.Add(E("role", Guid.NewGuid(), "name", "Prod-only role")); break;
            }
        }
        return new EntityCollection(list) { MoreRecords = false };
    }

    public Entity Retrieve(string entityName, Guid id, ColumnSet columnSet)
    {
        if (entityName == "pluginassembly" && columnSet.Columns.Contains("content"))
            return E("pluginassembly", id, "content", Convert.ToBase64String(id == AsmCalls ? callsDll : localDll));
        throw new InvalidOperationException("unexpected Retrieve " + entityName);
    }

    public OrganizationResponse Execute(OrganizationRequest request)
    {
        var r = request as RetrieveMetadataChangesRequest;
        if (r == null) throw new InvalidOperationException("unexpected " + request.RequestName);
        var loan = new EntityMetadata { LogicalName = "cr505_loan" };
        Set(loan, "IsCustomEntity", (bool?)true); Set(loan, "IsManaged", (bool?)true);
        var agent = new EntityMetadata { LogicalName = "agentmemory" }; Set(agent, "IsCustomEntity", (bool?)true); Set(agent, "IsManaged", (bool?)false);
        var src = new StringAttributeMetadata { LogicalName = "sourceid" }; Set(src, "IsCustomAttribute", (bool?)true); Set(src, "IsManaged", (bool?)false);
        Set(agent, "Attributes", new AttributeMetadata[] { src }); Set(agent, "Keys", new EntityKeyMetadata[0]);
        var ext = new StringAttributeMetadata { LogicalName = "cr505_externalid" }; Set(ext, "IsCustomAttribute", (bool?)true); Set(ext, "IsManaged", (bool?)true);
        var erp = new StringAttributeMetadata { LogicalName = "cr505_erpcustomerid" }; Set(erp, "IsCustomAttribute", (bool?)true); Set(erp, "IsManaged", (bool?)false);
        Set(loan, "Attributes", new AttributeMetadata[] { ext, erp });
        var key = new EntityKeyMetadata { LogicalName = "cr505_ext_key", SchemaName = "cr505_ext_key", KeyAttributes = new[] { "cr505_externalid" } };
        Set(key, "EntityKeyIndexStatus", EntityKeyIndexStatus.Failed);
        Set(loan, "Keys", new[] { key });
        var resp = new RetrieveMetadataChangesResponse();
        var coll = new EntityMetadataCollection(); coll.Add(loan); coll.Add(agent);
        resp.Results["EntityMetadata"] = coll;
        return resp;
    }

    static void Set(object o, string prop, object v)
    {
        var p = o.GetType().GetProperty(prop, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
        var setter = p.GetSetMethod(true);
        if (setter != null) { setter.Invoke(o, new[] { v }); return; }
        var f = o.GetType().BaseType.GetField("_" + char.ToLower(prop[0]) + prop.Substring(1), BindingFlags.NonPublic | BindingFlags.Instance)
             ?? o.GetType().GetField("_" + char.ToLower(prop[0]) + prop.Substring(1), BindingFlags.NonPublic | BindingFlags.Instance);
        if (f == null) throw new MissingMemberException(o.GetType().Name, prop);
        f.SetValue(o, v);
    }

    public Guid Create(Entity entity) { throw new InvalidOperationException("WRITE: Create"); }
    public void Update(Entity entity) { throw new InvalidOperationException("WRITE: Update"); }
    public void Delete(string entityName, Guid id) { throw new InvalidOperationException("WRITE: Delete"); }
    public void Associate(string a, Guid b, Relationship c, EntityReferenceCollection d) { throw new InvalidOperationException("WRITE"); }
    public void Disassociate(string a, Guid b, Relationship c, EntityReferenceCollection d) { throw new InvalidOperationException("WRITE"); }
}

static class Program
{
    static int Main(string[] args)
    {
        var svc = new FakeDataverse(args[0]);
        var reader = new DataverseReader(svc, m => Console.WriteLine("  progress: " + m));
        var org = reader.OrganizationName();
        var snap = reader.Read(true, true, true, true, true);
        var findings = HealthRules.RunAll(snap);
        Console.WriteLine("org=" + org + " steps=" + snap.Steps.Count + " tables=" + snap.Tables.Count + " warnings=" + reader.Warnings.Count);
        foreach (var w in reader.Warnings) Console.WriteLine("  WARN " + w);
        foreach (var f in findings) Console.WriteLine($"  {f.Severity,-6} | {f.Check,-28} | {f.Table,-11} | {f.Component} | {f.Detail}");
        int fail = 0;
        Action<bool, string> Is = (ok, n) => { if (!ok) { fail++; Console.WriteLine("FAIL: " + n); } };
        Is(org == "LoanHub PROD", "org name");
        Is(snap.Steps.Count == 503, "steps read, including first-party ones");
        Is(snap.Prefixes.SequenceEqual(new[] { "cr505" }), "prefixes: Microsoft publisher excluded");
        Is(snap.Steps.Count(s => s.IsMicrosoftSigned) == 500, "Microsoft-signed steps marked");
        Is(!findings.Any(f => f.Component.StartsWith("First-party")), "no first-party step reported anywhere (lab false positive)");
        Is(findings.Any(f => f.Component == "Plugin step × 3"), "only the 3 customer steps counted as unmanaged");
        Is(!findings.Any(f => f.Table == "agentmemory"), "agentmemory ignored (lab false positive)");
        Is(findings.Any(f => f.Component == "Web resource × 1"), "only the customer's web resource counted");
        Is(snap.Steps.Single(s => s.HandlerType == "serviceendpoint").EndpointKind == "webhook", "webhook contract mapped");
        Is(snap.Steps.Single(s => s.Name.Contains("score")).AssemblyName == "Contoso.Plugins", "plugin type joined to assembly");
        Is(findings.Any(f => f.Severity == Severity.High && f.Check == CheckNames.FilteringAttributes && f.Component == "Loan: recalc on update"), "sync update without filter found");
        Is(findings.Any(f => f.Severity == Severity.High && f.Check == CheckNames.SyncExternalCalls && f.Detail.Contains("webhook")), "sync webhook found");
        Is(findings.Any(f => f.Severity == Severity.Medium && f.Check == CheckNames.SyncExternalCalls && f.Detail.Contains("HttpClient")), "HttpClient plugin found from real DLL content");
        Is(!findings.Any(f => f.Check == CheckNames.SyncExternalCalls && f.Detail.Contains("Contoso.Rules")), "local assembly not flagged");
        Is(findings.Any(f => f.Severity == Severity.High && f.Check == CheckNames.AlternateKeys && f.Component == "cr505_ext_key"), "failed key found");
        Is(findings.Any(f => f.Severity == Severity.Medium && f.Component == "cr505_erpcustomerid"), "erp id without key found");
        Is(findings.Any(f => f.Component.Contains("LoanHubHotfix") && f.Detail.Contains("7 components")), "unmanaged solution with component count");
        Is(!findings.Any(f => f.Component.Contains("(Default)")), "Default solution ignored");
        Is(findings.Any(f => f.Component == "Column × 1") && findings.Any(f => f.Component == "Form × 1") && findings.Any(f => f.Component == "Security role × 1") && findings.Any(f => f.Component == "Cloud flow × 1"), "unmanaged components grouped");
        Is(svc.JobQueryShapeOk, "system jobs read only for the customer's 3 steps, open or failed, no job payload");
        Is(findings.Any(f => f.Severity == Severity.High && f.Check == CheckNames.Integration && f.Detail.StartsWith("1 failed") && f.Detail.Contains("401")), "failed webhook job found");
        Is(findings.Any(f => f.Check == CheckNames.Integration && f.Detail.Contains("set to retry")), "retrying webhook job found");
        Is(findings.Any(f => f.Check == CheckNames.Integration && f.Component == "Bureau webhook" && f.Detail.Contains("bureau-fn.azurewebsites.net")), "key in webhook URL found");
        Is(!findings.Any(f => (f.Detail + f.Fix + f.Component).Contains("SECRET123")), "the key itself never appears in a finding");
        Is(findings.Any(f => f.Severity == Severity.Low && f.Component == "Old ERP queue"), "unused Service Bus endpoint found");
        Is(reader.Warnings.Count == 0, "no read warnings");
        Console.WriteLine(fail == 0 ? "READER HARNESS: all checks passed (and no write calls were made)" : "READER HARNESS: " + fail + " failed");
        return fail;
    }
}
