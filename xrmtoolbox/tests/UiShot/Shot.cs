using System;
using System.Collections.Generic;
using System.Drawing;
using System.Reflection;
using System.Windows.Forms;
using DataverseHealthCheck;

static class Program
{
    [STAThread]
    static void Main(string[] args)
    {
        var ctrl = new HealthCheckControl { Dock = DockStyle.Fill };
        var form = new Form { Width = 1280, Height = 720, Text = "XrmToolBox - Dataverse Health Check", StartPosition = FormStartPosition.Manual, Location = new Point(0, 0) };
        form.Controls.Add(ctrl);
        var findings = new List<Finding> {
            new Finding { Severity = Severity.High, Check = CheckNames.FilteringAttributes, Table = "cr505_loan", Component = "LoanHub.Plugins.Recalc: Update of cr505_loan", Detail = "Synchronous Update step with no filtering attributes: it runs on every save of this table, even when nothing it cares about changed, and the user waits for it.", Fix = "Set filtering attributes to only the columns this code reads or reacts to." },
            new Finding { Severity = Severity.High, Check = CheckNames.SyncExternalCalls, Table = "cr505_loan", Component = "Bureau webhook: Update of cr505_loan", Detail = "Synchronous webhook 'Bureau webhook': every Update waits for an external system, and the save fails if it is slow or down.", Fix = "Make the step asynchronous, or send the message to Service Bus and process it in an Azure Function." },
            new Finding { Severity = Severity.High, Check = CheckNames.AlternateKeys, Table = "contact", Component = "cr505_pan_key", Detail = "The index for this key failed to build, so the key does not work: upserts and lookups by it fail.", Fix = "Find and clean duplicate values in cr505_pan, then reactivate the key." },
            new Finding { Severity = Severity.Medium, Check = CheckNames.SyncExternalCalls, Table = "cr505_loan", Component = "LoanHub.Plugins.Score: Create of cr505_loan", Detail = "Synchronous step in assembly LoanHub.Plugins, which uses HttpClient. If this step calls out, the user's save and the database transaction wait on the network.", Fix = "Move the call to an asynchronous step or Service Bus." },
            new Finding { Severity = Severity.Medium, Check = CheckNames.AlternateKeys, Table = "account", Component = "new_erpcustomerid", Detail = "Column looks like an ID from another system but has no alternate key. Integrations that match on it must read before they write, and can create duplicates.", Fix = "Create an alternate key on new_erpcustomerid and sync with Upsert by key." },
            new Finding { Severity = Severity.Medium, Check = CheckNames.FilteringAttributes, Table = "account", Component = "LoanHub.Plugins.Audit: Update of account", Detail = "Asynchronous Update step with no filtering attributes: it queues a system job on every save of this table.", Fix = "Set filtering attributes." },
            new Finding { Severity = Severity.Medium, Check = CheckNames.UnmanagedLayers, Table = "", Component = "LoanHub Hotfix (LoanHubHotfix)", Detail = "Unmanaged solution with 7 components. In production, unmanaged changes sit on top of every managed layer and are overwritten or block future upgrades.", Fix = "Make the change in Dev, ship it in a managed solution, then remove the unmanaged copy here." },
            new Finding { Severity = Severity.Medium, Check = CheckNames.UnmanagedLayers, Table = "", Component = "Form × 3", Detail = "3 unmanaged forms created directly in this environment.", Fix = "Recreate these in Dev and deploy them in a managed solution." },
            new Finding { Severity = Severity.Low, Check = CheckNames.FilteringAttributes, Table = "contact", Component = "LoanHub.Plugins.Sync: Update of contact", Detail = "Filters on 31 columns, which is close to no filter at all.", Fix = "Check whether every column is really needed." },
        };
        var t = typeof(HealthCheckControl);
        t.GetField("_findings", BindingFlags.NonPublic | BindingFlags.Instance).SetValue(ctrl, findings);
        t.GetField("_org", BindingFlags.NonPublic | BindingFlags.Instance).SetValue(ctrl, "LoanHub PROD");
        form.Shown += (s, e) => {
            t.GetMethod("Bind", BindingFlags.NonPublic | BindingFlags.Instance).Invoke(ctrl, null);
            var grid = (DataGridView)t.GetField("_grid", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(ctrl);
            grid.ClearSelection(); grid.Rows[1].Selected = true;
            var timer = new Timer { Interval = 1500 }; timer.Tick += (a, b) => { timer.Stop(); Console.WriteLine("READY"); }; timer.Start();
        };
        Application.Run(form);
    }
}
