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
        Provisioning e deploy di app ASP.NET Core / Blazor su VPS Ubuntu.

        Uso: deploydotnet             avvia il menu interattivo
             deploydotnet --version   mostra la versione
             deploydotnet --help      mostra questo aiuto

        Configurazione locale: {new ConfigStore().FilePath}
        """);
    return;
}

AnsiConsole.Write(new FigletText("DeployDotNet").Color(Color.DeepSkyBlue1));
AnsiConsole.MarkupLine($"[grey]Provisioning e deploy di app ASP.NET Core / Blazor su Ubuntu (nginx + systemd) — v{Markup.Escape(version)}[/]\n");

var store = new ConfigStore();
var selection = new ServerSelectionMenu(store);

while (true)
{
    using var host = await selection.SelectAndConnectAsync();
    if (host is null) break;
    await new MainMenu(host).RunAsync();
}

AnsiConsole.MarkupLine("[grey]Ciao![/]");
