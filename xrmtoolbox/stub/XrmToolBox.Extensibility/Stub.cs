// COMPILE-TIME STUB ONLY. Never shipped.
// Mirrors the exact public signatures the tool uses from XrmToolBox.Extensibility
// (MscrmTools/XrmToolBox, XrmToolBox.Extensibility/*.cs) so the tool can be built
// where the NuGet package is unavailable. At runtime XrmToolBox loads its real assembly.
using System;
using System.ComponentModel;
using System.Windows.Forms;
using Microsoft.Xrm.Sdk;
using XrmToolBox.Extensibility.Interfaces;

namespace XrmToolBox.Extensibility.Interfaces
{
    public interface IXrmToolBoxPluginControl { }
    public interface IXrmToolBoxPlugin
    {
        string GetCompany();
        IXrmToolBoxPluginControl GetControl();
        string GetAssemblyQualifiedName();
        string GetVersion();
    }
    public interface IGitHubPlugin
    {
        string RepositoryName { get; }
        string UserName { get; }
    }
    public interface IHelpPlugin
    {
        string HelpUrl { get; }
    }
}

namespace XrmToolBox.Extensibility
{
    public abstract class PluginBase : IXrmToolBoxPlugin
    {
        public string GetAssemblyQualifiedName() { throw new NotImplementedException(); }
        public string GetCompany() { throw new NotImplementedException(); }
        public abstract IXrmToolBoxPluginControl GetControl();
        public virtual Guid GetId() { throw new NotImplementedException(); }
        public string GetVersion() { throw new NotImplementedException(); }
    }

    public class WorkAsyncInfo
    {
        public WorkAsyncInfo() { }
        public object AsyncArgument { get; set; }
        public Control Host { get; set; }
        public bool IsCancelable { get; set; }
        public string Message { get; set; }
        public int MessageHeight { get; set; }
        public int MessageWidth { get; set; }
        public Action<RunWorkerCompletedEventArgs> PostWorkCallBack { get; set; }
        public Action<ProgressChangedEventArgs> ProgressChanged { get; set; }
        public Action<BackgroundWorker, DoWorkEventArgs> Work { get; set; }
    }

    public class PluginControlBase : UserControl, IXrmToolBoxPluginControl
    {
        public PluginControlBase() { }
        public IOrganizationService Service { get { throw new NotImplementedException(); } }
        public void CloseTool() { }
        public void ExecuteMethod(Action action) { }
        public void WorkAsync(WorkAsyncInfo info) { }
        public void SetWorkingMessage(string message, int width = 340, int height = 150) { }
        public void LogError(string message, params object[] args) { }
        public void LogInfo(string message, params object[] args) { }
        public void LogWarning(string message, params object[] args) { }
        public void ShowErrorDialog(Exception exception, string heading = null, string extrainfo = null, bool allownewissue = true) { }
    }
}
