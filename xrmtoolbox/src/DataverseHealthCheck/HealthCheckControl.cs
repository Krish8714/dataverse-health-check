using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows.Forms;
using XrmToolBox.Extensibility;
using XrmToolBox.Extensibility.Interfaces;

namespace DataverseHealthCheck
{
    public class HealthCheckControl : PluginControlBase, IGitHubPlugin, IHelpPlugin
    {
        public const string GitHubUser = "Krish8714";
        public const string GitHubRepo = "Dataverse-Health-Check";

        public string RepositoryName { get { return GitHubRepo; } }
        public string UserName { get { return GitHubUser; } }
        public string HelpUrl { get { return "https://github.com/" + GitHubUser + "/" + GitHubRepo + "/tree/main/xrmtoolbox#readme"; } }

        static readonly Color NavyColor = Color.FromArgb(29, 79, 122);
        static readonly Color HighColor = Color.FromArgb(253, 232, 232);
        static readonly Color MediumColor = Color.FromArgb(255, 244, 234);
        static readonly Color LowColor = Color.FromArgb(255, 251, 230);

        readonly CheckBox _cbFilter = Check(CheckNames.FilteringAttributes, "Update steps that run on every save");
        readonly CheckBox _cbSync = Check(CheckNames.SyncExternalCalls, "Synchronous webhooks and plugins that can call out");
        readonly CheckBox _cbKeys = Check(CheckNames.AlternateKeys, "Failed keys and external IDs without a key");
        readonly CheckBox _cbUnmanaged = Check(CheckNames.UnmanagedLayers, "Unmanaged solutions and components");
        readonly CheckBox _cbIntegration = Check(CheckNames.Integration, "Failed, retrying and stuck system jobs for webhooks, Service Bus and async plugins (last 7 days), keys inside endpoint URLs, unused endpoints");
        readonly CheckBox _cbProd = new CheckBox { Text = "Production environment", AutoSize = true, Checked = false, Margin = new Padding(16, 8, 3, 3) };
        readonly CheckBox _cbInfo = new CheckBox { Text = "Show info rows", AutoSize = true, Checked = false, Margin = new Padding(16, 8, 3, 3) };
        readonly Button _btnRun = new Button { Text = "Run health check", AutoSize = true, BackColor = NavyColor, ForeColor = Color.White, FlatStyle = FlatStyle.Flat, Padding = new Padding(10, 4, 10, 4), Margin = new Padding(3, 3, 8, 3) };
        readonly Button _btnExport = new Button { Text = "Export CSV", AutoSize = true, Enabled = false, Padding = new Padding(6, 4, 6, 4) };
        readonly LinkLabel _lnkAbout = new LinkLabel { Text = "How the checks work", AutoSize = true, Margin = new Padding(16, 10, 3, 3) };
        readonly Label _lblScore = new Label { Text = "–", AutoSize = true, Font = new Font("Segoe UI", 26f, FontStyle.Bold), ForeColor = NavyColor };
        readonly Label _lblSummary = new Label { Text = "Connect to an environment and click Run health check. Nothing is changed in Dataverse: the tool only reads.", AutoSize = true, Font = new Font("Segoe UI", 10f), Margin = new Padding(8, 14, 3, 3) };
        readonly DataGridView _grid = new DataGridView();
        readonly TextBox _detail = new TextBox { Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, Dock = DockStyle.Fill, Font = new Font("Segoe UI", 9.5f), BackColor = Color.White, TabStop = false };

        List<Finding> _findings = new List<Finding>();
        string _org = "";

        public HealthCheckControl()
        {
            Font = new Font("Segoe UI", 9f);
            BuildLayout();
            _btnRun.Click += (s, e) => ExecuteMethod(RunHealthCheck);
            _btnExport.Click += (s, e) => ExportCsv();
            _cbInfo.CheckedChanged += (s, e) => Bind();
            new ToolTip().SetToolTip(_cbProd, "Tick for test or production: unmanaged customizations then count against the score. In dev they are listed as info.");
            _lnkAbout.LinkClicked += (s, e) => Process.Start(HelpUrl);
            _grid.SelectionChanged += (s, e) => ShowDetail();
        }

