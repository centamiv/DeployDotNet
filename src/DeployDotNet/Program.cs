using System.Text;
using DeployDotNet.Infrastructure;
using DeployDotNet.Ui;
using Spectre.Console;

Console.OutputEncoding = Encoding.UTF8;

AnsiConsole.Write(new FigletText("DeployDotNet").Color(Color.DeepSkyBlue1));
AnsiConsole.MarkupLine("[grey]Provisioning e deploy di app ASP.NET Core / Blazor su Ubuntu (nginx + systemd)[/]\n");

var store = new ConfigStore();
var selection = new ServerSelectionMenu(store);

while (true)
{
    using var host = await selection.SelectAndConnectAsync();
    if (host is null) break;
    await new MainMenu(host).RunAsync();
}

AnsiConsole.MarkupLine("[grey]Ciao![/]");
