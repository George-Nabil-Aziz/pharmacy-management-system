# Makes the programs that run-tests.ps1 and a rehearsal need, in the folder -Into: psql, pg_dump and pg_restore as stand-ins
# (see stand-in.mjs), and with -FakeHost a small Pharmacy.Host.exe that answers /health/live.
param([Parameter(Mandatory)][string]$Into, [switch]$FakeHost)
$ErrorActionPreference = 'Stop'
New-Item -ItemType Directory $Into -Force | Out-Null
if ($FakeHost) {
    # "migrate" fails when migrate.fails is beside the program; the start fails when start.fails is there.
    Add-Type -OutputType ConsoleApplication -OutputAssembly (Join-Path $Into 'Pharmacy.Host.exe') -TypeDefinition @'
using System; using System.IO; using System.Net; using System.Net.Sockets; using System.Text; using System.Text.RegularExpressions;
static class Program {
    static int Main(string[] args) {
        string folder = AppDomain.CurrentDomain.BaseDirectory;
        if (args.Length > 0) { if (File.Exists(folder + "migrate.fails")) { Console.Error.WriteLine("injected migration fault"); return 1; } return 0; }
        if (File.Exists(folder + "start.fails")) return 1;
        string settings = File.ReadAllText(folder + "appsettings.Production.json");
        var listener = new TcpListener(IPAddress.Loopback, int.Parse(Regex.Match(settings, "127\\.0\\.0\\.1:(\\d+)\"").Groups[1].Value));
        listener.Start();
        byte[] answer = Encoding.ASCII.GetBytes("HTTP/1.1 200 OK\r\nContent-Length: 7\r\nConnection: close\r\n\r\nHealthy");
        while (true) using (var client = listener.AcceptTcpClient()) { try { var s = client.GetStream(); s.Read(new byte[4096], 0, 4096); s.Write(answer, 0, answer.Length); } catch (IOException) { } }
    }
}
'@
    return
}
$node = (Get-Command node).Source
$script = Join-Path $PSScriptRoot 'stand-in.mjs'
foreach ($tool in 'psql', 'pg_dump', 'pg_restore') {
    Add-Type -OutputType ConsoleApplication -OutputAssembly (Join-Path $Into "$tool.exe") -TypeDefinition @"
using System; using System.Diagnostics; using System.Linq;
static class Program {
    static int Main(string[] args) {
        var info = new ProcessStartInfo(@"$node", string.Join(" ", new[] { @"$script", "$tool" }.Concat(args).Select(a => "\"" + a.Replace("\"", "\\\"") + "\""))) { UseShellExecute = false };
        using (var p = Process.Start(info)) { p.WaitForExit(); return p.ExitCode; }
    }
}
"@
}
