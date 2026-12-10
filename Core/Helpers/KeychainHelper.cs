using System;
using System.Diagnostics;

namespace EverLoader.Helpers
{
    /// <summary>
    /// Stores small secrets (logins) in the user's macOS login Keychain via /usr/bin/security.
    /// </summary>
    public static class KeychainHelper
    {
        private const string SecurityTool = "/usr/bin/security";

        public static string Get(string service, string account)
        {
            try
            {
                var (exitCode, output) = Run("find-generic-password", "-s", service, "-a", account, "-w");
                return exitCode == 0 ? output.TrimEnd('\n', '\r') : null;
            }
            catch
            {
                return null; // no keychain available
            }
        }

        public static void Set(string service, string account, string value)
        {
            if (string.IsNullOrEmpty(value))
            {
                Run("delete-generic-password", "-s", service, "-a", account);
                return;
            }
            var (exitCode, output) = Run("add-generic-password", "-U", "-s", service, "-a", account, "-w", value);
            if (exitCode != 0) throw new InvalidOperationException($"Could not save to the Keychain: {output.Trim()}");
        }

        private static (int exitCode, string output) Run(params string[] args)
        {
            var psi = new ProcessStartInfo(SecurityTool)
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            foreach (var a in args) psi.ArgumentList.Add(a);
            using var p = Process.Start(psi);
            var stdout = p.StandardOutput.ReadToEnd();
            var stderr = p.StandardError.ReadToEnd();
            p.WaitForExit();
            return (p.ExitCode, p.ExitCode == 0 ? stdout : stderr);
        }
    }
}
