using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace DataverseHealthCheck
{
    public static class Report
    {
        public static string ToCsv(IEnumerable<Finding> findings)
        {
            var sb = new StringBuilder();
            sb.Append("Severity,Check,Table,Component,Finding,How to fix\r\n");
            foreach (var f in findings)
                sb.Append(string.Join(",", new[] { f.Severity.ToString(), f.Check, f.Table, f.Component, f.Detail, f.Fix }.Select(Cell))).Append("\r\n");
            return sb.ToString();
        }

        /// <summary>Quotes when needed, and stops spreadsheet formula injection from component names.</summary>
        public static string Cell(string value)
        {
            value = value ?? "";
            if (value.Length > 0 && "=+-@".IndexOf(value[0]) >= 0) value = "'" + value;
            return value.IndexOfAny(new[] { ',', '"', '\n', '\r' }) >= 0 ? "\"" + value.Replace("\"", "\"\"") + "\"" : value;
        }
    }
}
