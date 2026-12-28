using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Microsoft.NET.HostModel.AppHost;

internal static class Program
{
    private static int Main(string[] args)
    {
        if (args.Length is < 2 or > 3)
        {
            Console.Error.WriteLine("Usage: Arca.Layout <published-source> <release-directory> [raw-apphost-template]");
            return 1;
        }
        try
        {
            var source = Path.GetFullPath(args[0]);
            var target = Path.GetFullPath(args[1]);
            if (!Directory.Exists(source) || !Directory.Exists(Path.Combine(target, "app")))
                throw new DirectoryNotFoundException("Published source and the release app directory must already exist.");
            var template = args.Length == 3 ? Path.GetFullPath(args[2]) : ResolveTemplate();
            if (!File.Exists(template)) throw new FileNotFoundException("The matching raw SDK apphost template is unavailable; supply its path explicitly.", template);
            foreach (var (name, graphical) in new[] { ("Arca", true), ("Arca.Cli", false) })
            {
                var assembly = Path.Combine(target, "app", name + ".dll");
                var original = Path.Combine(source, name + ".dll");
                if (!File.Exists(assembly) || !File.Exists(original)) throw new FileNotFoundException("A published managed entry assembly is missing.", assembly);
                if (!Hash(assembly).SequenceEqual(Hash(original))) throw new InvalidDataException("Release managed assembly differs from the source: " + name);
                var executable = Path.Combine(target, name + ".exe");
                HostWriter.CreateAppHost(template, executable, Path.Combine("app", name + ".dll"),
                    windowsGraphicalUserInterface: graphical, assemblyToCopyResourcesFrom: assembly);
                Console.WriteLine($"Created same-process apphost: {executable} -> app/{name}.dll");
            }
            return 0;
        }
        catch (Exception exception)
        {
            Console.Error.WriteLine(exception.Message);
            return 1;
        }
    }

    private static string ResolveTemplate()
    {
        // The minimum runtime in a framework-dependent config is not the SDK apphost pack version.
        var runtimeDirectory = new DirectoryInfo(RuntimeEnvironment.GetRuntimeDirectory());
        var dotnetRoot = runtimeDirectory.Parent?.Parent?.Parent?.FullName
            ?? throw new InvalidOperationException("Cannot resolve the SDK runtime root.");
        var packs = new DirectoryInfo(Path.Combine(dotnetRoot, "packs", "Microsoft.NETCore.App.Host.win-x64"));
        var pack = packs.EnumerateDirectories()
            .Where(entry => Version.TryParse(entry.Name, out var v) && v.Major == Environment.Version.Major)
            .OrderByDescending(entry => Version.Parse(entry.Name)).FirstOrDefault()
            ?? throw new FileNotFoundException("Install the Windows x64 apphost pack matching this SDK.");
        return Path.Combine(pack.FullName, "runtimes", "win-x64", "native", "apphost.exe");
    }

    private static byte[] Hash(string path)
    {
        using var input = File.OpenRead(path);
        return SHA256.HashData(input);
    }
}