        static CheckBox Check(string text, string tip)
        {
            var cb = new CheckBox { Text = text, Checked = true, AutoSize = true, Margin = new Padding(3, 8, 12, 3) };
            new ToolTip().SetToolTip(cb, tip);
            return cb;
        }

        void BuildLayout()
        {
            var top = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(8, 8, 8, 0), WrapContents = true };
            top.Controls.AddRange(new Control[] { _btnRun, _btnExport, _cbFilter, _cbSync, _cbKeys, _cbUnmanaged, _cbIntegration, _cbProd, _cbInfo, _lnkAbout });

            var summary = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(10, 4, 8, 4) };
            summary.Controls.Add(_lblScore);
            summary.Controls.Add(_lblSummary);

            _grid.Dock = DockStyle.Fill;
            _grid.ReadOnly = true;
            _grid.AllowUserToAddRows = false;
            _grid.AllowUserToDeleteRows = false;
            _grid.RowHeadersVisible = false;
            _grid.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
            _grid.MultiSelect = false;
            _grid.BackgroundColor = Color.White;
            _grid.BorderStyle = BorderStyle.None;
            _grid.AutoSizeRowsMode = DataGridViewAutoSizeRowsMode.None;
            _grid.ColumnHeadersDefaultCellStyle.Font = new Font("Segoe UI", 9f, FontStyle.Bold);
            _grid.Columns.Add(Col("Severity", 70));
            _grid.Columns.Add(Col("Check", 160));
            _grid.Columns.Add(Col("Table", 140));
            _grid.Columns.Add(Col("Component", 260));
            var detail = Col("Finding", 400);
            detail.AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill;
            _grid.Columns.Add(detail);

            var split = new SplitContainer { Dock = DockStyle.Fill, Orientation = Orientation.Horizontal, FixedPanel = FixedPanel.Panel2 };
            split.Panel1.Controls.Add(_grid);
            split.Panel2.Controls.Add(_detail);
            split.Panel2.Padding = new Padding(8);

