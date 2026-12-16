#nullable enable
using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;

namespace WorkflowCli.Tests
{
    /// <summary>Creates a test-owned console so a genuine control event cannot reach the runner or shared terminals.</summary>
    public static class ConsoleSignalHarness
    {
        private static readonly ControlHandler IgnoreSignal = signal => signal == 0;

        /// <summary>Starts this BCL-only fixture in PowerShell, keeping the real CLI entry point unchanged.</summary>
        public static ProcessStartInfo StartInfo(string assembly, string directory)
        {
            var source = File.ReadAllText(Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "Fixtures", "ConsoleSignalHarness.cs")));
            var script = "$ErrorActionPreference='Stop'; Add-Type -TypeDefinition (" + EncodedText(source) +
                "); exit [WorkflowCli.Tests.ConsoleSignalHarness]::Run((" + EncodedText(assembly) + "),(" + EncodedText(directory) + "))";
            var start = new ProcessStartInfo("pwsh")
            {
                UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true
            };
            foreach (var argument in new[] { "-NoLogo", "-NoProfile", "-NonInteractive", "-EncodedCommand", Convert.ToBase64String(Encoding.Unicode.GetBytes(script)) })
                start.ArgumentList.Add(argument);
            return start;
        }

        /// <summary>Encodes source and paths as data rather than interpolating them into PowerShell syntax.</summary>
        private static string EncodedText(string value) =>
            "[Text.Encoding]::UTF8.GetString([Convert]::FromBase64String('" + Convert.ToBase64String(Encoding.UTF8.GetBytes(value)) + "'))";

        /// <summary>Relays server output, accepts one stop instruction and signals only the freshly allocated console.</summary>
        public static int Run(string assembly, string directory)
        {
            var input = Console.In;
            var output = Console.Out;
            var errors = Console.Error;
            FreeConsole();
            if (!AllocConsole()) throw new Win32Exception(Marshal.GetLastWin32Error());
            if (!SetConsoleCtrlHandler(IntPtr.Zero, false)) throw new Win32Exception(Marshal.GetLastWin32Error());
            if (!SetConsoleCtrlHandler(IgnoreSignal, true)) throw new Win32Exception(Marshal.GetLastWin32Error());
            var start = new ProcessStartInfo("dotnet")
            {
                UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true
            };
            foreach (var argument in new[] { assembly, "server", "--state-dir", directory, "--no-browser", "--allow-process" })
                start.ArgumentList.Add(argument);
            using (var process = Process.Start(start))
            {
                if (process == null) throw new InvalidOperationException("Cannot start the private-console server.");
                var stdout = CopyLines(process.StandardOutput, output);
                var stderr = CopyLines(process.StandardError, errors);
                try
                {
                    if (input.ReadLine() != "stop") throw new InvalidOperationException("Expected a stop instruction.");
                    var members = new uint[64];
                    var count = GetConsoleProcessList(members, (uint)members.Length);
                    if (count != 2 || members.Take((int)count).Any(id => id != Environment.ProcessId && id != process.Id))
                        throw new InvalidOperationException("Refusing to signal a console containing unexpected processes.");
                    if (!GenerateConsoleCtrlEvent(0, 0)) throw new Win32Exception(Marshal.GetLastWin32Error());
                    if (!process.WaitForExit(20000)) throw new TimeoutException("The server did not stop after Ctrl+C.");
                    if (!Task.WaitAll(new[] { stdout, stderr }, 5000)) throw new TimeoutException("Server streams did not close.");
                    return process.ExitCode;
                }
                finally
                {
                    if (!process.HasExited) { process.Kill(true); process.WaitForExit(); }
                    FreeConsole();
                }
            }
        }

        /// <summary>Drains each child stream concurrently so diagnostic volume cannot deadlock the console fixture.</summary>
        private static async Task CopyLines(TextReader reader, TextWriter writer)
        {
            string? line;
            while ((line = await reader.ReadLineAsync()) != null) await writer.WriteLineAsync(line);
            await writer.FlushAsync();
        }

        /// <summary>Receives native control signals without interrupting the fixture before it can observe server exit.</summary>
        private delegate bool ControlHandler(uint signal);

        /// <summary>Detaches this helper alone from any inherited console before allocating a private one.</summary>
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool FreeConsole();

        /// <summary>Allocates a console owned exclusively by this helper and its deliberately attached server.</summary>
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool AllocConsole();

        /// <summary>Confirms the signal target contains no processes outside the fixture's ownership.</summary>
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern uint GetConsoleProcessList(uint[] processes, uint length);

        /// <summary>Installs the fixture's consuming handler after allocating its console.</summary>
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool SetConsoleCtrlHandler(ControlHandler handler, bool add);

        /// <summary>Clears PowerShell's inheritable ignore-Ctrl+C flag before creating the server process.</summary>
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool SetConsoleCtrlHandler(IntPtr handler, bool add);

        /// <summary>Broadcasts Ctrl+C within the verified private console, never the test runner's console.</summary>
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GenerateConsoleCtrlEvent(uint signal, uint processGroup);
    }
}
