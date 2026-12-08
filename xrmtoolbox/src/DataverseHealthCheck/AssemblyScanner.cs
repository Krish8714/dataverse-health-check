using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;

namespace DataverseHealthCheck
{
    /// <summary>
    /// Looks for network client types in a plugin assembly without loading it.
    /// .NET stores the names of referenced types as null-terminated UTF-8 strings,
    /// so an exact "\0HttpClient\0" match means the assembly references that type.
    /// This shows the code CAN call out, not that a given step does.
    /// </summary>
    public static class AssemblyScanner
    {
        public static readonly string[] NetworkTypes =
        {
            "HttpClient", "HttpWebRequest", "WebRequest", "WebClient",
            "RestClient", "SmtpClient", "TcpClient", "SqlConnection"
        };

        public static List<string> Scan(byte[] content)
        {
            if (content == null || content.Length == 0) return new List<string>();

            // Plugin packages (dependent assemblies) are stored as a NuGet package: a zip of DLLs.
            if (content.Length > 4 && content[0] == (byte)'P' && content[1] == (byte)'K')
                return ScanPackage(content);

            return ScanDll(content);
        }

        static List<string> ScanDll(byte[] dll)
        {
            var found = new List<string>();
            foreach (var type in NetworkTypes)
            {
                var needle = Encoding.UTF8.GetBytes("\0" + type + "\0");
                if (IndexOf(dll, needle) >= 0) found.Add(type);
            }
            return found;
        }

        static List<string> ScanPackage(byte[] zip)
        {
            var found = new SortedSet<string>(StringComparer.Ordinal);
            try
            {
                using (var ms = new MemoryStream(zip))
                using (var archive = new ZipArchive(ms, ZipArchiveMode.Read))
                {
                    foreach (var entry in archive.Entries.Where(e => e.FullName.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)))
                    {
                        // Microsoft SDK assemblies inside a package are not the customer's code.
                        var file = Path.GetFileName(entry.FullName);
                        if (file.StartsWith("Microsoft.", StringComparison.OrdinalIgnoreCase) || file.StartsWith("System.", StringComparison.OrdinalIgnoreCase)) continue;
                        using (var s = entry.Open())
                        using (var buffer = new MemoryStream())
                        {
                            s.CopyTo(buffer);
                            foreach (var t in ScanDll(buffer.ToArray())) found.Add(t);
                        }
                    }
                }
            }
            catch (InvalidDataException)
            {
                // Not a readable zip: report nothing rather than guess.
            }
            return found.ToList();
        }

        public static int IndexOf(byte[] haystack, byte[] needle)
        {
            if (needle.Length == 0 || haystack.Length < needle.Length) return -1;
            var first = needle[0];
            var last = haystack.Length - needle.Length;
            for (var i = 0; i <= last; i++)
            {
                if (haystack[i] != first) continue;
                var j = 1;
                while (j < needle.Length && haystack[i + j] == needle[j]) j++;
                if (j == needle.Length) return i;
            }
            return -1;
        }
    }
}
