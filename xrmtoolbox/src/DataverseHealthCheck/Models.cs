using System;
using System.Collections.Generic;

namespace DataverseHealthCheck
{
    public enum Severity { High = 0, Medium = 1, Low = 2, Info = 3 }

    public static class CheckNames
    {
        public const string FilteringAttributes = "Filtering attributes";
        public const string SyncExternalCalls = "Synchronous external calls";
        public const string AlternateKeys = "Alternate keys";
        public const string UnmanagedLayers = "Unmanaged customizations";
    }

    public class Finding
    {
        public Severity Severity { get; set; }
        public string Check { get; set; }
        public string Table { get; set; }
        public string Component { get; set; }
        public string Detail { get; set; }
        public string Fix { get; set; }
    }

    /// <summary>One enabled, custom SDK message processing step.</summary>
    public class StepInfo
    {
        public Guid Id { get; set; }
        public string Name { get; set; }
        public string Message { get; set; }
        public string Table { get; set; }
        /// <summary>0 = synchronous, 1 = asynchronous.</summary>
        public int Mode { get; set; }
        /// <summary>10 pre-validation, 20 pre-operation, 40 post-operation.</summary>
        public int Stage { get; set; }
        public string FilteringAttributes { get; set; }
        /// <summary>"plugintype" or "serviceendpoint".</summary>
        public string HandlerType { get; set; }
        public Guid HandlerId { get; set; }
        public string HandlerName { get; set; }
        public string AssemblyName { get; set; }
        public Guid AssemblyId { get; set; }
        public string EndpointKind { get; set; }
        /// <summary>True when the assembly is signed with Microsoft's public key token.</summary>
        public bool IsMicrosoftSigned { get; set; }
        public bool IsManaged { get; set; }

        public bool IsSync { get { return Mode == 0; } }
    }

    public class AssemblyScanResult
    {
        public Guid AssemblyId { get; set; }
        public string AssemblyName { get; set; }
        /// <summary>False when the assembly content could not be read (for example stored on disk).</summary>
        public bool Scanned { get; set; }
        public List<string> Evidence { get; set; } = new List<string>();
        public bool CallsExternal { get { return Scanned && Evidence.Count > 0; } }
    }

    public class KeyInfo
    {
        public string Name { get; set; }
        public string[] Columns { get; set; } = new string[0];
        /// <summary>Pending, InProgress, Active or Failed.</summary>
        public string Status { get; set; }
    }

    public class ColumnInfo
    {
        public string Name { get; set; }
        public string Type { get; set; }
    }

    public class TableInfo
    {
        public string LogicalName { get; set; }
        public string DisplayName { get; set; }
        public bool IsCustom { get; set; }
        public List<KeyInfo> Keys { get; set; } = new List<KeyInfo>();
        public List<ColumnInfo> CustomColumns { get; set; } = new List<ColumnInfo>();
    }

    public class SolutionInfo
    {
        public string UniqueName { get; set; }
        public string FriendlyName { get; set; }
        public bool IsManaged { get; set; }
        public int ComponentCount { get; set; }
    }

    public class UnmanagedComponent
    {
        public string ComponentType { get; set; }
        public string Name { get; set; }
        public string Table { get; set; }
    }

    public class EnvironmentSnapshot
    {
        public List<StepInfo> Steps { get; set; } = new List<StepInfo>();
        public List<AssemblyScanResult> Assemblies { get; set; } = new List<AssemblyScanResult>();
        public List<TableInfo> Tables { get; set; } = new List<TableInfo>();
        public List<SolutionInfo> Solutions { get; set; } = new List<SolutionInfo>();
        public List<UnmanagedComponent> UnmanagedComponents { get; set; } = new List<UnmanagedComponent>();
        /// <summary>Customization prefixes of non-Microsoft publishers ("lh", "new", "cr09d"...).</summary>
        public List<string> Prefixes { get; set; } = new List<string>();
        public bool IsProduction { get; set; }
    }
}
