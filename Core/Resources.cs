using System.IO;
using System.Reflection;

namespace EverLoader.Properties
{
    /// <summary>Replacement for the WinForms Properties.Resources class (embedded resources).</summary>
    public static class Resources
    {
        public static Stream Open(string name)
            => Assembly.GetExecutingAssembly().GetManifestResourceStream($"EverLoader.{name}");

        public static byte[] Bytes(string name)
        {
            using var s = Open(name);
            if (s == null) return null;
            using var ms = new MemoryStream();
            s.CopyTo(ms);
            return ms.ToArray();
        }

        public static string Text(string name)
        {
            using var s = Open(name);
            if (s == null) return null;
            using var r = new StreamReader(s);
            return r.ReadToEnd();
        }

        public static byte[] crc2rom_mappings => Bytes("crc2rom_mappings.zip");
        public static byte[] mamenames => Bytes("mamenames.zip");
        public static string special_bash => Text("special_bash.txt");
        public static string special_bash_ra => Text("special_bash_ra.txt");
    }
}