            Controls.Add(split);
            Controls.Add(summary);
            Controls.Add(top);
            Load += (s, e) => { try { split.SplitterDistance = Math.Max(100, split.Height - 170); } catch (Exception) { } };
        }

        static DataGridViewTextBoxColumn Col(string header, int width)
        {
            return new DataGridViewTextBoxColumn { HeaderText = header, Width = width, SortMode = DataGridViewColumnSortMode.Automatic };
        }

        // ------------------------------------------------------------------ run
        void RunHealthCheck()
        {
            var options = new
            {
                Filter = _cbFilter.Checked,
                Sync = _cbSync.Checked,
                Keys = _cbKeys.Checked,
                Unmanaged = _cbUnmanaged.Checked,
                Integration = _cbIntegration.Checked,
                Production = _cbProd.Checked
            };
            if (!options.Filter && !options.Sync && !options.Keys && !options.Unmanaged && !options.Integration)
            {
                MessageBox.Show(this, "Select at least one check.", "Dataverse Health Check", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            _btnRun.Enabled = false;
            WorkAsync(new WorkAsyncInfo
            {
                Message = "Running health check...",
                Work = (worker, args) =>
                {
                    var reader = new DataverseReader(Service, m => worker.ReportProgress(0, m));
                    var org = reader.OrganizationName();
                    var snapshot = reader.Read(options.Filter || options.Sync, options.Keys, options.Unmanaged, options.Production, options.Integration);

                    var findings = new List<Finding>();
                    if (options.Filter) findings.AddRange(HealthRules.FilteringAttributes(snapshot.Steps));
                    if (options.Sync) findings.AddRange(HealthRules.SyncExternalCalls(snapshot.Steps, snapshot.Assemblies));
                    if (options.Keys) findings.AddRange(HealthRules.AlternateKeys(snapshot.Tables, snapshot.Prefixes));
                    if (options.Unmanaged) findings.AddRange(HealthRules.UnmanagedCustomizations(snapshot.Solutions, snapshot.UnmanagedComponents, options.Production));
                    if (options.Integration) findings.AddRange(HealthRules.IntegrationHealth(snapshot.Steps, snapshot.Endpoints, snapshot.Jobs, snapshot.ReadAtUtc, snapshot.JobsCapped));
                    findings.AddRange(reader.Warnings.Select(w => new Finding { Severity = Severity.Info, Check = "Tool", Table = "", Component = "Not checked", Detail = w, Fix = "Run the tool as a user with System Customizer or System Administrator." }));
                    args.Result = Tuple.Create(HealthRules.Sort(findings), org + (snapshot.Prefixes.Count > 0 ? "  ·  your prefixes: " + string.Join(", ", snapshot.Prefixes) : ""), snapshot.Steps.Count, snapshot.Tables.Count);
                },
                ProgressChanged = p => SetWorkingMessage(p.UserState as string ?? "Running health check..."),
                PostWorkCallBack = completed =>
                {
                    _btnRun.Enabled = true;
                    if (completed.Error != null)
                    {
                        ShowErrorDialog(completed.Error, "The health check could not finish");
                        return;
                    }
                    var r = (Tuple<List<Finding>, string, int, int>)completed.Result;
                    _findings = r.Item1;
                    _org = r.Item2;
                    LogInfo("Health check finished: {0} findings, {1} steps, {2} tables", _findings.Count, r.Item3, r.Item4);
                    Bind();
                }
            });
        }

        void Bind()
        {
            var visible = _findings.Where(f => _cbInfo.Checked || f.Severity != Severity.Info).ToList();
            _grid.Rows.Clear();
            foreach (var f in visible)
            {
                var i = _grid.Rows.Add(f.Severity.ToString(), f.Check, f.Table, f.Component, f.Detail);
                _grid.Rows[i].Tag = f;
                var color = f.Severity == Severity.High ? HighColor : f.Severity == Severity.Medium ? MediumColor : f.Severity == Severity.Low ? LowColor : Color.White;
                _grid.Rows[i].DefaultCellStyle.BackColor = color;
            }

            var score = HealthRules.Score(_findings);
            _lblScore.Text = score + "/100";
            _lblScore.ForeColor = score >= 80 ? Color.FromArgb(46, 139, 87) : score >= 50 ? Color.FromArgb(214, 122, 43) : Color.FromArgb(192, 57, 43);
            _lblSummary.Text = (string.IsNullOrEmpty(_org) ? "" : _org + "  ·  ")
                + Count(Severity.High) + " high  ·  " + Count(Severity.Medium) + " medium  ·  " + Count(Severity.Low) + " low  ·  " + Count(Severity.Info) + " info";
            _btnExport.Enabled = _findings.Count > 0;
            ShowDetail();
        }

        int Count(Severity s) { return _findings.Count(f => f.Severity == s); }

        void ShowDetail()
        {
            var row = _grid.SelectedRows.Count > 0 ? _grid.SelectedRows[0] : null;
            var f = row == null ? null : row.Tag as Finding;
            if (f == null)
            {
                var problems = _findings.Count(x => x.Severity != Severity.Info);
                var info = _findings.Count - problems;
                _detail.Text = _findings.Count == 0 ? ""
                    : problems == 0 && !_cbInfo.Checked
                        ? "No problems found." + (info > 0 ? " " + info + " informational item" + (info == 1 ? "" : "s") + " (for example unmanaged components in a dev environment): tick Show info rows to see them." : "")
                        : "Select a row to see how to fix it.";
                return;
            }
            _detail.Text = f.Severity + " · " + f.Check + Environment.NewLine
                + (string.IsNullOrEmpty(f.Table) ? "" : "Table: " + f.Table + Environment.NewLine)
                + "Component: " + f.Component + Environment.NewLine + Environment.NewLine
                + f.Detail + Environment.NewLine + Environment.NewLine
                + (string.IsNullOrEmpty(f.Fix) ? "" : "How to fix: " + f.Fix);
            _detail.SelectionStart = 0;
            _detail.SelectionLength = 0;
        }

        // ------------------------------------------------------------------ export
        void ExportCsv()
        {
            using (var dialog = new SaveFileDialog { Filter = "CSV file|*.csv", FileName = "Dataverse-Health-Check-" + DateTime.Now.ToString("yyyy-MM-dd") + ".csv" })
            {
                if (dialog.ShowDialog(this) != DialogResult.OK) return;
                File.WriteAllText(dialog.FileName, Report.ToCsv(_findings), new UTF8Encoding(true));
                LogInfo("Exported {0} findings to {1}", _findings.Count, dialog.FileName);
            }
        }
    }
}
