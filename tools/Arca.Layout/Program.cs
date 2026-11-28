using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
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
            var template = args.Length == 3 ? Path.GetFullPath(args[2]) : ResolveTemplate(source);
            if (!File.Exists(template)) throw new FileNotFoundException("The matching raw SDK apphost template is unavailable; supply its path explicitly.", template);
            foreach (var (name, graphical) in new[] { ("Arca", true), ("Arca.Cli", false) })
            {
                var assembly = Path.Combine(target, "app", name + ".dll");
                var original = Path.Combine(source, name + ".dll");
                if (!File.Exists(assembly) || !File.Exists(original)) throw new FileNotFoundException("A published managed entry assembly is missing.", assembly);
                if (!Hash(assembly).SequenceEqual(Hash(original))) throw new InvalidDataException("Release managed assembly differs from the source: " + name);
                var executable = Path.Combine(target, name + ".exe");
                HostWriter.CreateAppHost(template, executable, Path.Combine("app", name + ".dll"),
                    windowsGraphicalUserInterface: graphical, assemblyToCopyResourcesFrom: assembly,
                    dotNetSearchOptions: new HostWriter.DotNetSearchOptions
                    {
                        Location = HostWriter.DotNetSearchOptions.SearchLocation.AppLocal
                    });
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

    private static string ResolveTemplate(string source)
    {
        using var config = JsonDocument.Parse(File.ReadAllText(Path.Combine(source, "Arca.runtimeconfig.json")));
        var version = config.RootElement.GetProperty("runtimeOptions").GetProperty("includedFrameworks").EnumerateArray()
            .Single(framework => framework.GetProperty("name").GetString() == "Microsoft.NETCore.App").GetProperty("version").GetString();
        var runtimeDirectory = new DirectoryInfo(RuntimeEnvironment.GetRuntimeDirectory());
        var dotnetRoot = runtimeDirectory.Parent?.Parent?.Parent?.FullName
            ?? throw new InvalidOperationException("Cannot resolve the SDK runtime root.");
        return Path.Combine(dotnetRoot, "packs", "Microsoft.NETCore.App.Host.win-x64", version!, "runtimes", "win-x64", "native", "apphost.exe");
    }

    private static byte[] Hash(string path)
    {
        using var input = File.OpenRead(path);
        return SHA256.HashData(input);
    }
}
