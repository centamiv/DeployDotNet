using System.Reflection;
using System.Text;
using DeployDotNet.Infrastructure;
using DeployDotNet.Ui;
using Spectre.Console;

Console.OutputEncoding = Encoding.UTF8;

var version = typeof(ConfigStore).Assembly
    .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "?";

if (args is ["--version" or "-v"])
{
    Console.WriteLine($"deploydotnet {version}");
    return;
}
if (args is ["--help" or "-h"])
{
    Console.WriteLine($"""
        deploydotnet {version}
        Provisioning and deployment of ASP.NET Core / Blazor and Laravel apps on Ubuntu VPSs.

        Usage: deploydotnet             starts the interactive menu
               deploydotnet --version   shows the version
               deploydotnet --help      shows this help

        Local configuration: {new ConfigStore().FilePath}
        """);
    return;
}

AnsiConsole.Write(new FigletText("DeployDotNet").Color(Color.DeepSkyBlue1));
AnsiConsole.MarkupLine($"[grey]Provisioning and deployment of ASP.NET Core / Blazor and Laravel apps on Ubuntu (nginx + systemd) — v{Markup.Escape(version)}[/]\n");

var store = new ConfigStore();
var selection = new ServerSelectionMenu(store);

while (true)
{
    using var host = await selection.SelectAndConnectAsync();
    if (host is null) break;
    await new MainMenu(host).RunAsync();
}

AnsiConsole.MarkupLine("[grey]Bye![/]");
